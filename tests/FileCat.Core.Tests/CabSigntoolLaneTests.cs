using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using FileCat.Archives.Cab;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Inspect;
using FileCat.Core.Resources;
using FileCat.Tests;

namespace FileCat.Core.Tests;

/// <summary>Machine-local signtool digest signing, with a key held only in this test process.</summary>
public sealed class CabSigntoolLaneTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Signtool_signs_a_cabinet_without_a_reserve_and_FileCat_reads_the_result()
    {
        string tool = Tool();
        using var work = new TempDir();
        using var signer = new Signer(work.Path);
        byte[] original = CabFixtures.B0().Build();
        string path = Path.Combine(work.Path, "file.cab");
        File.WriteAllBytes(path, original);
        signer.Sign(tool, path);

        byte[] signed = File.ReadAllBytes(path);
        var before = CabTestParser.Parse(original);
        var after = CabTestParser.Parse(signed);
        Assert.Equal((ushort)0, before.Header.Flags);
        Assert.Equal((ushort)4, after.Header.Flags);
        Assert.Equal(20, after.Header.HeaderReserve.Length);
        Assert.Equal(before.Header.FilesAt + 24, after.Header.FilesAt);
        Assert.Equal(before.Header.CabinetLength + 24, after.Header.CabinetLength);
        Assert.Equal(before.Entries.Select(entry => entry.TextName), after.Entries.Select(entry => entry.TextName));
        Assert.Equal(before.Folders.Length, after.Folders.Length);
        for (int i = 0; i < before.Folders.Length; i++)
            Assert.Equal(before.Folders[i].Blocks.Select(block => block.Payload),
                after.Folders[i].Blocks.Select(block => block.Payload));

        using var reader = CabReader.Open(path, null, Ct, allowCabSiblings: false);
        Assert.Equal(["a.txt", "b.txt"], reader.List(_ => Assert.Fail("Unexpected CAB warning."), Ct)
            .Select(member => member.Path));
        using (var first = reader.Open(0, Ct))
            Assert.Equal(CabFixtureInputs.Lines(40000), ReadAll(first));
        using (var second = reader.Open(1, Ct))
            Assert.Equal("bravo"u8.ToArray(), ReadAll(second));

        string revision = Convert.ToHexString(SHA256.HashData(signed));
        var catalog = StrictCabCatalog.Read(new MemoryStream(signed, writable: false), revision, Ct);
        Assert.True(ArchiveCabFeatures.CarriesSignature(catalog.Features));
        using var source = new FileContentSource(path);
        var signature = Assert.Single(CabInspector.Inspect(source, Ct)!.Sections,
            section => section.Title == "Signature");
        Assert.Equal("yes, the recorded digest matches the bytes FileCat covers",
            Assert.Single(signature.Fields, field => field.Name == "Signed hash matches the file").Value);
    }

    [Fact]
    public void A_change_with_consent_gives_a_cabinet_that_signtool_signs_again()
    {
        string tool = Tool();
        using var work = new TempDir();
        using var signer = new Signer(work.Path);
        string originalPath = Path.Combine(work.Path, "original.cab");
        File.WriteAllBytes(originalPath, CabFixtures.B0().Build());
        signer.Sign(tool, originalPath);
        byte[] signed = File.ReadAllBytes(originalPath);
        string revision = Convert.ToHexString(SHA256.HashData(signed));
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        var source = StrictCabCatalog.Read(new MemoryStream(signed, writable: false), revision, Ct);
        var assessment = new ArchiveAssessment(StrictCabCatalog.Manifest(profile, source, Ct),
            revision, signed.Length, revision) { FolderWitnesses = source.Witnesses };
        ArchiveTransformEdit change = new(ArchiveChangeKind.Rename,
            new(revision, "a.txt", ArchiveMemberType.File, 0), newName: "renamed.txt");
        var plan = ArchiveCabTransformPlan.Create(profile, assessment, [], [change], [], Ct);
        Assert.True(plan.RemovesSignature);

        using var input = new MemoryStream(signed, writable: false);
        using var stage = new MemoryStream();
        CabRewriteEngine.Rebuild(input, revision, profile, stage, [change], [], [],
            _ => throw new InvalidOperationException("A rename has no incoming data."), Ct);
        byte[] changed = stage.ToArray();
        Assert.Equal((ushort)0, CabTestParser.Parse(changed).Header.Flags);
        string changedPath = Path.Combine(work.Path, "changed.cab");
        File.WriteAllBytes(changedPath, changed);
        signer.Sign(tool, changedPath);

        byte[] resigned = File.ReadAllBytes(changedPath);
        Assert.Equal((ushort)4, CabTestParser.Parse(resigned).Header.Flags);
        var catalog = StrictCabCatalog.Read(new MemoryStream(resigned, writable: false),
            Convert.ToHexString(SHA256.HashData(resigned)), Ct);
        Assert.True(ArchiveCabFeatures.CarriesSignature(catalog.Features));
        using var reader = CabReader.Open(changedPath, null, Ct, allowCabSiblings: false);
        var members = reader.List(_ => Assert.Fail("Unexpected CAB warning."), Ct).ToArray();
        Assert.Equal(["b.txt", "renamed.txt"], members.Select(member => member.Path).Order(StringComparer.Ordinal));
        using var member = reader.Open(Array.FindIndex(members, item => item.Path == "renamed.txt"), Ct);
        Assert.Equal(CabFixtureInputs.Lines(40000), ReadAll(member));
    }

    [Fact]
    public void A_changed_bit_gives_bad_digest_in_Windows_and_CAB_S_21_in_FileCat()
    {
        string tool = Tool();
        using var work = new TempDir();
        using var signer = new Signer(work.Path);
        string path = Path.Combine(work.Path, "file.cab");
        File.WriteAllBytes(path, CabFixtures.B0().Build());
        signer.Sign(tool, path);
        byte[] bytes = File.ReadAllBytes(path);
        var header = CabTestParser.Parse(bytes).Header;
        bytes[header.CabinetLength - 1] ^= 1;
        File.WriteAllBytes(path, bytes);

        var verification = signer.Verify(tool, path);
        Assert.Equal(1, verification.ExitCode);
        Assert.True(verification.Output.Contains("0x80096010", StringComparison.OrdinalIgnoreCase),
            verification.Output);
        using var source = new FileContentSource(path);
        var signature = Assert.Single(CabInspector.Inspect(source, Ct)!.Sections,
            section => section.Title == "Signature");
        Assert.Equal("no, the recorded digest differs from the bytes FileCat covers",
            Assert.Single(signature.Fields, field => field.Name == "Signed hash matches the file").Value);
    }

    private static string Tool()
    {
        string? value = Environment.GetEnvironmentVariable("FILECAT_CAB_SIGNTOOL");
        Assert.SkipUnless(OperatingSystem.IsWindows() && value is { Length: > 0 },
            "Requires FILECAT_CAB_SIGNTOOL on Windows.");
        Assert.True(File.Exists(value), "FILECAT_CAB_SIGNTOOL does not name an executable.");
        return value!;
    }

    private static byte[] ReadAll(Stream source)
    {
        using var output = new MemoryStream();
        source.CopyTo(output);
        return output.ToArray();
    }

    private sealed class Signer : IDisposable
    {
        private readonly string folder;
        private readonly RSA key = RSA.Create(2048);
        private readonly X509Certificate2 certificate;

        internal Signer(string folder)
        {
            this.folder = folder;
            var request = new CertificateRequest("CN=FileCat CAB signtool probe (untrusted)", key,
                HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
                new OidCollection { new Oid("1.3.6.1.5.5.7.3.3") }, false));
            var now = DateTimeOffset.UtcNow;
            certificate = request.CreateSelfSigned(now.AddDays(-1), now.AddDays(30));
            File.WriteAllBytes(Path.Combine(folder, "probe.cer"), certificate.Export(X509ContentType.Cert));
        }

        internal void Sign(string tool, string cabinet)
        {
            string certificatePath = Path.Combine(folder, "probe.cer");
            RequireSuccess(tool, "sign", "/fd", "SHA256", "/f", certificatePath, "/dg", folder, cabinet);
            string digestPath = Path.Combine(folder, Path.GetFileName(cabinet) + ".dig");
            byte[] digest = Convert.FromBase64String(File.ReadAllText(digestPath, Encoding.ASCII));
            Assert.Equal(32, digest.Length);
            byte[] signature = key.SignHash(digest, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            File.WriteAllText(digestPath + ".signed", Convert.ToBase64String(signature), Encoding.ASCII);
            RequireSuccess(tool, "sign", "/di", folder, cabinet);
        }

        internal (int ExitCode, string Output) Verify(string tool, string cabinet) =>
            Invoke(tool, "verify", "/pa", "/v", cabinet);

        public void Dispose()
        {
            certificate.Dispose();
            key.Dispose();
        }

        private static void RequireSuccess(string tool, params string[] args)
        {
            var result = Invoke(tool, args);
            Assert.True(result.ExitCode == 0, $"signtool exited {result.ExitCode}: {result.Output}");
        }

        private static (int ExitCode, string Output) Invoke(string tool, params string[] args)
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo(tool)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                },
            };
            foreach (string argument in args) process.StartInfo.ArgumentList.Add(argument);
            Assert.True(process.Start());
            try
            {
                Assert.True(process.WaitForExit(30_000), "signtool did not finish within 30 seconds.");
                string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
                return (process.ExitCode, output);
            }
            finally
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
        }
    }
}
