using System.ComponentModel;
using System.Diagnostics;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using FileCat.Core.Inspect;
using FileCat.Core.Resources;
using FileCat.Core.FileSystem;
using FileCat.Platform.Windows.Shell;
using FileCat.ShellHost;
using FileCat.Tests;

namespace FileCat.Platform.Windows.Tests;

public sealed partial class CabinetTrustTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "filecat-cab-trust-tests", Guid.NewGuid().ToString("N"));

    public CabinetTrustTests() => Directory.CreateDirectory(_folder);

    private string Cabinet()
    {
        string target = Path.Combine(_folder, "unsigned.cab");
        File.Copy(Path.Combine(CabUiText.RepositoryRoot, "tests", "FileCat.Core.Tests", "TestData", "Archives", "FileCat.Cab.Stored.cab"), target);
        return target;
    }

    [Fact]
    public void The_helper_answers_one_request_with_one_line_and_exits()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        string helper = ShellHostClient.FindExecutable() ?? throw new FileNotFoundException("Shell helper is missing.");
        using var process = Process.Start(new ProcessStartInfo(helper, ShellHostProtocol.TrustArgument)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
        }) ?? throw new IOException("Trust helper did not start.");
        using var reader = new BinaryReader(process.StandardOutput.BaseStream);
        using var writer = new BinaryWriter(process.StandardInput.BaseStream);
        Assert.Equal((ShellHostProtocol.Status.Text, ShellHostProtocol.ReadyMessage), Text(reader));
        string path = Cabinet();
        using var source = new FileContentSource(path);
        ShellHostProtocol.WriteRequest(writer, ShellHostProtocol.TrustRequest, 1, path);
        process.StandardInput.Close();
        var result = Text(reader);
        Assert.Equal(ShellHostProtocol.Status.Text, result.Item1);
        Assert.True(SignatureTrustAnswer.TryParse(result.Item2, out var answer));
        Assert.False(answer.NotACabinet);
        Assert.Equal(unchecked((int)0x800B0100), answer.Embedded);
        Assert.Null(answer.Catalog);
        var identity = ProtectedHexFile.Identity(source.HeldFile);
        Assert.Equal(identity.VolumeSerial, answer.VolumeSerial);
        Assert.Equal(BinaryPrimitives.ReadUInt128LittleEndian(Convert.FromHexString(identity.FileId)), answer.FileId);
        Assert.True(result.Item2.Length <= 80);
        Assert.Equal(-1, process.StandardOutput.BaseStream.ReadByte());
        Assert.True(process.WaitForExit(10_000));
        Assert.Equal(0, process.ExitCode);
    }

    [Fact]
    public void A_request_of_another_kind_ends_the_trust_mode_with_code_3()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        string helper = ShellHostClient.FindExecutable() ?? throw new FileNotFoundException("Shell helper is missing.");
        using var process = Process.Start(new ProcessStartInfo(helper, ShellHostProtocol.TrustArgument)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
        }) ?? throw new IOException("Trust helper did not start.");
        using var reader = new BinaryReader(process.StandardOutput.BaseStream);
        using var writer = new BinaryWriter(process.StandardInput.BaseStream);
        Assert.Equal((ShellHostProtocol.Status.Text, ShellHostProtocol.ReadyMessage), Text(reader));
        ShellHostProtocol.WriteRequest(writer, (byte)ShellImageKind.Thumbnail, 1, Cabinet());
        process.StandardInput.Close();
        Assert.Equal(-1, process.StandardOutput.BaseStream.ReadByte());
        Assert.True(process.WaitForExit(10_000));
        Assert.Equal(3, process.ExitCode);
    }

    [Fact]
    public void The_serve_mode_is_unchanged()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        string helper = ShellHostClient.FindExecutable() ?? throw new FileNotFoundException("Shell helper is missing.");
        using var process = Process.Start(new ProcessStartInfo(helper, ShellHostProtocol.ServeArgument)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
        }) ?? throw new IOException("Shell picture helper did not start.");
        using var reader = new BinaryReader(process.StandardOutput.BaseStream);
        using var writer = new BinaryWriter(process.StandardInput.BaseStream);
        Assert.Equal((ShellHostProtocol.Status.Text, ShellHostProtocol.ReadyMessage), Text(reader));
        ShellHostProtocol.WriteRequest(writer, ShellHostProtocol.TrustRequest, 1, Cabinet());
        process.StandardInput.Close();
        Assert.Equal(-1, process.StandardOutput.BaseStream.ReadByte());
        Assert.True(process.WaitForExit(10_000));
        Assert.Equal(3, process.ExitCode);
    }

    [Fact]
    public void A_structurally_signed_cabinet_is_untrusted_and_a_changed_one_has_a_bad_digest()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        byte[] signed = new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored([1, 2, 3]))
            .AddFile("signed.txt", 0, 0, 3).Sign(CabSignedFixture.Build).Build();
        string path = Path.Combine(_folder, "signed.cab");
        File.WriteAllBytes(path, signed);
        string helper = ShellHostClient.FindExecutable() ?? throw new FileNotFoundException("Shell helper is missing.");
        Assert.Equal(unchecked((int)0x800B0109), Ask(helper, path).Embedded);
        int dataAt = signed.AsSpan().IndexOf(new byte[] { 1, 2, 3 });
        Assert.InRange(dataAt, 0, signed.Length - 3);
        signed[dataAt] ^= 1;
        File.WriteAllBytes(path, signed);
        Assert.Equal(unchecked((int)0x80096010), Ask(helper, path).Embedded);

        byte[] wrongLink = new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored([1, 2, 3]))
            .AddFile("signed.txt", 0, 0, 3).Sign(CabSignedFixture.BuildWithWrongLinkHash).Build();
        File.WriteAllBytes(path, wrongLink);
        Assert.Equal(unchecked((int)0x80096010), Ask(helper, path).Embedded);
    }

    [Fact]
    public void A_file_that_is_not_a_cabinet_answers_notcab()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        string helper = ShellHostClient.FindExecutable() ?? throw new FileNotFoundException("Shell helper is missing.");
        var pe = Ask(helper, typeof(CabinetTrustTests).Assembly.Location);
        Assert.True(pe.NotACabinet);
        Assert.Null(pe.Catalog);

        string text = Path.Combine(_folder, "plain.txt");
        File.WriteAllText(text, "This is not an Authenticode subject.");
        using var process = Process.Start(new ProcessStartInfo(helper, ShellHostProtocol.TrustArgument)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
        }) ?? throw new IOException("Trust helper did not start.");
        using var reader = new BinaryReader(process.StandardOutput.BaseStream);
        using var writer = new BinaryWriter(process.StandardInput.BaseStream);
        Assert.Equal((ShellHostProtocol.Status.Text, ShellHostProtocol.ReadyMessage), Text(reader));
        ShellHostProtocol.WriteRequest(writer, ShellHostProtocol.TrustRequest, 1, text);
        process.StandardInput.Close();
        Assert.Equal(-1, process.StandardOutput.BaseStream.ReadByte());
        Assert.True(process.WaitForExit(10_000));
        Assert.Equal(4, process.ExitCode);
    }

    [Fact]
    public void The_helper_runs_at_low_integrity()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        string helper = ShellHostClient.FindExecutable() ?? throw new FileNotFoundException("Shell helper is missing.");
        using var worker = RestrictedProcess.Start(helper, ShellHostProtocol.TrustArgument,
            lowIntegrity: true, memoryLimitBytes: 1L << 30, requireLowIntegrity: true);
        Assert.True(worker.LowIntegrity);
        using var child = Process.GetProcessById(worker.ProcessId);
        if (!OpenProcessToken(child.Handle, 0x0008, out var token))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        using (token)
        {
            GetTokenInformation(token, 25, 0, 0, out int needed);
            nint data = Marshal.AllocHGlobal(needed);
            try
            {
                if (!GetTokenInformation(token, 25, data, needed, out _))
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                Assert.Equal("S-1-16-4096", new SecurityIdentifier(Marshal.ReadIntPtr(data)).Value);
            }
            finally { Marshal.FreeHGlobal(data); }
        }
        using var reader = new BinaryReader(worker.Output);
        using var writer = new BinaryWriter(worker.Input);
        Assert.Equal((ShellHostProtocol.Status.Text, ShellHostProtocol.ReadyMessage), Text(reader));
        ShellHostProtocol.WriteRequest(writer, ShellHostProtocol.TrustRequest, 1, Cabinet());
        Assert.Equal(ShellHostProtocol.Status.Text, Text(reader).Item1);
        worker.Input.Dispose();
        Assert.True(child.WaitForExit(10_000));
        Assert.Equal(0, child.ExitCode);
    }

    [Fact]
    public void Only_the_end_of_the_catalog_search_counts_as_no_catalog()
    {
        // ERROR_NOT_FOUND ends the search; a failed catalog database query must abort the request instead of
        // reading as "no catalog" (review finding S-01).
        Assert.True(CabinetTrust.CatalogSearchEnded(1168));
        foreach (int error in new[] { 0, 5, 1722, 87 })
            Assert.Equal(error, Assert.Throws<Win32Exception>(() => CabinetTrust.CatalogSearchEnded(error)).NativeErrorCode);
    }

    [Fact]
    public unsafe void The_request_carries_the_no_window_no_revocation_and_cache_only_flags()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        Assert.Equal(new Guid("C689AABA-8E78-11D0-8C47-00C04FC295EE"), CabinetTrust.CabinetSubject);
        foreach (uint choice in new uint[] { 1, 2 })
        {
            var data = CabinetTrust.TrustData(choice, (void*)1);
            Assert.Equal((uint)sizeof(CabinetTrust.WintrustData), data.Size);
            Assert.Equal(2u, data.UiChoice);
            Assert.Equal(0u, data.RevocationChecks);
            Assert.Equal(0x1010u, data.ProviderFlags);
            Assert.Equal(1u, data.StateAction);
            Assert.Equal(choice, data.Choice);
            Assert.Equal((nint)1, (nint)data.Subject);

            // Each call: WTD_STATEACTION_VERIFY, then always WTD_STATEACTION_CLOSE with the same action, choice, subject
            // and flags, also after the verification failed; the verification's result is returned.
            foreach (int first in new[] { 0, unchecked((int)0x800B0100) })
            {
                var calls = new List<(Guid Action, uint StateAction, uint Choice, nint Subject, uint Flags, uint Ui)>();
                int result = CabinetTrust.Verify(choice, (void*)7, (action, trust) =>
                {
                    calls.Add((*action, trust->StateAction, trust->Choice, (nint)trust->Subject, trust->ProviderFlags, trust->UiChoice));
                    return calls.Count == 1 ? first : unchecked((int)0x80004005);
                });
                Assert.Equal(first, result);
                var verify = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
                Assert.Equal([(verify, 1u, choice, (nint)7, 0x1010u, 2u), (verify, 2u, choice, (nint)7, 0x1010u, 2u)], calls);
            }
        }
        string path = Cabinet();
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Guid subject = CabinetTrust.CabinetSubject;
        fixed (char* name = path)
        {
            var info = CabinetTrust.FileInfo(name, file, &subject);
            Assert.Equal((uint)sizeof(CabinetTrust.WintrustFileInfo), info.Size);
            Assert.Equal((nint)name, (nint)info.Path);
            Assert.Equal(file.DangerousGetHandle(), info.File);
            Assert.Equal((nint)(&subject), (nint)info.KnownSubject);
        }
    }

    [Fact]
    public void The_catalog_search_takes_the_first_accepted_catalog_and_the_state_pair_follows()
    {
        const int untrustedRoot = unchecked((int)0x800B0109), noSignature = unchecked((int)0x800B0100);
        const int notTrusted = unchecked((int)0x800B0004), badDigest = unchecked((int)0x80096010);
        var asked = new List<string>();
        IEnumerable<int> Script(string algorithm, int[] sha256, int[] sha1)
        {
            asked.Add(algorithm);
            return algorithm == "SHA256" ? sha256 : sha1;
        }

        // Two catalogs hold the file: Windows refuses the first and accepts the second. The search ends there, before
        // SHA-1 membership is asked; an unsigned cabinet then has the state of an accepted catalog (CAB-S-03).
        Assert.Equal(0, CabinetTrust.SearchCatalogs(algorithm => Script(algorithm, [untrustedRoot, 0], [badDigest])));
        Assert.Equal(["SHA256"], asked);
        Assert.Equal(CabUiText.Text("CAB-S-03"), State(carriesSignature: false, noSignature, 0));

        // Only SHA-1 membership, beside a good embedded signature: the SHA-1 search finds the accepted catalog after an
        // empty SHA-256 search, and the state is both accepted (CAB-S-02).
        asked.Clear();
        int? sha1Only = CabinetTrust.SearchCatalogs(algorithm => Script(algorithm, [], [0]));
        Assert.Equal(0, sha1Only);
        Assert.Equal(["SHA256", "SHA1"], asked);
        Assert.Equal(CabUiText.Text("CAB-S-02"), State(carriesSignature: true, 0, sha1Only));

        // A catalog verification that fails and no embedded signature area: the refusal is the catalog's result, and
        // the state is no accepted catalog (CAB-S-04). The first refusal stays the result across both algorithms.
        int? refused = CabinetTrust.SearchCatalogs(algorithm => Script(algorithm, [notTrusted], [badDigest]));
        Assert.Equal(notTrusted, refused);
        Assert.Equal(CabUiText.Text("CAB-S-04"), State(carriesSignature: false, noSignature, refused));
        Assert.Null(CabinetTrust.SearchCatalogs(_ => []));

        // A search that ends early disposes the enumeration it stopped, which releases what that enumeration holds.
        bool released = false;
        IEnumerable<int> Held()
        {
            try { yield return 0; yield return untrustedRoot; }
            finally { released = true; }
        }
        Assert.Equal(0, CabinetTrust.SearchCatalogs(_ => Held()));
        Assert.True(released);

        // The structural state and Windows' answer travel as the helper's line and are mapped by the parent.
        static string State(bool carriesSignature, int embedded, int? catalog)
        {
            string line = SignatureTrustAnswer.Format(new SignatureTrustAnswer(false, embedded, catalog, 0x0123456789ABCDEF, 42));
            Assert.True(SignatureTrustAnswer.TryParse(line, out var answer));
            return CabInspector.TrustStatus(CabTrustSituation.Asked,
                new(SignatureTrustOutcome.Checked, answer.Embedded, answer.Catalog), carriesSignature, false);
        }
    }

    [Fact]
    public unsafe void The_catalog_member_names_the_file_its_hash_and_the_catalog()
    {
        string path = Cabinet();
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        byte* hash = stackalloc byte[32];
        fixed (char* catalog = @"C:\catalog.cat")
        fixed (char* tag = "00FF")
        fixed (char* member = path)
        {
            var info = CabinetTrust.CatalogMember(catalog, tag, member, file, hash, 32, 99);
            Assert.Equal((uint)sizeof(CabinetTrust.WintrustCatalogInfo), info.Size);
            Assert.Equal(0u, info.CatalogVersion);
            Assert.Equal((nint)catalog, (nint)info.CatalogPath);
            Assert.Equal((nint)tag, (nint)info.MemberTag);
            Assert.Equal((nint)member, (nint)info.MemberPath);
            Assert.Equal(file.DangerousGetHandle(), info.MemberFile);
            Assert.Equal((nint)hash, (nint)info.CalculatedHash);
            Assert.Equal(32u, info.HashLength);
            Assert.Equal((nint)0, info.CatalogContext);
            Assert.Equal((nint)99, info.Admin);
        }
        Assert.Equal(["SHA256", "SHA1"], CabinetTrust.CatalogAlgorithms);
    }

    [Fact]
    public void Windows_own_cabinets_give_the_states_of_EX7()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("FILECAT_CAB_SYSTEM_SIGNED") != "1")
        {
            Assert.Skip("Requires the Windows system-cabinet test lane.");
            return;
        }
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string temp = Path.Combine(windows, "Temp") + Path.DirectorySeparatorChar;
        string helper = ShellHostClient.FindExecutable() ?? throw new FileNotFoundException("Shell helper is missing.");
        var verifier = new CabinetTrustVerifier(helper);
        var found = new HashSet<string>(StringComparer.Ordinal);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        TestContext.Current.TestOutputHelper?.WriteLine("OS: " + Environment.OSVersion.VersionString);
        foreach (string path in Directory.EnumerateFiles(windows, "*.cab", options))
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            if (path.StartsWith(temp, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                using var source = new FileContentSource(path);
                string? before = SourceChangeToken.FromHandle(source.HeldFile);
                var report = CabInspector.Inspect(source, TestContext.Current.CancellationToken,
                    verifierOverride: verifier);
                var signature = report?.Sections.FirstOrDefault(section => section.Title == "Signature");
                if (signature is null) continue;
                bool carries = signature.Fields.Any(field => field.Name == "Kind");
                string status = signature.Fields.Single(field => field.Name == "Status").Value;
                string? category = carries &&
                    (status == CabUiText.Text("CAB-S-01") || status == CabUiText.Text("CAB-S-02"))
                    ? "embedded" : !carries && status == CabUiText.Text("CAB-S-03")
                    ? "catalog" : !carries && status == CabUiText.Text("CAB-S-04")
                    ? "neither" : null;
                if (category is null || found.Contains(category)) continue;
                var native = Ask(helper, path);
                var identity = ProtectedHexFile.Identity(source.HeldFile);
                Assert.Equal(identity.VolumeSerial, native.VolumeSerial);
                Assert.Equal(BinaryPrimitives.ReadUInt128LittleEndian(Convert.FromHexString(identity.FileId)), native.FileId);
                Assert.False(native.NotACabinet);
                Assert.True(SourceChangeToken.Holds(SourceChangeToken.FromHandle(source.HeldFile), before));
                Assert.Equal(CabInspector.TrustStatus(CabTrustSituation.Asked,
                    new(SignatureTrustOutcome.Checked, native.Embedded, native.Catalog), carries, false), status);
                using var data = File.OpenRead(path);
                TestContext.Current.TestOutputHelper?.WriteLine($"{category}: {path} SHA256={Convert.ToHexString(SHA256.HashData(data))} embedded=0x{native.Embedded:X8} catalog={(native.Catalog is null ? "none" : $"0x{native.Catalog:X8}")}");
                found.Add(category);
                if (found.Count == 3) break;
            }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
        }
        Assert.Contains("embedded", found);
        Assert.Contains("catalog", found);
        Assert.Contains("neither", found);
    }

    private static SignatureTrustAnswer Ask(string helper, string path)
    {
        using var process = Process.Start(new ProcessStartInfo(helper, ShellHostProtocol.TrustArgument)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
        }) ?? throw new IOException("Trust helper did not start.");
        using var reader = new BinaryReader(process.StandardOutput.BaseStream);
        using var writer = new BinaryWriter(process.StandardInput.BaseStream);
        Assert.Equal((ShellHostProtocol.Status.Text, ShellHostProtocol.ReadyMessage), Text(reader));
        ShellHostProtocol.WriteRequest(writer, ShellHostProtocol.TrustRequest, 1, path);
        var response = Text(reader);
        Assert.Equal(ShellHostProtocol.Status.Text, response.Item1);
        Assert.True(SignatureTrustAnswer.TryParse(response.Item2, out var answer));
        Assert.Equal(-1, process.StandardOutput.BaseStream.ReadByte());
        Assert.True(process.WaitForExit(10_000));
        Assert.Equal(0, process.ExitCode);
        return answer;
    }

    private static (ShellHostProtocol.Status, string) Text(BinaryReader reader)
    {
        var result = ShellHostProtocol.ReadResponse(reader);
        return (result.Status, result.Message ?? "");
    }

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(nint process, uint access, out Microsoft.Win32.SafeHandles.SafeAccessTokenHandle token);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetTokenInformation(Microsoft.Win32.SafeHandles.SafeAccessTokenHandle token,
        int kind, nint data, int size, out int needed);
}
