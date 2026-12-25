using System.Security.Cryptography.X509Certificates;
using FileCat.Core.Inspect;
using FileCat.ShellHost;
using FileCat.Tests;
using Variant = FileCat.Tests.CabSignedFixture.Variant;
using Stamps = FileCat.Tests.CabSignedFixture.Stamps;
using Flaw = FileCat.Tests.CabSignedFixture.StampFlaw;

namespace FileCat.Platform.Windows.Tests;

// The root guard's own answer against Windows' (CABS Q-6). Every fixture here is signed by test certificates that no root
// program lists, so asking Windows about it, without the guard, adds no root to any store: these tests may ask.
public sealed partial class CabinetTrustTests
{
    /// <summary>
    /// The signatures the guard's answer is compared on: signers and their certificates, time stamps that verify and
    /// that do not, and each again with one byte of the cabinet's payload changed. Windows' answers for them, on the
    /// Q-6 host and in the Q-6 sandbox, fixed the order of <c>CabinetTrust.SignatureAnswer</c>.
    /// </summary>
    internal static IEnumerable<(string Name, byte[] Bytes)> TrustVariants()
    {
        var variants = new (string Name, Func<byte[], byte[]> Build)[]
        {
            ("signed", CabSignedFixture.Build),
            ("wrong-link-hash", CabSignedFixture.BuildWithWrongLinkHash),
            ("no-signer", CabSignedFixture.BuildWithoutSigner),
            ("nested", cabinet => CabSignedFixture.BuildWithNestedSignatures(cabinet, 1)),
            ("stamper-outside", CabSignedFixture.BuildWithTimeStampCertificateOutside),
            ("bad-signature", With(new Variant { BadSignature = true })),
            ("no-certificate", With(new Variant { SignerCertificate = false })),
            ("no-certificate-unrelated", With(new Variant { SignerCertificate = false, UnrelatedCertificate = true })),
            ("two", With(new Variant { SecondSigner = true })),
            ("two-second-no-certificate", With(new Variant { SecondSigner = true, SecondCertificate = false })),
            ("two-first-no-certificate", With(new Variant { SecondSigner = true, SignerCertificate = false })),
            ("two-no-certificates", With(new Variant { SecondSigner = true, SignerCertificate = false, SecondCertificate = false })),
            ("two-no-certificates-unrelated",
                With(new Variant { SecondSigner = true, SignerCertificate = false, SecondCertificate = false, UnrelatedCertificate = true })),
            ("two-bad-second", With(new Variant { SecondSigner = true, BadSecondSignature = true })),
            ("two-bad-both", With(new Variant { SecondSigner = true, BadSignature = true, BadSecondSignature = true })),
            ("two-bad-first-second-no-certificate",
                With(new Variant { SecondSigner = true, BadSignature = true, SecondCertificate = false })),
            ("two-first-no-certificate-bad-second",
                With(new Variant { SecondSigner = true, SignerCertificate = false, BadSecondSignature = true })),
            ("cs-placeholder", With(new Variant { Stamps = Stamps.PlaceholderCountersignature })),
            ("tok-placeholder", With(new Variant { Stamps = Stamps.PlaceholderToken })),
            ("placeholders", CabSignedFixture.BuildWithTimeStamps),
            ("cs-valid", With(new Variant { Stamps = Stamps.ValidCountersignature })),
            ("tok-valid", With(new Variant { Stamps = Stamps.ValidToken })),
            ("both-valid", With(new Variant { Stamps = Stamps.ValidCountersignature | Stamps.ValidToken })),
            ("tok-valid-cs-placeholder", With(new Variant { Stamps = Stamps.ValidToken | Stamps.PlaceholderCountersignature })),
            ("cs-valid-tok-placeholder", With(new Variant { Stamps = Stamps.ValidCountersignature | Stamps.PlaceholderToken })),
            ("tok-first-placeholder-cs-valid",
                With(new Variant { Stamps = Stamps.ValidCountersignature | Stamps.PlaceholderToken, CountersignatureFiller = 4000 })),
            ("tok-first-both-bad",
                With(new Variant { Stamps = Stamps.ValidCountersignature | Stamps.ValidToken, CountersignatureFiller = 4000, Flaw = Flaw.BadSignature })),
            ("cs-bad-signature", With(new Variant { Stamps = Stamps.ValidCountersignature, Flaw = Flaw.BadSignature })),
            ("cs-without-time", With(new Variant { Stamps = Stamps.ValidCountersignature, Flaw = Flaw.WithoutTime })),
            ("cs-wrong-digest", With(new Variant { Stamps = Stamps.ValidCountersignature, Flaw = Flaw.WrongDigest })),
            ("cs-no-certificate", With(new Variant { Stamps = Stamps.ValidCountersignature, Flaw = Flaw.WithoutCertificate })),
            ("tok-bad-signature", With(new Variant { Stamps = Stamps.ValidToken, Flaw = Flaw.BadSignature })),
            ("tok-wrong-imprint", With(new Variant { Stamps = Stamps.ValidToken, Flaw = Flaw.WrongDigest })),
            ("tok-no-certificate", With(new Variant { Stamps = Stamps.ValidToken, Flaw = Flaw.WithoutCertificate })),
            ("bad-signature-cs-placeholder", With(new Variant { BadSignature = true, Stamps = Stamps.PlaceholderCountersignature })),
            ("cs-placeholder-two-second-no-certificate",
                With(new Variant { Stamps = Stamps.PlaceholderCountersignature, SecondSigner = true, SecondCertificate = false })),
            ("tok-placeholder-two-second-no-certificate",
                With(new Variant { Stamps = Stamps.PlaceholderToken, SecondSigner = true, SecondCertificate = false })),
            ("cs-placeholder-two-bad-second",
                With(new Variant { Stamps = Stamps.PlaceholderCountersignature, SecondSigner = true, BadSecondSignature = true })),
            ("no-certificate-unrelated-cs-placeholder",
                With(new Variant { SignerCertificate = false, UnrelatedCertificate = true, Stamps = Stamps.PlaceholderCountersignature })),
            // Two time stamps of one kind (the guard review's G-03), each order, one of them failing; and a token without
            // a SignerInfo (G-08).
            ("two-cs-first-bad", With(new Variant { Stamps = Stamps.ValidCountersignature, Flaw = Flaw.BadSignature, SecondCountersignature = true })),
            ("two-cs-second-bad",
                With(new Variant { Stamps = Stamps.ValidCountersignature, SecondCountersignature = true, SecondFlaw = Flaw.BadSignature })),
            ("two-cs-filler-first-bad", With(new Variant
                { Stamps = Stamps.ValidCountersignature, Flaw = Flaw.BadSignature, CountersignatureFiller = 4000, SecondCountersignature = true })),
            ("two-cs-both-valid", With(new Variant { Stamps = Stamps.ValidCountersignature, SecondCountersignature = true })),
            ("two-tok-first-bad", With(new Variant { Stamps = Stamps.ValidToken, Flaw = Flaw.BadSignature, SecondToken = true })),
            ("two-tok-second-bad", With(new Variant { Stamps = Stamps.ValidToken, SecondToken = true, SecondFlaw = Flaw.BadSignature })),
            ("two-tok-filler-first-bad",
                With(new Variant { Stamps = Stamps.ValidToken, Flaw = Flaw.BadSignature, TokenFiller = 4000, SecondToken = true })),
            ("two-tok-both-valid", With(new Variant { Stamps = Stamps.ValidToken, SecondToken = true })),
            ("tok-no-signer", With(new Variant { Stamps = Stamps.ValidToken, Flaw = Flaw.WithoutSigner })),
            // Two signers, the first time-stamped (guard review question 6): with the first signer's root installed, the
            // order of the first's time stamp chain and the second signer's chain shows in the trust sandbox.
            ("two-cs-valid", With(new Variant { SecondSigner = true, Stamps = Stamps.ValidCountersignature })),
            ("two-tok-valid", With(new Variant { SecondSigner = true, Stamps = Stamps.ValidToken })),
            // Two tokens in one attribute make Windows answer ERROR_INVALID_PARAMETER; its place among the other errors:
            ("cs-valid-two-tok", With(new Variant { Stamps = Stamps.ValidCountersignature | Stamps.ValidToken, SecondToken = true })),
            ("bad-signature-two-tok", With(new Variant { BadSignature = true, Stamps = Stamps.ValidToken, SecondToken = true })),
            ("no-certificate-unrelated-two-tok",
                With(new Variant { SignerCertificate = false, UnrelatedCertificate = true, Stamps = Stamps.ValidToken, SecondToken = true })),
            ("two-two-tok-second-no-certificate",
                With(new Variant { Stamps = Stamps.ValidToken, SecondToken = true, SecondSigner = true, SecondCertificate = false })),
            // A token checked after a lookup missed the message (trust sandbox run 4): which stores the token signer's first
            // chain lists, and whether Windows then finds a token signer that only a signer store holds.
            ("no-certificate-unrelated-tok-valid",
                With(new Variant { SignerCertificate = false, UnrelatedCertificate = true, Stamps = Stamps.ValidToken })),
            // A token on the SignerInfo encoded second: Windows answered NTE_BAD_HASH for one over its own signature
            // (two-tok-valid); this one is over the signature of the SignerInfo encoded first.
            ("two-tok-over-second-signature",
                With(new Variant { SecondSigner = true, Stamps = Stamps.ValidToken, TokenOverSecondSignature = true })),
            ("no-certificate-unrelated-tok-no-certificate", With(new Variant
                { SignerCertificate = false, UnrelatedCertificate = true, Stamps = Stamps.ValidToken, Flaw = Flaw.WithoutCertificate })),
            // Time stamps whose SignerInfo names its signer by subject key identifier (the guard review's question 5), and
            // signed content that is no Authenticode indirect data (G-04).
            ("cs-valid-key-id", With(new Variant { Stamps = Stamps.ValidCountersignature, KeyIdentifiedStamps = true })),
            ("tok-valid-key-id", With(new Variant { Stamps = Stamps.ValidToken, KeyIdentifiedStamps = true })),
            ("content-data", With(new Variant { ContentType = "1.2.840.113549.1.7.1" })),
            ("content-undecodable", With(new Variant { UndecodableContent = true })),
            // Nested signatures: trust sandbox run 5 showed Windows chaining the nested signature whenever the primary one
            // fails (an untrusted root, a bad digest). Which answer it then gives, with a nested signature by another
            // signer, or a primary one that fails before its chain:
            ("nested-second", With(new Variant { Nested = new Variant { SignerIsSecond = true } })),
            ("nested-wrong-digest", With(new Variant { WrongDigest = true, Nested = new Variant() })),
            ("nested-second-wrong-digest", With(new Variant { WrongDigest = true, Nested = new Variant { SignerIsSecond = true } })),
            ("nested-second-bad-signature", With(new Variant { BadSignature = true, Nested = new Variant { SignerIsSecond = true } })),
            // A ContentInfo of data as a nested signature's or a token's value (V2-06 of the guard verification record):
            // no signed message, which the guard refuses as Windows does instead of failing on its signed-message
            // parameters.
            ("nested-data", With(new Variant { NestedValue = CabSignedFixture.DataContentInfo })),
            ("tok-data", With(new Variant { TokenValue = CabSignedFixture.DataContentInfo })),
            // A countersignature value that is no SignerInfo (V2-13 of the guard verification record): refused by the
            // decoder; Windows answers TRUST_E_COUNTER_SIGNER, as for one that does not verify.
            ("cs-data", With(new Variant { CountersignatureValue = CabSignedFixture.DataContentInfo })),
            // Two signers with the time-stamped one first (V2-11 of the guard verification record; the second SignerInfo
            // padded so that it sorts after the stamped one): whether Windows checks the first signer's time stamp before
            // the second signer's chain, with each root missing in turn in the trust sandbox's stages.
            ("stamped-first-cs-valid", With(new Variant { SecondSigner = true, Stamps = Stamps.ValidCountersignature, SecondSignerFiller = 8000 })),
            ("stamped-first-tok-valid", With(new Variant { SecondSigner = true, Stamps = Stamps.ValidToken, SecondSignerFiller = 8000 })),
        };
        foreach (var (name, build) in variants)
        {
            byte[] bytes = new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored([1, 2, 3])).AddFile("signed.txt", 0, 0, 3)
                .Sign(build).Build();
            yield return (name, bytes);
            byte[] changed = (byte[])bytes.Clone();
            changed[changed.AsSpan().IndexOf(new byte[] { 1, 2, 3 })] ^= 1;
            yield return (name + "-changed", changed);
        }

        static Func<byte[], byte[]> With(Variant variant) => cabinet => CabSignedFixture.Build(cabinet, variant);
    }

    [Fact]
    public void The_guard_s_answer_is_Windows_answer_for_every_test_signature()
    {
        // CABS Q-3 and Q-6: where the guard keeps Windows from being asked, its answer is the one Windows gives; where it
        // lets Windows be asked, Windows answers; where it declines (RootNotAdded), it claims no answer of Windows. No
        // root of these fixtures is installed, so every chain the guard builds needs one, and the guard answers whenever
        // it builds a chain.
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        string path = Path.Combine(_folder, "parity.cab");
        var differences = new List<string>();
        foreach (var (name, bytes) in TrustVariants())
        {
            File.WriteAllBytes(path, bytes);
            var (guarded, windows, chains) = Answer(path, out _);
            if (!Agrees(guarded, windows) || chains.Count != 0 && guarded is null)
                differences.Add(FormattableString.Invariant(
                    $"{name}: guard {guarded:X8}, Windows {windows:X8}, chains [{string.Join("; ", chains)}]"));
        }
        Assert.True(differences.Count == 0, string.Join(Environment.NewLine, differences));
    }

    [Fact]
    public void The_trust_sandbox_writes_its_inputs()
    {
        // The Windows Sandbox lane of eng/validation/cab-archive/trust-sandbox: the fixtures, and the test certificates
        // that its stages install in the sandbox's stores. Nothing runs without FILECAT_CAB_TRUST_SANDBOX_INPUT.
        string? folder = Environment.GetEnvironmentVariable("FILECAT_CAB_TRUST_SANDBOX_INPUT");
        if (string.IsNullOrEmpty(folder)) Assert.Skip("Set FILECAT_CAB_TRUST_SANDBOX_INPUT to write the trust sandbox's inputs.");
        string cabs = Path.Combine(folder, "cabs");
        Directory.CreateDirectory(cabs);
        foreach (var (name, bytes) in TrustVariants()) File.WriteAllBytes(Path.Combine(cabs, name + ".cab"), bytes);
        foreach (var (name, certificate) in new[]
                 {
                     ("signer", CabSignedFixture.SignerCertificate), ("second", CabSignedFixture.SecondSignerCertificate),
                     ("countersigner", CabSignedFixture.CounterSignerCertificate), ("stamper", CabSignedFixture.StamperCertificate),
                     ("second-countersigner", CabSignedFixture.SecondCounterSignerCertificate),
                     ("second-stamper", CabSignedFixture.SecondStamperCertificate), ("unrelated", CabSignedFixture.UnrelatedCertificate),
                 })
            File.WriteAllBytes(Path.Combine(folder, name + ".cer"), certificate.RawData);
    }

    [Fact]
    public void A_trust_sandbox_stage_finds_the_guard_s_answer_to_be_Windows()
    {
        // One stage of the trust sandbox (run as its standard user, with test certificates in the stores the stage names):
        // the parity of The_guard_s_answer_is_Windows_answer_for_every_test_signature where roots are installed, written
        // line by line for the record. Nothing runs without FILECAT_CAB_TRUST_SANDBOX_CABS.
        string? cabs = Environment.GetEnvironmentVariable("FILECAT_CAB_TRUST_SANDBOX_CABS");
        string? output = Environment.GetEnvironmentVariable("FILECAT_CAB_TRUST_SANDBOX_OUT");
        if (string.IsNullOrEmpty(cabs) || string.IsNullOrEmpty(output))
            Assert.Skip("Set FILECAT_CAB_TRUST_SANDBOX_CABS and FILECAT_CAB_TRUST_SANDBOX_OUT in a trust sandbox stage.");
        var lines = new List<string>();
        bool same = true;
        foreach (string path in cabs.Split(';'))
        {
            string started = DateTime.UtcNow.ToString("o");
            var (guarded, windows, chains) = Answer(path, out DateTime asked);
            bool agrees = Agrees(guarded, windows);
            same &= agrees;
            string kind = !agrees ? "DIFF" : guarded is null ? "asked" : Declined(guarded) ? "declined" : "same";
            lines.Add(FormattableString.Invariant(
                $"{started}\t{Path.GetFileName(path)}\t{kind}\tguard={(guarded is int code ? $"{code:X8}" : "null")}\twindows={windows:X8}\tchains={string.Join("; ", chains)}\tasked={asked:o}"));
        }
        File.AppendAllLines(output, lines);
        Assert.True(same, string.Join(Environment.NewLine, lines));
    }

    [Fact]
    public unsafe void A_trust_sandbox_catalog_stage_records_the_guard_s_chains_before_each_Windows_catalog_check()
    {
        // The guard review's question 4, in the trust sandbox: for each catalog that lists a system file, one line with the
        // time of the guard's first chain of the catalog's signer and the time Windows was asked about the file against
        // that catalog, so that the checker compares Windows' chains in the CAPI2 log with the guard's. Nothing runs
        // without FILECAT_CAB_TRUST_SANDBOX_CATALOG_FILES.
        string? files = Environment.GetEnvironmentVariable("FILECAT_CAB_TRUST_SANDBOX_CATALOG_FILES");
        string? output = Environment.GetEnvironmentVariable("FILECAT_CAB_TRUST_SANDBOX_OUT");
        if (string.IsNullOrEmpty(files) || string.IsNullOrEmpty(output))
            Assert.Skip("Set FILECAT_CAB_TRUST_SANDBOX_CATALOG_FILES and FILECAT_CAB_TRUST_SANDBOX_OUT in a trust sandbox stage.");
        var lines = new List<string>();
        foreach (string path in files.Split(';'))
        {
            if (!File.Exists(path)) continue;
            int count = 0;
            DateTime? start = null;
            var chains = new List<string>();
            using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            int? result = CabinetTrust.VerifyCatalogs(path, file, (certificate, store, flags, usage, time) =>
            {
                start ??= DateTime.UtcNow;
                uint status = CabinetTrust.NativeChainCall(certificate, store, flags, usage, time);
                using var copy = new X509Certificate2(certificate);
                chains.Add(FormattableString.Invariant(
                    $"{copy.GetNameInfo(X509NameType.SimpleName, false)}|{(usage.Length == 0 ? "-" : usage)}|{flags:X}|{time:o}|{status:X}"));
                return status;
            }, (action, data) =>
            {
                if (data->StateAction != 1) return CabinetTrust.NativeTrustCall(action, data);
                DateTime asked = DateTime.UtcNow;
                int windows = CabinetTrust.NativeTrustCall(action, data);
                lines.Add(CatalogLine(start ?? asked, $"{Path.GetFileName(path)}#{++count}", "asked", "null", windows, chains, asked));
                start = null;
                chains.Clear();
                return windows;
            });
            if (start is DateTime guarded && result is int verdict)
                lines.Add(CatalogLine(guarded, $"{Path.GetFileName(path)}#{++count}",
                    Declined(verdict) ? "declined" : "same", $"{verdict:X8}", verdict, chains, DateTime.UtcNow));
        }
        File.AppendAllLines(output, lines);
        Assert.NotEmpty(lines);

        static string CatalogLine(DateTime started, string name, string kind, string guard, int windows, List<string> chains, DateTime asked) =>
            FormattableString.Invariant(
                $"{started:o}\t{name}\t{kind}\tguard={guard}\twindows={windows:X8}\tchains={string.Join("; ", chains)}\tasked={asked:o}");
    }

    [Fact]
    public void A_trust_sandbox_program_stage_records_the_guard_and_Windows_for_signed_programs()
    {
        // The guard review's question 2, in the trust sandbox: for each signed program (a portable executable, whose
        // Authenticode signature Windows checks as it checks a cabinet's), the guard's chains (CabinetTrust.RootGuard) and
        // then Windows' own check with the helper's flags, also where the guard would keep Windows from being asked: the
        // store snapshots show whether Windows added a root, and the checker compares the chains of the rows the guard
        // let through. With FILECAT_CAB_TRUST_SANDBOX_GUARD_ONLY=1 only the guard's chains are built, so that a store
        // snapshot after the stage shows what the guard's own builds add (V2-01 of the guard verification record).
        // Nothing runs without FILECAT_CAB_TRUST_SANDBOX_PROGRAMS.
        string? programs = Environment.GetEnvironmentVariable("FILECAT_CAB_TRUST_SANDBOX_PROGRAMS");
        string? output = Environment.GetEnvironmentVariable("FILECAT_CAB_TRUST_SANDBOX_OUT");
        if (string.IsNullOrEmpty(programs) || string.IsNullOrEmpty(output))
            Assert.Skip("Set FILECAT_CAB_TRUST_SANDBOX_PROGRAMS and FILECAT_CAB_TRUST_SANDBOX_OUT in a trust sandbox stage.");
        bool guardOnly = Environment.GetEnvironmentVariable("FILECAT_CAB_TRUST_SANDBOX_GUARD_ONLY") == "1";
        var lines = new List<string>();
        foreach (string path in programs.Split(';'))
        {
            string started = DateTime.UtcNow.ToString("o");
            var chains = new List<string>();
            int? guarded = CabinetTrust.RootGuard(path, (certificate, store, flags, usage, time) =>
            {
                uint status = CabinetTrust.NativeChainCall(certificate, store, flags, usage, time);
                using var copy = new X509Certificate2(certificate);
                chains.Add(FormattableString.Invariant(
                    $"{copy.GetNameInfo(X509NameType.SimpleName, false)}|{(usage.Length == 0 ? "-" : usage)}|{flags:X}|{time:o}|{status:X}"));
                return status;
            });
            if (guardOnly)
            {
                lines.Add(FormattableString.Invariant(
                    $"{started}\t{Path.GetFileName(path)}\tguard-only\tguard={(guarded is int only ? $"{only:X8}" : "null")}\twindows=none\tchains={string.Join("; ", chains)}"));
                continue;
            }
            DateTime asked = DateTime.UtcNow;
            int windows;
            using (var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                windows = CabinetTrust.VerifyFile(path, file, PortableExecutableSubject, CabinetTrust.NativeTrustCall);
            string kind = !Agrees(guarded, windows) ? "DIFF" : guarded is null ? "asked" : Declined(guarded) ? "declined" : "same";
            lines.Add(FormattableString.Invariant(
                $"{started}\t{Path.GetFileName(path)}\t{kind}\tguard={(guarded is int code ? $"{code:X8}" : "null")}\twindows={windows:X8}\tchains={string.Join("; ", chains)}\tasked={asked:o}"));
        }
        File.AppendAllLines(output, lines);
        Assert.NotEmpty(lines);
    }

    [Fact]
    public void The_guard_alone_surveys_its_answers_over_signed_files()
    {
        // V2-08 of the guard verification record: how often the guard declines on real signed files and which chains make
        // it, with the roots this computer has. The guard alone builds its chains, with root auto update off as always:
        // nothing is added and Windows is never asked. One line per file: the guard's answer (null where Windows would be
        // asked), the milliseconds it took, the number of chain builds, each build's flags, usage, status and end
        // certificate's name, and the path.
        // Nothing runs without FILECAT_CAB_GUARD_SURVEY (a file listing the files, one per line) and
        // FILECAT_CAB_GUARD_SURVEY_OUT.
        string? list = Environment.GetEnvironmentVariable("FILECAT_CAB_GUARD_SURVEY");
        string? output = Environment.GetEnvironmentVariable("FILECAT_CAB_GUARD_SURVEY_OUT");
        if (string.IsNullOrEmpty(list) || string.IsNullOrEmpty(output))
            Assert.Skip("Set FILECAT_CAB_GUARD_SURVEY and FILECAT_CAB_GUARD_SURVEY_OUT to survey the guard over signed files.");
        var lines = new List<string>();
        foreach (string path in File.ReadAllLines(list))
        {
            if (path.Length == 0 || !File.Exists(path)) continue;
            var chains = new List<string>();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            string result;
            try
            {
                int? guarded = CabinetTrust.RootGuard(path, (certificate, store, flags, usage, time) =>
                {
                    uint status = CabinetTrust.NativeChainCall(certificate, store, flags, usage, time);
                    using var copy = new X509Certificate2(certificate);
                    chains.Add(FormattableString.Invariant(
                        $"{flags:X}|{(usage.Length == 0 ? "-" : usage)}|{status:X}|{copy.GetNameInfo(X509NameType.SimpleName, false)}"));
                    return status;
                });
                result = guarded is int code ? code.ToString("X8") : "null";
            }
            catch (Exception error) { result = $"error {error.GetType().Name} {error.HResult:X8}"; }
            lines.Add(FormattableString.Invariant(
                $"{result}\t{clock.Elapsed.TotalMilliseconds:F1}\t{chains.Count}\t{string.Join(";", chains)}\t{path}"));
        }
        File.WriteAllLines(output, lines);
        Assert.NotEmpty(lines);
    }

    /// <summary>The subject interface package of portable executables (<c>WINTRUST</c>'s PE SIP).</summary>
    private static readonly Guid PortableExecutableSubject = new("C689AAB8-8E78-11D0-8C47-00C04FC295EE");

    /// <summary>Whether the guard's answer stands for Windows': Windows asked (null), the same code, or a check the guard
    /// declined, which claims no answer of Windows.</summary>
    private static bool Agrees(int? guarded, int windows) => guarded is null || guarded == windows || Declined(guarded);

    /// <summary>Whether the guard declined, claiming no answer of Windows: for a missing root (0xA0CA0001) or a distrusted
    /// certificate (0xA0CA0002, R-05 of the focused verification of the guard).</summary>
    private static bool Declined(int? guarded) =>
        guarded is SignatureTrustAnswer.RootNotAdded or SignatureTrustAnswer.DistrustedNotChecked;

    /// <summary>The guard's answer for the cabinet at <paramref name="path"/> with the chains it built (end certificate,
    /// usage, error status), and Windows' own answer, asked without the guard.</summary>
    private static (int? Guarded, int Windows, List<string> Chains) Answer(string path, out DateTime asked)
    {
        var chains = new List<string>();
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        int? guarded = CabinetTrust.GuardedEmbedded(path, file, CabinetTrust.CabinetSubject, (certificate, store, flags, usage, time) =>
        {
            uint status = CabinetTrust.NativeChainCall(certificate, store, flags, usage, time);
            using var copy = new X509Certificate2(certificate);
            chains.Add(FormattableString.Invariant(
                $"{copy.GetNameInfo(X509NameType.SimpleName, false)}|{(usage.Length == 0 ? "-" : usage)}|{flags:X}|{time:o}|{status:X}"));
            return status;
        });
        asked = DateTime.UtcNow;
        int windows = CabinetTrust.VerifyFile(path, file, CabinetTrust.CabinetSubject, CabinetTrust.NativeTrustCall);
        return (guarded, windows, chains);
    }
}
