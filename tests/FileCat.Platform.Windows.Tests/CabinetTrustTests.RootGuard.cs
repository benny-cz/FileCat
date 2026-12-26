using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FileCat.Core.Inspect;
using FileCat.ShellHost;
using FileCat.Tests;
using StampFlaw = FileCat.Tests.CabSignedFixture.StampFlaw;
using Stamps = FileCat.Tests.CabSignedFixture.Stamps;
using Variant = FileCat.Tests.CabSignedFixture.Variant;

namespace FileCat.Platform.Windows.Tests;

// The root guard of the trust helper (EMBEDDED_AND_SIGNATURES §3.3; CABS Q-3 and Q-6): Windows' chain engine adds a root of
// its trusted root list that the computer lacks during any chain build that allows it, so the helper builds each chain its
// verification would build with root auto update off, and asks Windows only when every one reaches an installed root.
public sealed partial class CabinetTrustTests
{
    private const string TestSigner = "FileCat CAB test signature (untrusted)";
    private const string TestCounterSigner = "FileCat CAB test countersignature (untrusted)";
    private const string TestStamper = "FileCat CAB test time stamp (untrusted)";
    private const string TestSecondSigner = "FileCat CAB test second signer (untrusted)";
    private const string TestSecondCounterSigner = "FileCat CAB test second countersignature (untrusted)";
    private const string TestSecondStamper = "FileCat CAB test second time stamp (untrusted)";
    private const string TestUnrelated = "FileCat CAB test unrelated (untrusted)";
    // No chain expected but those of the bags' certificates (BagChainFlags), which find no root missing.
    private static readonly CabinetTrust.ChainCall NoChain = (_, _, flags, _, _) =>
        flags == CabinetTrust.BagChainFlags ? 0u : throw new InvalidOperationException("No chain expected.");

    /// <summary>One chain build the guard asked for: the end certificate's name, the flags, the usage, the validation
    /// time (null: the current time) and the names of the additional store's certificates.</summary>
    private readonly record struct Build(string Subject, uint Flags, string Usage, DateTime? Time, string[] Store);

    [Fact]
    public void The_guard_verdict_is_the_offline_code_of_a_chain_that_needs_a_root_not_installed()
    {
        (uint ErrorStatus, int? Code)[] cases =
        [
            (0x0, null),
            (0x1, null),                                       // Not time valid: Windows decides; no root is missing.
            (0x04000000, null),                                // Explicitly distrusted, installed root: Windows reports it.
            (0x20, unchecked((int)0x800B0109)),                // CERT_TRUST_IS_UNTRUSTED_ROOT: CERT_E_UNTRUSTEDROOT.
            (0x21, unchecked((int)0x800B0109)),
            (0x10000, unchecked((int)0x800B010A)),             // CERT_TRUST_IS_PARTIAL_CHAIN: CERT_E_CHAINING.
            (0x10021, unchecked((int)0x800B010A)),
            (0x04000020, unchecked((int)0x800B0111)),          // With explicit distrust: TRUST_E_EXPLICIT_DISTRUST.
            (0x04010000, unchecked((int)0x800B0111)),
        ];
        foreach (var (errorStatus, code) in cases)
        {
            Assert.Equal(code, CabinetTrust.GuardVerdict(errorStatus));
            // A time stamp's chain that needs a root not installed makes Windows report TRUST_E_TIME_STAMP (Q-6).
            Assert.Equal(code is null ? null : unchecked((int)0x80096005), CabinetTrust.StampVerdict(errorStatus));
        }
        // Windows looks for a signer's certificate that the message lacks in these stores of the user (Q-6), and its
        // chains list Root's certificates first after the message's (trust sandbox run 4).
        Assert.Equal(["ROOT", "TRUST", "CA", "MY"], CabinetTrust.SignerStores);
        Assert.Equal(0x10020u, CabinetTrust.RootBits);
        Assert.Equal(0x04000000u, CabinetTrust.DistrustBit);
        Assert.Equal(0x200u, CabinetTrust.TimeStampTimeFlag); // CERT_CHAIN_TIMESTAMP_TIME
        Assert.Equal(72, CabinetTrust.TimeStampTimeOffset); // CRYPT_TIMESTAMP_INFO.ftTime on 64-bit Windows
        // CERT_CHAIN_PARA keeps the alignment of its nested structures on 64-bit Windows: the requested usage at 8, its
        // count at 16 and the array of OIDs at 24, 32 bytes in all.
        Assert.Equal(8, (int)Marshal.OffsetOf<CabinetTrust.ChainParameters>(nameof(CabinetTrust.ChainParameters.RequestedUsage)));
        Assert.Equal(8, (int)Marshal.OffsetOf<CabinetTrust.UsageMatch>(nameof(CabinetTrust.UsageMatch.Usage)));
        Assert.Equal(8, (int)Marshal.OffsetOf<CabinetTrust.EnhancedKeyUsage>(nameof(CabinetTrust.EnhancedKeyUsage.Identifiers)));
        Assert.Equal(32, Marshal.SizeOf<CabinetTrust.ChainParameters>());
        Assert.Equal(0x104u, CabinetTrust.GuardChainFlags); // CERT_CHAIN_DISABLE_AUTH_ROOT_AUTO_UPDATE | CACHE_ONLY_URL_RETRIEVAL
        // The native call also asks for the other chains (CERT_CHAIN_RETURN_LOWER_QUALITY_CONTEXTS), read from
        // CERT_CHAIN_CONTEXT on 64-bit Windows: their count at 24, the array at 32; the guard's own bit is no CERT_TRUST_ error.
        Assert.Equal(0x80u, CabinetTrust.LowerQualityFlag);
        Assert.Equal(0x80000000u, CabinetTrust.OtherChainNeedsRoot);
        Assert.Equal(24, (int)Marshal.OffsetOf<CabinetTrust.ChainContext>(nameof(CabinetTrust.ChainContext.LowerQualityCount)));
        Assert.Equal(32, (int)Marshal.OffsetOf<CabinetTrust.ChainContext>(nameof(CabinetTrust.ChainContext.LowerQuality)));
    }

    [Fact]
    public void The_root_guard_builds_the_chains_of_every_signer_and_of_its_time_stamp_with_root_update_off()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        string path = Path.Combine(_folder, "stamped.cab");

        // A valid countersignature (guard review G-01): the signer's chain for code signing at the signing time, with and
        // without CERT_CHAIN_TIMESTAMP_TIME, then the countersigner's for time stamping the same two ways; all with root
        // auto update off. A verdict on both of the countersigner's builds is TRUST_E_TIME_STAMP; on one of them only,
        // Windows' build is not known: the guard declines.
        Write(path, new Variant { Stamps = Stamps.ValidCountersignature });
        var built = Guard(path, _ => 0, out int? verdict);
        Assert.Null(verdict);
        DateTime time = StampTime(built[0]);
        Assert.Equal([(TestSigner, CabinetTrust.CodeSigning, 0x104u, (DateTime?)time), (TestSigner, CabinetTrust.CodeSigning, 0x304u, time),
            (TestCounterSigner, CabinetTrust.TimeStamping, 0x104u, time), (TestCounterSigner, CabinetTrust.TimeStamping, 0x304u, time)],
            built.Select(chain => (chain.Subject, chain.Usage, chain.Flags, chain.Time)));
        Guard(path, build => build.Subject == TestCounterSigner ? 0x20u : 0, out verdict);
        Assert.Equal(unchecked((int)0x80096005), verdict);
        Guard(path, build => build.Subject == TestCounterSigner && build.Flags == 0x304 ? 0x20u : 0, out verdict);
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, verdict);

        // A valid token: the signer's chain at the token's time with the token's certificates in its store (G-02); the
        // token's signer without a usage at the current time, then for time stamping at the token's time. A verdict on the
        // token signer's chains is TRUST_E_TIME_STAMP (G-07).
        Write(path, new Variant { Stamps = Stamps.ValidToken });
        built = Guard(path, _ => 0, out verdict);
        Assert.Null(verdict);
        time = StampTime(built[0]);
        Assert.Equal([(TestSigner, CabinetTrust.CodeSigning, 0x104u, (DateTime?)time), (TestSigner, CabinetTrust.CodeSigning, 0x304u, time),
            (TestStamper, "", 0x104u, null), (TestStamper, CabinetTrust.TimeStamping, 0x104u, time),
            (TestStamper, CabinetTrust.TimeStamping, 0x304u, time)],
            built.Select(chain => (chain.Subject, chain.Usage, chain.Flags, chain.Time)));
        Assert.Contains(TestStamper, built[0].Store);
        Guard(path, build => build.Subject == TestStamper ? 0x20u : 0, out verdict);
        Assert.Equal(unchecked((int)0x80096005), verdict);

        // Both: Windows takes the countersignature as the time stamp. The token's chains are built too, but decide nothing
        // known (G-03): a verdict on them alone makes the guard decline.
        Write(path, new Variant { Stamps = Stamps.ValidCountersignature | Stamps.ValidToken });
        built = Guard(path, _ => 0, out verdict);
        Assert.Equal([TestSigner, TestSigner, TestCounterSigner, TestCounterSigner, TestStamper, TestStamper, TestStamper],
            built.Select(chain => chain.Subject));
        Assert.DoesNotContain(TestStamper, built[0].Store);
        Guard(path, build => build.Subject == TestStamper ? 0x20u : 0, out verdict);
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, verdict);

        // A countersignature that does not verify: the signer at the current time, its countersigner for code signing and
        // time stamping; its error, TRUST_E_COUNTER_SIGNER, comes before any chain's.
        Write(path, new Variant { Stamps = Stamps.PlaceholderCountersignature });
        built = Guard(path, _ => 0, out verdict);
        Assert.Equal([(TestSigner, CabinetTrust.CodeSigning, (DateTime?)null), (TestCounterSigner, CabinetTrust.CodeSigning, null),
            (TestCounterSigner, CabinetTrust.TimeStamping, null)], built.Select(chain => (chain.Subject, chain.Usage, chain.Time)));
        Guard(path, build => build.Subject == TestSigner ? 0x20u : 0, out verdict);
        Assert.Equal(unchecked((int)0x80096003), verdict);

        // Every SignerInfo, in order, each chain built: a verdict comes from the first deciding chain that fails (Q-6:
        // Windows chains a second signer and fails the check on its chain).
        Write(path, new Variant { SecondSigner = true });
        built = Guard(path, _ => 0, out verdict);
        Assert.Null(verdict);
        Assert.Equal([TestSigner, TestSecondSigner], built.Select(chain => chain.Subject));
        Guard(path, build => build.Subject == TestSecondSigner ? 0x10000u : 0, out verdict);
        Assert.Equal(unchecked((int)0x800B010A), verdict);
        built = Guard(path, build => build.Subject == TestSigner ? 0x20u : 0x10000u, out verdict);
        Assert.Equal(unchecked((int)0x800B0109), verdict);
        Assert.Equal([TestSigner, TestSecondSigner], built.Select(chain => chain.Subject));

        // A token without a certificate of its own: its signer is found among the message's certificates, and chained.
        File.WriteAllBytes(path, new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored([1, 2, 3]))
            .AddFile("signed.txt", 0, 0, 3).Sign(CabSignedFixture.BuildWithTimeStampCertificateOutside).Build());
        Assert.Null(CabinetTrust.RootGuard(path, (_, _, _, _, _) => 0));

        // A file without a signed message gives Windows nothing to chain: the guard lets it be asked.
        Assert.Null(CabinetTrust.RootGuard(Cabinet(), NoChain));
    }

    [Fact]
    public void A_signer_store_certificate_that_may_issue_a_bag_certificate_is_chained_and_its_missing_root_declines()
    {
        // R-01 of the focused verification: Windows' engine looks for issuers in the signer stores too, and fetches a
        // missing root of its list for a path it explores (program run A, stage p02). A certificate of those stores whose
        // subject is the issuer of a bag certificate is chained by the guard like a bag certificate, deciding nothing; a
        // root missing there keeps Windows from being asked. Without such a certificate in the stores, nothing changes.
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        const string Ca = "FileCat CAB test issuing CA (untrusted)";
        string path = Path.Combine(_folder, "issued.cab");
        Write(path, new Variant { IssuedCertificate = true });
        using var issuing = CabSignedFixture.IssuingCaCertificate;
        nint store = MemoryStore(issuing);
        nint empty = MemoryStore();
        try
        {
            var built = GuardWithAll(path, [store], build => build.Subject == Ca ? 0x10000u : 0, out int? verdict);
            Assert.Equal(SignatureTrustAnswer.RootNotAdded, verdict);
            Assert.Contains(built, build => build.Subject == Ca && build.Flags == CabinetTrust.BagChainFlags);
            built = GuardWithAll(path, [empty], build => build.Subject == Ca ? 0x10000u : 0, out verdict);
            Assert.Null(verdict);
            Assert.DoesNotContain(built, build => build.Subject == Ca);
        }
        finally
        {
            ProbeCertCloseStore(store, 0);
            ProbeCertCloseStore(empty, 0);
        }

        static List<Build> GuardWithAll(string path, IReadOnlyList<nint> stores, Func<Build, uint> status, out int? verdict)
        {
            var built = new List<Build>();
            using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            verdict = CabinetTrust.GuardedEmbedded(path, file, CabinetTrust.CabinetSubject, Recorder(built, status), stores);
            return built;
        }
    }

    [Fact]
    public void The_signer_store_walk_goes_on_to_issuers_issuers_starts_from_signers_and_stamps_and_shares_the_cap()
    {
        // F-5 of the follow-up to the focused verification, which found R-01's walk pinned one level deep: a missing root
        // two levels up the stores, a cross-certificate reached only from a signer's or a countersigner's certificate that
        // the bags lack, the 64-certificate cap that the stores' certificates share with the bags', and the end check of
        // the store search each change the guard's answer.
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        const string Issuing = "FileCat CAB test issuing CA (untrusted)", Upper = "FileCat CAB test upper CA (untrusted)";
        string path = Path.Combine(_folder, "walk.cab");
        using var upper = SelfSignedCa(Upper);
        using var issuingByUpper = CrossCertificate(new X500DistinguishedName("CN=" + Issuing), upper);
        using var signerByUpper = CrossCertificate(CabSignedFixture.SignerCertificate.SubjectName, upper);
        using var countersignerByUpper = CrossCertificate(CabSignedFixture.CounterSignerCertificate.SubjectName, upper);
        using var issuing = CabSignedFixture.IssuingCaCertificate;

        // Two levels: the bag's certificate is issued by Issuing, which the store has only as issued by Upper.
        Write(path, new Variant { IssuedCertificate = true });
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, Verdict(path, [issuingByUpper, upper], build => build.Subject == Upper ? 0x10000u : 0));
        Assert.Null(Verdict(path, [issuingByUpper, upper], _ => 0));

        // From the signer's certificate, which only the store has, to a cross-certificate of its subject (the unrelated
        // certificate keeps the bag from being empty, which Windows answers as no signature).
        Write(path, new Variant { SignerCertificate = false, UnrelatedCertificate = true });
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, Verdict(path, [CabSignedFixture.SignerCertificate, signerByUpper],
            build => build.Subject == TestSigner && build.Flags == CabinetTrust.BagChainFlags ? 0x10000u : 0));

        // From the countersigner's certificate, which only the store has, the same way.
        Write(path, new Variant { Stamps = Stamps.ValidCountersignature, Flaw = StampFlaw.WithoutCertificate });
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, Verdict(path, [CabSignedFixture.CounterSignerCertificate, countersignerByUpper],
            build => build.Subject == TestCounterSigner && build.Flags == CabinetTrust.BagChainFlags ? 0x10000u : 0));

        // The cap: the bag at 64 certificates, and one more from the store makes the chains unknown.
        Write(path, new Variant { IssuedCertificate = true, ExtraCertificates = CabinetTrust.MaxBagCertificates - 2 });
        Assert.Null(Verdict(path, [], _ => 0));
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, Verdict(path, [issuing], _ => 0));

        // The store search ends only with its end codes.
        Write(path, new Variant { IssuedCertificate = true });
        CabinetTrust.InjectedFailure = check => check == "store" ? unchecked((int)0x80070057) : null;
        try { Assert.Equal(unchecked((int)0x80070057), Assert.Throws<Win32Exception>(() => Verdict(path, [issuing], _ => 0)).NativeErrorCode); }
        finally { CabinetTrust.InjectedFailure = null; }

        static int? Verdict(string path, X509Certificate2[] certificates, Func<Build, uint> status)
        {
            nint store = MemoryStore(certificates);
            try
            {
                using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                return CabinetTrust.GuardedEmbedded(path, file, CabinetTrust.CabinetSubject, Recorder([], status), [store]);
            }
            finally { ProbeCertCloseStore(store, 0); }
        }

        static X509Certificate2 SelfSignedCa(string name)
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
        }

        static X509Certificate2 CrossCertificate(X500DistinguishedName subject, X509Certificate2 issuer)
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            using var issued = request.Create(issuer, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddYears(4),
                [5, 6, 7, (byte)subject.Name.Length]);
            return X509CertificateLoader.LoadCertificate(issued.RawData);
        }
    }

    [Fact]
    public void A_signature_carrying_more_certificates_than_the_guard_chains_declines()
    {
        // V2-08 of the guard verification record: every certificate of a bag is chained, one build each with its
        // lower-quality contexts, so a bag of thousands would turn the check into a time-out. Beyond
        // CabinetTrust.MaxBagCertificates the guard declines without building more, also where no root is missing.
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        string path = Path.Combine(_folder, "large-bag.cab");
        Write(path, new Variant { ExtraCertificates = CabinetTrust.MaxBagCertificates - 1 });
        var all = GuardAll(path, _ => 0, out int? verdict);
        Assert.Null(verdict);
        Assert.Equal(CabinetTrust.MaxBagCertificates, all.Count(chain => chain.Flags == CabinetTrust.BagChainFlags));
        Write(path, new Variant { ExtraCertificates = CabinetTrust.MaxBagCertificates });
        all = GuardAll(path, _ => 0, out verdict);
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, verdict);
        Assert.Equal(CabinetTrust.MaxBagCertificates, all.Count(chain => chain.Flags == CabinetTrust.BagChainFlags));
    }

    [Fact]
    public void A_time_stamp_chain_that_fails_before_a_later_signer_s_failing_chain_gives_the_time_stamp_s_answer()
    {
        // V2-11 of the guard verification record: with the time-stamped signer first (the second SignerInfo padded to sort
        // after it), the guard chains the first signer, its time stamp, then the second signer. Trust sandbox run 12 found
        // Windows answering TRUST_E_TIME_STAMP where the time stamp's and the second signer's chains both needed a missing
        // root (stages s01, s04, s05, s10, s13): the first failure in that order.
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        string path = Path.Combine(_folder, "stamped-first.cab");
        Write(path, new Variant { SecondSigner = true, Stamps = Stamps.ValidCountersignature, SecondSignerFiller = 8000 });
        var built = Guard(path, _ => 0, out int? verdict);
        Assert.Null(verdict);
        Assert.Equal([TestSigner, TestSigner, TestCounterSigner, TestCounterSigner, TestSecondSigner], built.Select(chain => chain.Subject));
        Guard(path, build => build.Subject == TestCounterSigner ? 0x20u : 0, out verdict);
        Assert.Equal(unchecked((int)0x80096005), verdict);
        Guard(path, build => build.Subject == TestSecondSigner ? 0x20u : 0, out verdict);
        Assert.Equal(unchecked((int)0x800B0109), verdict);
        Guard(path, build => build.Subject is TestCounterSigner or TestSecondSigner ? 0x20u : 0, out verdict);
        Assert.Equal(unchecked((int)0x80096005), verdict);
    }

    [Fact]
    public void Two_time_stamps_of_a_kind_are_both_chained_and_the_second_decides_nothing_known()
    {
        // Guard review G-03: Windows was not seen to look at a signer's second countersignature or token. Its chains are
        // built at its own time; a verdict on them alone makes the guard decline, a verdict on the first decides.
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        string path = Path.Combine(_folder, "two-stamps.cab");
        Write(path, new Variant { Stamps = Stamps.ValidCountersignature, SecondCountersignature = true });
        var built = Guard(path, _ => 0, out int? verdict);
        Assert.Null(verdict);
        Assert.Equal([TestSigner, TestSigner, TestCounterSigner, TestCounterSigner, TestSecondCounterSigner, TestSecondCounterSigner],
            built.Select(chain => chain.Subject));
        Guard(path, build => build.Subject == TestSecondCounterSigner ? 0x20u : 0, out verdict);
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, verdict);
        Guard(path, build => build.Subject == TestCounterSigner ? 0x20u : 0, out verdict);
        Assert.Equal(unchecked((int)0x80096005), verdict);

        // Two tokens in the token attribute: Windows verifies neither and answers ERROR_INVALID_PARAMETER (0x57), so the
        // signer is chained at the current time, the tokens' signers decide nothing, and a missing root anywhere gives 0x57.
        Write(path, new Variant { Stamps = Stamps.ValidToken, SecondToken = true });
        built = Guard(path, _ => 0, out verdict);
        Assert.Null(verdict);
        Assert.Equal([(TestSigner, (DateTime?)null), (TestStamper, null), (TestStamper, null), (TestSecondStamper, null), (TestSecondStamper, null)],
            built.Select(chain => (chain.Subject, chain.Time)));
        Guard(path, build => build.Subject == TestSecondStamper ? 0x20u : 0, out verdict);
        Assert.Equal(0x57, verdict);

        // A token without a SignerInfo (G-08): it does not verify, its signer is not chained, Windows is asked.
        Write(path, new Variant { Stamps = Stamps.ValidToken, Flaw = StampFlaw.WithoutSigner });
        built = Guard(path, _ => 0, out verdict);
        Assert.Null(verdict);
        Assert.Equal([(TestSigner, (DateTime?)null)], built.Select(chain => (chain.Subject, chain.Time)));
    }

    [Fact]
    public void The_chain_walk_answers_only_what_Windows_is_known_to_answer()
    {
        // Guard review G-04: the first deciding chain that fails gives the answer when only its root bits fail it; another
        // error first, two candidate builds that differ, or a missing root only in a chain that decides nothing make the
        // answer unknown, and the guard declines. With no missing root anywhere, Windows is asked.
        Assert.Equal(unchecked((int)0x800B0109), Walk(walk => walk.Deciding(0x20, CabinetTrust.GuardVerdict)));
        Assert.Equal(unchecked((int)0x800B0111), Walk(walk => walk.Deciding(0x04000020, CabinetTrust.GuardVerdict)));
        Assert.Equal(unchecked((int)0x800B010A), Walk(walk =>
        {
            walk.Deciding(0, CabinetTrust.GuardVerdict);
            walk.Deciding(0x10000, CabinetTrust.GuardVerdict);
            walk.Deciding(0x20, CabinetTrust.GuardVerdict);
        }));
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, Walk(walk =>
        {
            walk.Deciding(0x04000000, CabinetTrust.GuardVerdict); // distrusted first: Windows' answer is not the root's
            walk.Deciding(0x20, CabinetTrust.StampVerdict);
        }));
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, Walk(walk => walk.Deciding(0x21, CabinetTrust.GuardVerdict)));
        // Another error after the first chain that fails by its root bits alone: Windows reported that one (run 8).
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, Walk(walk =>
        {
            walk.Deciding(0x20, CabinetTrust.GuardVerdict);
            walk.Deciding(0x04000000, CabinetTrust.GuardVerdict);
        }));
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, Walk(walk => walk.Deciding(0, 0x20, CabinetTrust.GuardVerdict)));
        Assert.Equal(unchecked((int)0x80096005), Walk(walk => walk.Deciding(0x20, 0x20, CabinetTrust.StampVerdict)));
        // V2-04: two candidates that differ after an answer leave it standing only where neither could change it.
        Assert.Equal(unchecked((int)0x800B0109), Walk(walk =>
        {
            walk.Deciding(0x20, CabinetTrust.GuardVerdict);
            walk.Deciding(0, 0x10000, CabinetTrust.GuardVerdict);
        }));
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, Walk(walk =>
        {
            walk.Deciding(0x20, CabinetTrust.GuardVerdict);
            walk.Deciding(0, 0x1, CabinetTrust.GuardVerdict); // CERT_TRUST_IS_NOT_TIME_VALID in one of them
        }));
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, Walk(walk =>
        {
            walk.Deciding(0x20, CabinetTrust.GuardVerdict);
            walk.Deciding(0x20, 0x04000024, CabinetTrust.GuardVerdict);
        }));
        // V2-07, as trust sandbox run 11's stage s20 showed Windows' answers: a distrusted first signer's chain (0x04000024)
        // gives TRUST_E_EXPLICIT_DISTRUST, also with a later signer's root missing; distrust after a signer whose root is
        // missing (Windows: CERT_E_REVOKED) or after a signer that passes, or in a time stamp's chain, is not known.
        Assert.Equal(unchecked((int)0x800B0111), Walk(walk => walk.Deciding(0x04000024, CabinetTrust.GuardVerdict)));
        Assert.Equal(unchecked((int)0x800B0111), Walk(walk =>
        {
            walk.Deciding(0x04000024, 0x04000024, CabinetTrust.GuardVerdict);
            walk.Deciding(0x20, CabinetTrust.StampVerdict);
        }));
        Assert.Equal(unchecked((int)0x800B0111), Walk(walk =>
        {
            walk.Deciding(0x04000024, CabinetTrust.GuardVerdict);
            walk.Deciding(0x20, CabinetTrust.GuardVerdict);
        }));
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, Walk(walk =>
        {
            walk.Deciding(0x20, CabinetTrust.GuardVerdict);
            walk.Deciding(0x04000024, 0x04000024, CabinetTrust.GuardVerdict);
        }));
        // R-05 of the focused verification: a decline where every chain that needs a root is distrusted says so
        // (DistrustedNotChecked); one with any other chain that needs a root, or another chain the engine built that does,
        // says that Windows might add a root (RootNotAdded).
        Assert.Equal(SignatureTrustAnswer.DistrustedNotChecked, Walk(walk =>
        {
            walk.Deciding(0, CabinetTrust.GuardVerdict);
            walk.Deciding(0x04000024, CabinetTrust.GuardVerdict);
        }));
        Assert.Equal(SignatureTrustAnswer.DistrustedNotChecked, Walk(walk => walk.Deciding(0x04000024, CabinetTrust.StampVerdict)));
        Assert.Equal(SignatureTrustAnswer.DistrustedNotChecked, Walk(walk => walk.Deciding(0x04000025, CabinetTrust.GuardVerdict)));
        Assert.Equal(SignatureTrustAnswer.DistrustedNotChecked, Walk(walk =>
        {
            walk.Nested();
            walk.Undeciding(0x04000024);
        }));
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, Walk(walk =>
        {
            walk.Nested();
            walk.Undeciding(0x04000024);
            walk.Undeciding(0x20);
        }));
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, Walk(walk =>
        {
            walk.Nested();
            walk.Undeciding(0x04000024 | CabinetTrust.OtherChainNeedsRoot);
        }));
        // V2-11, as trust sandbox run 12 showed it with the time-stamped signer first: the first signer's time stamp that
        // fails by its root bits gives TRUST_E_TIME_STAMP also where a later signer's chain fails too.
        Assert.Equal(unchecked((int)0x80096005), Walk(walk =>
        {
            walk.Deciding(0, 0, CabinetTrust.GuardVerdict);
            walk.Deciding(0x20, 0x20, CabinetTrust.StampVerdict);
            walk.Deciding(0x20, CabinetTrust.GuardVerdict);
        }));
        Assert.Equal(unchecked((int)0x80096005), Walk(walk =>
        {
            walk.Deciding(0, 0, CabinetTrust.GuardVerdict);
            walk.Deciding(0x20, 0x20, CabinetTrust.StampVerdict);
            walk.Deciding(0, 0x20, CabinetTrust.GuardVerdict);
        }));
        Assert.Equal(unchecked((int)0x80096005), Walk(walk =>
        {
            walk.Deciding(0, 0, CabinetTrust.GuardVerdict);
            walk.Deciding(0x20, 0x20, CabinetTrust.StampVerdict);
            walk.Deciding(0, CabinetTrust.GuardVerdict);
        }));
        Assert.Equal(unchecked((int)0x800B0109), Walk(walk =>
        {
            walk.Deciding(0x20, 0x20, CabinetTrust.GuardVerdict);
            walk.Deciding(0x20, 0x20, CabinetTrust.StampVerdict);
        }));
        Assert.Equal(unchecked((int)0x80096005), Walk(walk =>
        {
            walk.Deciding(0, 0, CabinetTrust.GuardVerdict);
            walk.Deciding(0x20, 0x20, CabinetTrust.StampVerdict); // a token's signer at the current time, without a usage
            walk.Deciding(0x20, 0x20, CabinetTrust.StampVerdict); // and for time stamping at the token's time
            walk.Deciding(0, CabinetTrust.GuardVerdict);
            walk.Deciding(0x20, CabinetTrust.StampVerdict); // a later signer's time stamp
        }));
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, Walk(walk => walk.Undeciding(0x10000)));
        Assert.Null(Walk(walk =>
        {
            walk.Deciding(0x04000000, CabinetTrust.GuardVerdict);
            walk.Undeciding(0x1);
        }));
        // Another chain the engine built needs a root (the program experiment of question 2): Windows is not asked, and the
        // selected chain's own code stays the offline answer.
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, Walk(walk => walk.Deciding(CabinetTrust.OtherChainNeedsRoot, CabinetTrust.GuardVerdict)));
        Assert.Equal(unchecked((int)0x800B0109), Walk(walk => walk.Deciding(0x20 | CabinetTrust.OtherChainNeedsRoot, CabinetTrust.GuardVerdict)));
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, Walk(walk => walk.Undeciding(CabinetTrust.OtherChainNeedsRoot)));
        Assert.Equal(unchecked((int)0x80096005), Walk(walk =>
            walk.Deciding(0x20 | CabinetTrust.OtherChainNeedsRoot, 0x20, CabinetTrust.StampVerdict)));

        // An error Windows finds before the chains comes first.
        var before = new CabinetTrust.ChainWalk();
        before.Deciding(0x20, CabinetTrust.GuardVerdict);
        Assert.Equal(unchecked((int)0x80096010), before.Result(() => unchecked((int)0x80096010)));

        static int? Walk(Action<CabinetTrust.ChainWalk> steps)
        {
            var walk = new CabinetTrust.ChainWalk();
            steps(walk);
            return walk.Result(() => null);
        }
    }

    [Fact]
    public void A_signer_certificate_in_a_signer_store_is_found_after_the_message_s_and_chained_with_that_store()
    {
        // Guard review G-07: the lookup of a signer's certificate in the signer stores (VN-1), through the seam that takes
        // the stores: an in-memory store with the signer's certificate stands for the user's.
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        string path = Path.Combine(_folder, "in-store.cab");
        Write(path, new Variant { SignerCertificate = false, UnrelatedCertificate = true });
        nint store = MemoryStore(CabSignedFixture.SignerCertificate);
        try
        {
            var built = new List<Build>();
            using (var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.Equal(unchecked((int)0x800B0109), CabinetTrust.GuardedEmbedded(path, file, CabinetTrust.CabinetSubject,
                    Recorder(built, _ => 0x20), [store]));
                Assert.Equal([TestSigner], built.Where(chain => chain.Flags != CabinetTrust.BagChainFlags).Select(chain => chain.Subject));
                Assert.Contains(TestSigner, built[0].Store);
                // Without the store, the certificate is nowhere: no chain, Windows is asked.
                Assert.Null(CabinetTrust.GuardedEmbedded(path, file, CabinetTrust.CabinetSubject, NoChain, []));
            }
        }
        finally { ProbeCertCloseStore(store, 0); }
    }

    [Fact]
    public void A_lookup_that_misses_the_message_puts_the_signer_stores_into_every_chain_of_the_message()
    {
        // Trust sandbox run 4: Windows looks up every signer and countersigner before it builds a chain, and the first
        // lookup that misses the message adds the signer stores to the additional store of all its chains, also of a
        // signer found in the message. An in-memory store stands for the user's signer stores.
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        string path = Path.Combine(_folder, "stores.cab");
        nint store = MemoryStore(CabSignedFixture.SecondSignerCertificate, CabSignedFixture.CounterSignerCertificate);
        try
        {
            // A second signer missing from the message: the first signer's chain sees the store too.
            Write(path, new Variant { SecondSigner = true, SecondCertificate = false });
            var built = GuardWith(path, [store], _ => 0, out int? verdict);
            Assert.Null(verdict);
            Assert.Equal([TestSecondSigner, TestSigner], built.Select(chain => chain.Subject).Order());
            Assert.All(built, chain => Assert.Equal([TestCounterSigner, TestSecondSigner, TestSigner], chain.Store.Order()));

            // A countersigner missing from the message: the signer's and the countersigner's chains see the store.
            Write(path, new Variant { Stamps = Stamps.ValidCountersignature, Flaw = StampFlaw.WithoutCertificate });
            built = GuardWith(path, [store], _ => 0, out verdict);
            Assert.Null(verdict);
            Assert.Equal([TestSigner, TestSigner, TestCounterSigner, TestCounterSigner], built.Select(chain => chain.Subject));
            Assert.All(built, chain => Assert.Contains(TestSecondSigner, chain.Store));
            Assert.NotNull(built[0].Time); // the countersignature verified with the store's certificate

            // No lookup misses: the store is in no chain.
            Write(path, new Variant { SecondSigner = true });
            built = GuardWith(path, [store], _ => 0, out verdict);
            Assert.Null(verdict);
            Assert.All(built, chain => Assert.Equal([TestSecondSigner, TestSigner], chain.Store.Order()));
        }
        finally { ProbeCertCloseStore(store, 0); }
    }

    [Fact]
    public void A_verified_token_s_certificates_are_in_every_chain_of_the_message()
    {
        // Windows keeps a token's certificates among the stores of the message's chains once it verified the token: the
        // other signer's chain sees them too. (The stamped signer is encoded second, and Windows 26100 checks a token
        // against the first SignerInfo's signature: this token is over that one. Against its own SignerInfo's signature
        // it fails, so another build may build other chains: the guard declines, V2-12 of the guard verification record.)
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        string path = Path.Combine(_folder, "token-stores.cab");
        Write(path, new Variant { SecondSigner = true, Stamps = Stamps.ValidToken, TokenOverSecondSignature = true });
        var built = Guard(path, _ => 0, out int? verdict);
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, verdict);
        Assert.Contains(TestStamper, Assert.Single(built, chain => chain.Subject == TestSecondSigner).Store);
        Assert.All(built.Where(chain => chain.Subject == TestSigner), chain => Assert.Contains(TestStamper, chain.Store));
        Assert.All(built.Where(chain => chain.Subject == TestSigner), chain => Assert.NotNull(chain.Time));
    }

    [Fact]
    public void A_token_on_a_later_SignerInfo_whose_check_depends_on_the_signature_taken_declines()
    {
        // Q-6 host parity: Windows (build 26100) answered NTE_BAD_HASH for a token on the SignerInfo encoded second whose
        // imprint is over that SignerInfo's own signature: it checks every token against the first SignerInfo's signature,
        // and the guard builds the chains of that check (the signer at the current time). Another build may check a token
        // against its own SignerInfo's signature (V2-12 of the guard verification record), so where the two checks come out
        // otherwise the chains Windows builds are not known and the guard declines, also where no root is missing.
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        string path = Path.Combine(_folder, "token-first.cab");
        Write(path, new Variant { SecondSigner = true, Stamps = Stamps.ValidToken });
        var built = Guard(path, _ => 0x20, out int? verdict);
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, verdict);
        Assert.All(built.Where(chain => chain.Subject == TestSigner), chain => Assert.Null(chain.Time));
        Guard(path, _ => 0, out verdict);
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, verdict);
        Write(path, new Variant { SecondSigner = true, Stamps = Stamps.ValidToken, TokenOverSecondSignature = true });
        Guard(path, _ => 0x20, out verdict);
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, verdict);

        // A token on the first SignerInfo, or two SignerInfos whose token checks agree, leave no doubt.
        Write(path, new Variant { Stamps = Stamps.ValidToken });
        Guard(path, build => build.Subject == TestStamper ? 0x20u : 0, out verdict);
        Assert.Equal(unchecked((int)0x80096005), verdict);
        Write(path, new Variant { SecondSigner = true, Stamps = Stamps.ValidToken, SecondSignerFiller = 8000 });
        Guard(path, build => build.Subject == TestSecondSigner ? 0x20u : 0, out verdict);
        Assert.Equal(unchecked((int)0x800B0109), verdict);
    }

    [Fact]
    public void A_token_signer_s_first_chain_is_built_with_the_stores_Windows_may_have_had_when_it_verified_the_token()
    {
        // The token signer's chain without a usage, which Windows builds while it verifies the token, listed the message's
        // and the token's certificates (Q-6). When a lookup had missed the message before, it may also hold the signer
        // stores: both candidates are built, and a verdict on one of them only makes the guard decline.
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        string path = Path.Combine(_folder, "token-then.cab");
        Write(path, new Variant { SignerCertificate = false, UnrelatedCertificate = true, Stamps = Stamps.ValidToken });
        nint store = MemoryStore(CabSignedFixture.SignerCertificate);
        try
        {
            var built = GuardWith(path, [store], _ => 0, out int? verdict);
            Assert.Null(verdict);
            var plain = built.Where(chain => chain.Subject == TestStamper && chain.Usage == "").ToList();
            Assert.Equal(2, plain.Count);
            Assert.Equal([TestStamper, TestUnrelated], plain[0].Store.Order());
            Assert.Equal([TestSigner, TestStamper, TestUnrelated], plain[1].Store.Order());
            GuardWith(path, [store], build => build.Subject == TestStamper && build.Usage == "" && build.Store.Length == 3 ? 0x20u : 0,
                out verdict);
            Assert.Equal(SignatureTrustAnswer.RootNotAdded, verdict);
            GuardWith(path, [store], build => build.Subject == TestStamper && build.Usage == "" ? 0x20u : 0, out verdict);
            Assert.Equal(unchecked((int)0x80096005), verdict);
        }
        finally { ProbeCertCloseStore(store, 0); }
    }

    [Fact]
    public void A_token_s_signer_is_looked_up_in_the_token_and_the_message_only()
    {
        // Q-6 and trust sandbox run 10: Windows answered CRYPT_E_NOT_FOUND for a token whose signer only a signer store held
        // (Root, CA or the user's My), also after a signer's lookup had missed the message. The guard does the same: the
        // token does not verify, its error comes before the chains, and with no root missing Windows is asked.
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        string path = Path.Combine(_folder, "token-signer.cab");
        Write(path, new Variant
            { SignerCertificate = false, UnrelatedCertificate = true, Stamps = Stamps.ValidToken, Flaw = StampFlaw.WithoutCertificate });
        nint both = MemoryStore(CabSignedFixture.SignerCertificate, CabSignedFixture.StamperCertificate);
        nint signer = MemoryStore(CabSignedFixture.SignerCertificate);
        try
        {
            GuardWith(path, [both], _ => 0, out int? verdict);
            Assert.Null(verdict);
            GuardWith(path, [both], build => build.Subject == TestSigner ? 0x20u : 0, out verdict);
            Assert.Equal(unchecked((int)0x80092004), verdict);
            GuardWith(path, [signer], _ => 0, out verdict);
            Assert.Null(verdict);
            Write(path, new Variant { Stamps = Stamps.ValidToken, Flaw = StampFlaw.WithoutCertificate });
            GuardWith(path, [both], _ => 0, out verdict);
            Assert.Null(verdict);
        }
        finally
        {
            ProbeCertCloseStore(both, 0);
            ProbeCertCloseStore(signer, 0);
        }
    }

    [Fact]
    public void A_nested_signature_is_chained_when_the_primary_one_may_fail_and_a_root_it_needs_makes_the_guard_decline()
    {
        // Trust sandbox run 5: Windows chains a nested signature's signer when the primary signature fails (an untrusted
        // root, a bad digest) and not when it passes; host parity: its answer then depends on the nested signature.
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        string path = Path.Combine(_folder, "nested.cab");
        Write(path, new Variant { Nested = new Variant { SignerIsSecond = true } });

        // The primary signature passes: the nested one is not walked.
        var built = Guard(path, build => build.Subject == TestSecondSigner ? 0x20u : 0, out int? verdict);
        Assert.Null(verdict);
        Assert.Equal([TestSigner], built.Select(chain => chain.Subject));

        // The primary signer's chain has an error that needs no root (not time valid): the nested signer is chained,
        // with the primary message's certificates and its own, and a root it needs makes the guard decline.
        built = Guard(path, build => build.Subject == TestSecondSigner ? 0x20u : 0x1u, out verdict);
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, verdict);
        var nested = Assert.Single(built, chain => chain.Subject == TestSecondSigner);
        Assert.Equal([TestSecondSigner, TestSigner], nested.Store.Order());
        Guard(path, build => build.Subject == TestSecondSigner ? 0u : 0x1u, out verdict);
        Assert.Null(verdict);

        // A primary signature that does not verify: the nested signature is walked with every chain fine, Windows is
        // asked; with its root missing, the guard declines instead of answering TRUST_E_NOSIGNATURE.
        Write(path, new Variant { BadSignature = true, Nested = new Variant { SignerIsSecond = true } });
        built = Guard(path, _ => 0, out verdict);
        Assert.Null(verdict);
        Assert.Equal([TestSecondSigner, TestSigner], built.Select(chain => chain.Subject).Order());
        Guard(path, build => build.Subject == TestSecondSigner ? 0x20u : 0, out verdict);
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, verdict);
    }

    [Fact]
    public void Nested_signatures_beyond_the_most_the_guard_walks_leave_Windows_unasked()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        string path = Path.Combine(_folder, "deep.cab");
        foreach (int depth in new[] { CabinetTrust.MaxNested, CabinetTrust.MaxNested + 1 })
        {
            var variant = new Variant();
            for (int level = 0; level < depth; level++) variant = new Variant { Nested = variant };
            Write(path, variant);
            var built = Guard(path, build => build.Store.Length == 1 ? 0x1u : 0, out int? verdict);
            Assert.Equal(depth > CabinetTrust.MaxNested ? SignatureTrustAnswer.RootNotAdded : null, verdict);
            Assert.True(built.Count > depth / 2);
        }
    }

    [Fact]
    public void Signed_content_that_is_no_indirect_data_has_no_signature_for_Windows()
    {
        // Q-6 host parity: Windows answers TRUST_E_NOSIGNATURE, not TRUST_E_BAD_DIGEST, for signed content that does not
        // decode as Authenticode's indirect data.
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        string path = Path.Combine(_folder, "content.cab");
        Write(path, new Variant { UndecodableContent = true });
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.Equal(unchecked((int)0x800B0100),
            CabinetTrust.GuardedEmbedded(path, file, CabinetTrust.CabinetSubject, CabinetTrust.NativeChainCall));
    }

    [Fact]
    public void A_countersignature_without_a_signing_time_is_chained_for_code_signing_and_decides_nothing()
    {
        // Q-6: Windows takes a countersignature without a signing time for no time stamp: it chains its signer for code
        // signing and accepts the file whatever that chain's status. When that chain alone needs a root that is not
        // installed, asking Windows might add the root, and its answer is no offline one: the helper declines.
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        string path = Path.Combine(_folder, "untimed.cab");
        Write(path, new Variant { Stamps = Stamps.ValidCountersignature, Flaw = StampFlaw.WithoutTime });
        var built = Guard(path, _ => 0, out int? verdict);
        Assert.Null(verdict);
        Assert.Equal([(TestSigner, CabinetTrust.CodeSigning, (DateTime?)null), (TestCounterSigner, CabinetTrust.CodeSigning, null)],
            built.Select(chain => (chain.Subject, chain.Usage, chain.Time)));
        Guard(path, build => build.Subject == TestCounterSigner ? 0x20u : 0, out verdict);
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, verdict);
        using (var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Equal(SignatureTrustAnswer.RootNotAdded, CabinetTrust.GuardedEmbedded(path, file, CabinetTrust.CabinetSubject,
                Recorder([], build => build.Subject == TestCounterSigner ? 0x20u : 0)));

        // A chain that decides comes first: the signer's.
        Guard(path, _ => 0x20u, out verdict);
        Assert.Equal(unchecked((int)0x800B0109), verdict);

        // An error Windows finds before the chains stays its answer: a changed payload.
        byte[] changed = File.ReadAllBytes(path);
        changed[changed.AsSpan().IndexOf(new byte[] { 1, 2, 3 })] ^= 1;
        File.WriteAllBytes(path, changed);
        using (var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Equal(unchecked((int)0x80096010), CabinetTrust.GuardedEmbedded(path, file, CabinetTrust.CabinetSubject,
                Recorder([], build => build.Subject == TestCounterSigner ? 0x20u : 0)));
    }

    [Fact]
    public void A_signer_s_time_stamp_is_its_first_countersignature_or_else_its_first_token()
    {
        // Q-6: with a countersignature, a token is not looked at, also when it comes first in the encoded order.
        const string counter = "1.2.840.113549.1.9.6", token = "1.3.6.1.4.1.311.3.3.1", other = "2.999.1";
        Assert.Equal((counter, (byte)2), First(CabinetTrust.Stamp([(token, [1]), (counter, [2]), (counter, [3])])));
        Assert.Equal((token, (byte)1), First(CabinetTrust.Stamp([(other, [9]), (token, [1]), (token, [2])])));
        Assert.Null(CabinetTrust.Stamp([(other, [9])]));
        Assert.Null(CabinetTrust.Stamp([]));

        static (string, byte) First((string Oid, byte[] Value)? stamp) => (stamp!.Value.Oid, stamp.Value.Value[0]);
    }

    [Fact]
    public void The_guard_s_chain_build_requests_the_usage_it_is_given()
    {
        // CABS V-04: the usage reaches CERT_CHAIN_PARA. A certificate whose only enhanced key usage is server
        // authentication is not valid for code signing or time stamping (CERT_TRUST_IS_NOT_VALID_FOR_USAGE), is valid for
        // server authentication, and a build without a requested usage asks for none; its root, itself, is not installed.
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=FileCat guard usage test (untrusted)", key, HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        uint Status(string usage) => CabinetTrust.NativeChainCall(certificate.Handle, 0, CabinetTrust.GuardChainFlags, usage, null);
        Assert.Equal(0x10u, Status(CabinetTrust.CodeSigning) & 0x10);
        Assert.Equal(0x10u, Status(CabinetTrust.TimeStamping) & 0x10);
        Assert.Equal(0u, Status("1.3.6.1.5.5.7.3.1") & 0x10);
        Assert.Equal(0u, Status("") & 0x10);
        Assert.Equal(0x20u, Status("") & 0x20);
    }

    [Fact]
    public void Every_certificate_of_the_bags_is_chained_and_one_that_needs_a_root_keeps_Windows_unasked()
    {
        // The guard review's question 2: in the trust sandbox's program experiment Windows added a root that a token's
        // certificate led to, with the selected chain trusted. The guard chains every certificate of the message's bag and
        // of its tokens' bags without a usage, deciding nothing; one that needs a root not installed keeps Windows unasked.
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        string path = Path.Combine(_folder, "bags.cab");
        Write(path, new Variant { Stamps = Stamps.ValidToken, UnrelatedCertificate = true });
        var built = GuardAll(path, _ => 0, out int? verdict);
        Assert.Null(verdict);
        var bags = built.Where(chain => chain.Flags == CabinetTrust.BagChainFlags).ToList();
        Assert.Equal([TestSigner, TestStamper, TestUnrelated], bags.Select(chain => chain.Subject).Order());
        Assert.All(bags, chain => Assert.Equal(("", (DateTime?)null), (chain.Usage, chain.Time)));
        Assert.Equal(0x105u, CabinetTrust.BagChainFlags); // the guard's flags and CERT_CHAIN_CACHE_END_CERT
        // Only a bag's certificate needs a root (the unrelated one): the guard declines, as for any chain that decides
        // nothing.
        GuardAll(path, build => build.Subject == TestUnrelated ? 0x20u : 0, out verdict);
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, verdict);
        // The token's certificate in its own bag too: a partial chain there is no less a missing root.
        GuardAll(path, build => build.Subject == TestStamper && build.Flags == CabinetTrust.BagChainFlags ? 0x10000u : 0, out verdict);
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, verdict);
    }

    [Fact]
    public void The_guard_s_chain_build_marks_a_status_whose_other_chains_need_a_root()
    {
        // The guard review's question 2: the trust sandbox's program experiment saw Windows add the root of a path it did
        // not select. An intermediate issued twice, by two test roots, gives the engine two chains for a leaf: the native
        // call reports the other one's missing root with OtherChainNeedsRoot; with one issuer only, there is no other chain.
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        var now = DateTimeOffset.UtcNow;
        using var rootA = SelfSignedCa("CN=FileCat guard other-path root A (untrusted)");
        using var rootB = SelfSignedCa("CN=FileCat guard other-path root B (untrusted)");
        using var caKey = RSA.Create(2048);
        var caRequest = new CertificateRequest("CN=FileCat guard other-path CA (untrusted)", caKey, HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        caRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(caRequest.PublicKey, false));
        using var caFromA = caRequest.Create(rootA, now.AddDays(-1), now.AddDays(1), [1]);
        using var caFromB = caRequest.Create(rootB, now.AddDays(-1), now.AddDays(1), [2]);
        using var ca = caFromA.CopyWithPrivateKey(caKey);
        using var leafKey = RSA.Create(2048);
        var leafRequest = new CertificateRequest("CN=FileCat guard other-path leaf (untrusted)", leafKey, HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        using var leaf = leafRequest.Create(ca, now.AddDays(-1), now.AddDays(1), [3]);
        nint both = MemoryStore(caFromA, caFromB, rootA, rootB);
        nint one = MemoryStore(caFromA, rootA);
        try
        {
            uint status = CabinetTrust.NativeChainCall(leaf.Handle, both, CabinetTrust.GuardChainFlags, "", null);
            Assert.Equal(CabinetTrust.OtherChainNeedsRoot, status & CabinetTrust.OtherChainNeedsRoot);
            Assert.Equal(0x20u, status & 0x20);
            status = CabinetTrust.NativeChainCall(leaf.Handle, one, CabinetTrust.GuardChainFlags, "", null);
            Assert.Equal(0u, status & CabinetTrust.OtherChainNeedsRoot);
            Assert.Equal(0x20u, status & 0x20);
        }
        finally
        {
            ProbeCertCloseStore(both, 0);
            ProbeCertCloseStore(one, 0);
        }

        static X509Certificate2 SelfSignedCa(string subject)
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
            return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(2));
        }
    }

    [Fact]
    public void The_guard_s_chain_build_checks_validity_at_the_time_it_is_given()
    {
        // Guard review G-01: the time reaches CertGetCertificateChain. A certificate that expired a year ago is not time
        // valid now (CERT_TRUST_IS_NOT_TIME_VALID) and is valid two years ago.
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=FileCat guard time test (untrusted)", key, HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        var now = DateTimeOffset.UtcNow;
        using var certificate = request.CreateSelfSigned(now.AddYears(-3), now.AddYears(-1));
        uint Status(DateTime? time) => CabinetTrust.NativeChainCall(certificate.Handle, 0, CabinetTrust.GuardChainFlags, "", time);
        Assert.Equal(0x1u, Status(null) & 0x1);
        Assert.Equal(0u, Status(now.AddYears(-2).UtcDateTime) & 0x1);
        Assert.Equal(0x20u, Status(now.AddYears(-2).UtcDateTime) & 0x20);
    }

    [Fact]
    public void The_root_guard_reads_the_signer_of_a_Windows_catalog()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        string catalogs = Path.Combine(Environment.SystemDirectory, "CatRoot", "{F750E6C3-38EE-11D1-85E5-00C04FC295EE}");
        string catalog = Directory.EnumerateFiles(catalogs, "*.cat").First();
        var built = Guard(catalog, _ => 0, out int? verdict);
        Assert.Null(verdict);
        Assert.NotEmpty(built);
        // Root auto update off in every build; a time-stamped catalog signer is also built with CERT_CHAIN_TIMESTAMP_TIME.
        Assert.All(built, chain => Assert.Contains(chain.Flags, new[] { 0x104u, 0x304u }));
    }

    [Fact]
    public void A_test_signature_s_root_is_not_installed_and_its_digest_is_checked_without_asking_Windows()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        byte[] signed = new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored([1, 2, 3]))
            .AddFile("signed.txt", 0, 0, 3).Sign(CabSignedFixture.Build).Build();
        string path = Path.Combine(_folder, "guarded.cab");

        // The test signer's own certificate is a root this computer does not have: CERT_E_UNTRUSTEDROOT, Windows unasked.
        File.WriteAllBytes(path, signed);
        Assert.Equal(unchecked((int)0x800B0109), Guarded(path));

        // A changed payload and a wrong link hash are a bad digest, which Windows reports before any chain error.
        int dataAt = signed.AsSpan().IndexOf(new byte[] { 1, 2, 3 });
        signed[dataAt] ^= 1;
        File.WriteAllBytes(path, signed);
        Assert.Equal(unchecked((int)0x80096010), Guarded(path));
        File.WriteAllBytes(path, new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored([1, 2, 3]))
            .AddFile("signed.txt", 0, 0, 3).Sign(CabSignedFixture.BuildWithWrongLinkHash).Build());
        Assert.Equal(unchecked((int)0x80096010), Guarded(path));

        // An unsigned cabinet has no message: the guard leaves it to Windows, which reports the missing signature.
        Assert.Null(Guarded(Cabinet()));

        static int? Guarded(string path)
        {
            using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return CabinetTrust.GuardedEmbedded(path, file, CabinetTrust.CabinetSubject, CabinetTrust.NativeChainCall);
        }
    }

    [Fact]
    public void A_signer_without_a_certificate_anywhere_is_not_chained_and_Windows_is_asked()
    {
        // A message without any SignerInfo, or whose signers' certificates are in neither the message nor the user's
        // signer stores, gives Windows nothing to chain: the guard builds no chain and lets Windows answer (it reports
        // TRUST_E_NOSIGNATURE, or TRUST_E_NO_SIGNER_CERT when the message carries some other certificate).
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        string path = Path.Combine(_folder, "signers.cab");
        File.WriteAllBytes(path, new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored([1, 2, 3]))
            .AddFile("signed.txt", 0, 0, 3).Sign(CabSignedFixture.BuildWithoutSigner).Build());
        Assert.Null(CabinetTrust.RootGuard(path, NoChain));
        // (A certificate of the bag is chained as the bags' are, NoChain lets those through.)
        foreach (var variant in new[]
                 {
                     new Variant { SignerCertificate = false },
                     new Variant { SignerCertificate = false, UnrelatedCertificate = true },
                     new Variant { SignerCertificate = false, SecondSigner = true, SecondCertificate = false },
                 })
        {
            Write(path, variant);
            Assert.Null(CabinetTrust.RootGuard(path, NoChain));
            using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Assert.Null(CabinetTrust.GuardedEmbedded(path, file, CabinetTrust.CabinetSubject, NoChain));
        }

        // With a chain that needs a root not installed, the guard answers for Windows: a first signer without its
        // certificate comes after the second signer's chain was guarded, as TRUST_E_NO_SIGNER_CERT.
        Write(path, new Variant { SignerCertificate = false, SecondSigner = true });
        var built = Guard(path, _ => 0x20, out int? verdict);
        Assert.Equal([TestSecondSigner], built.Select(chain => chain.Subject));
        Assert.Equal(unchecked((int)0x80096002), verdict);
    }

    [Fact]
    public void Only_a_format_refusal_of_the_signed_message_lets_Windows_be_asked()
    {
        // A file whose signed message cannot be decoded gives Windows nothing to chain: its own call reports it. Any other
        // failure to open the message ends the check unfinished instead of asking Windows without the guard (CABS V-02:
        // a list of codes, not a facility).
        foreach (uint error in new[] { 0x80092009u /* CRYPT_E_NO_MATCH */, 0x800B0100u /* TRUST_E_NOSIGNATURE */,
                     0x800B0003u /* TRUST_E_SUBJECT_FORM_UNKNOWN */, 0x8009200Du /* CRYPT_E_BAD_MSG */,
                     0x80091004u /* CRYPT_E_INVALID_MSG_TYPE */, 0x80092002u /* CRYPT_E_BAD_ENCODE */,
                     0x8009310Bu /* CRYPT_E_ASN1_BADTAG */, 0x80093102u /* CRYPT_E_ASN1_EOD */ })
            Assert.True(CabinetTrust.IsFormatRefusal(unchecked((int)error)), error.ToString("X8"));
        foreach (uint error in new[] { 0x80092003u /* CRYPT_E_FILE_ERROR */, 0x80093106u /* CRYPT_E_ASN1_MEMORY */,
                     0x80093101u /* CRYPT_E_ASN1_INTERNAL */, 0x80093109u /* CRYPT_E_ASN1_BADARGS */,
                     0x80093100u /* CRYPT_E_ASN1_ERROR */, 0x80091001u /* CRYPT_E_MSG_ERROR */,
                     0x80090300u /* SEC_E_INSUFFICIENT_MEMORY */, 0x80090020u /* NTE_FAIL */,
                     0x8009001Du /* NTE_PROVIDER_DLL_FAIL */, 0x80096001u /* TRUST_E_SYSTEM_ERROR */,
                     0x8009000Eu /* NTE_NO_MEMORY */, 0x8007000Eu /* E_OUTOFMEMORY */, 0x80004005u /* E_FAIL */,
                     0x80070020u /* sharing violation */, 0x80070005u /* access denied */, 0u })
            Assert.False(CabinetTrust.IsFormatRefusal(unchecked((int)error)), error.ToString("X8"));
    }

    [Fact]
    public void Only_answers_Windows_was_seen_to_give_before_the_chains_are_given()
    {
        // V2-13 of the guard verification record: a token's failure is Windows' answer only where Windows was seen to
        // report it (trust sandbox run 11 and host parity), and a digest check only where the subject interface package
        // said TRUST_E_BAD_DIGEST; otherwise the guard declines. A countersignature whose content the decoder refuses is
        // TRUST_E_COUNTER_SIGNER, as Windows answered it (cs-data, host parity).
        foreach (uint error in new[] { 0xC000A000u /* STATUS_INVALID_SIGNATURE */, 0x80090002u /* NTE_BAD_HASH */,
                     0x80092004u /* CRYPT_E_NOT_FOUND */, 0x80091008u /* CRYPT_E_INVALID_INDEX */,
                     0x8009310Bu /* CRYPT_E_ASN1_BADTAG */, 0x80091004u /* CRYPT_E_INVALID_MSG_TYPE */ })
            Assert.True(CabinetTrust.IsObservedTokenFailure(unchecked((int)error)), error.ToString("X8"));
        foreach (uint error in new[] { 0x80090006u /* NTE_BAD_SIGNATURE */, 0x80096010u /* TRUST_E_BAD_DIGEST */,
                     0x80004005u /* E_FAIL */, 0x800B0109u /* CERT_E_UNTRUSTEDROOT */, 0u })
            Assert.False(CabinetTrust.IsObservedTokenFailure(unchecked((int)error)), error.ToString("X8"));
        Assert.Equal(unchecked((int)0x80096010), CabinetTrust.DigestFailure(unchecked((int)0x80096010)));
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, CabinetTrust.DigestFailure(0));
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, CabinetTrust.DigestFailure(unchecked((int)0x80004005)));

        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        string path = Path.Combine(_folder, "cs-data.cab");
        Write(path, new Variant { CountersignatureValue = CabSignedFixture.DataContentInfo });
        var built = Guard(path, _ => 0x20, out int? verdict);
        Assert.Equal(unchecked((int)0x80096003), verdict);
        Assert.Equal([(TestSigner, (DateTime?)null)], built.Select(chain => (chain.Subject, chain.Time)));
        Guard(path, _ => 0, out verdict);
        Assert.Null(verdict);
    }

    [Fact]
    public void Each_native_check_s_failure_is_handled_where_the_guard_makes_the_check()
    {
        // R-06 of the focused verification: a failure injected at each native check the guard makes (CabinetTrust.
        // InjectedFailure), one code from each of its lists, every chain needing a missing root so that the guard answers
        // offline: the outcome is the one that check's handling gives, at the call site the guard uses. R-04: a code that
        // says neither that a countersignature verifies nor that it does not builds both outcomes' chains and leaves the
        // answer unknown.
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        string path = Path.Combine(_folder, "injected.cab");
        Write(path, new Variant());
        Assert.Equal(unchecked((int)0x800B0100), GuardInjected(path, "signature", 0x80090006u /* NTE_BAD_SIGNATURE */));
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, GuardInjected(path, "signature", 0x80091002u /* CRYPT_E_UNKNOWN_ALGO */));
        Assert.Equal(unchecked((int)0x8009000E), ThrowsInjected(path, "signature", 0x8009000Eu /* NTE_NO_MEMORY */));
        Assert.Equal(unchecked((int)0x80096010), GuardInjected(path, "digest", 0x80096010u /* TRUST_E_BAD_DIGEST */));
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, GuardInjected(path, "digest", 0u));
        Assert.Equal(unchecked((int)0x80070057), ThrowsInjected(path, "enumeration", 0x80070057u /* E_INVALIDARG */));

        Write(path, new Variant { Stamps = Stamps.ValidCountersignature });
        Assert.Equal(unchecked((int)0x80096003), GuardInjected(path, "countersignature", 0x80090006u));
        var built = new List<Build>();
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, GuardInjected(path, "countersignature", 0x80091002u, built));
        var chains = built.Where(chain => chain.Flags != CabinetTrust.BagChainFlags)
            .Select(chain => (chain.Subject, chain.Usage, chain.Time is not null)).ToHashSet();
        Assert.Superset(new HashSet<(string, string, bool)>
        {
            (TestSigner, CabinetTrust.CodeSigning, true), (TestSigner, CabinetTrust.CodeSigning, false),
            (TestCounterSigner, CabinetTrust.TimeStamping, true), (TestCounterSigner, CabinetTrust.TimeStamping, false),
            (TestCounterSigner, CabinetTrust.CodeSigning, false),
        }, chains);
        Assert.Equal(unchecked((int)0x8009000E), ThrowsInjected(path, "countersignature", 0x8009000Eu));

        Write(path, new Variant { Stamps = Stamps.ValidToken });
        Assert.Equal(unchecked((int)0x80090002), GuardInjected(path, "token", 0x80090002u /* NTE_BAD_HASH, observed */));
        Assert.Equal(SignatureTrustAnswer.RootNotAdded, GuardInjected(path, "token", 0x80090008u /* NTE_BAD_ALGID */));
        Assert.Equal(unchecked((int)0x8007000E), ThrowsInjected(path, "token", 0x8007000Eu /* E_OUTOFMEMORY */));

        static int? GuardInjected(string path, string check, uint code, List<Build>? built = null)
        {
            CabinetTrust.InjectedFailure = name => name == check ? unchecked((int)code) : null;
            try
            {
                using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                return CabinetTrust.GuardedEmbedded(path, file, CabinetTrust.CabinetSubject, Recorder(built ?? [], _ => 0x20));
            }
            finally { CabinetTrust.InjectedFailure = null; }
        }

        static int ThrowsInjected(string path, string check, uint code) =>
            Assert.Throws<Win32Exception>(() => GuardInjected(path, check, code)).NativeErrorCode;
    }

    [Fact]
    public void Only_a_bad_signature_counts_as_a_signature_that_does_not_verify()
    {
        // V2-05 of the guard verification record: only the codes of a signature that does not verify count as "does not
        // verify"; a lack of memory or a provider's failure is no answer about the signature and ends the check. Any other
        // code follows from the signature's own bytes, such as an algorithm crypt32 does not know: Windows meets it too, but
        // whether it then takes the signature as failing is not known (R-04 of the focused verification). A certificate
        // enumeration ends only with its end codes.
        foreach (uint error in new[] { 0xC000A000u /* STATUS_INVALID_SIGNATURE */, 0x80090006u /* NTE_BAD_SIGNATURE */,
                     0x80091007u /* CRYPT_E_HASH_VALUE */, 0x80091006u /* CRYPT_E_AUTH_ATTR_MISSING */,
                     0x8009310Bu /* CRYPT_E_ASN1_BADTAG */ })
        {
            Marshal.SetLastPInvokeError(unchecked((int)error));
            Assert.Equal(CabinetTrust.Verification.Fails, CabinetTrust.Verified(false));
        }
        Assert.Equal(CabinetTrust.Verification.Verifies, CabinetTrust.Verified(true));
        foreach (uint error in new[] { 0x8009000Eu /* NTE_NO_MEMORY */, 0x8007000Eu /* E_OUTOFMEMORY */,
                     0x80090020u /* NTE_FAIL */, 0x8009001Du /* NTE_PROVIDER_DLL_FAIL */, 0x80004005u /* E_FAIL */ })
        {
            Marshal.SetLastPInvokeError(unchecked((int)error));
            Assert.Equal(unchecked((int)error), Assert.Throws<Win32Exception>(() => CabinetTrust.Verified(false)).NativeErrorCode);
        }
        foreach (uint error in new[] { 0x80091002u /* CRYPT_E_UNKNOWN_ALGO */, 0x80090008u /* NTE_BAD_ALGID */,
                     0x80090003u /* NTE_BAD_KEY */, 0u })
        {
            Marshal.SetLastPInvokeError(unchecked((int)error));
            Assert.Equal(CabinetTrust.Verification.Unknown, CabinetTrust.Verified(false));
        }
        foreach (uint error in new[] { 0x80092004u /* CRYPT_E_NOT_FOUND */, 18u /* ERROR_NO_MORE_FILES */, 0x80070012u })
        {
            Marshal.SetLastPInvokeError(unchecked((int)error));
            CabinetTrust.EnumerationEnded();
        }
        foreach (uint error in new[] { 0x80070057u /* E_INVALIDARG */, 0x8009000Eu /* NTE_NO_MEMORY */, 0u })
        {
            Marshal.SetLastPInvokeError(unchecked((int)error));
            Assert.Equal(unchecked((int)error), Assert.Throws<Win32Exception>(CabinetTrust.EnumerationEnded).NativeErrorCode);
        }
    }

    [Fact]
    public void A_cabinet_without_a_signature_Windows_can_decode_is_left_to_Windows_and_one_it_cannot_read_ends_the_check()
    {
        // CABS question 4: CryptQueryObject refuses each of these with CRYPT_E_NO_MATCH, a format refusal, so the guard
        // builds no chain and leaves the cabinet to Windows: no reserve, a reserve that is no signature, a signature
        // reference outside the file or not reaching its end (R:ro20), an area that is no PKCS #7 signed message, and a
        // truncated or retagged signature.
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        string path = Path.Combine(_folder, "refused.cab");
        foreach (var (label, bytes) in UndecodableSignatures())
        {
            File.WriteAllBytes(path, bytes);
            Assert.True(CabinetTrust.RootGuard(path, NoChain) is null, label);
        }

        // CABS V-04: a cabinet that cannot be opened (held without sharing) is no format refusal: the guard throws, and
        // builds no chain.
        File.WriteAllBytes(path, Signed(CabSignedFixture.Build));
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var error = Assert.Throws<Win32Exception>(() => CabinetTrust.RootGuard(path, NoChain));
            Assert.Equal(unchecked((int)0x80070020), error.NativeErrorCode);
        }
    }

    private static IEnumerable<(string Label, byte[] Bytes)> UndecodableSignatures()
    {
        static CabTestBuilder Base() => new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored([1, 2, 3]))
            .AddFile("signed.txt", 0, 0, 3);
        static byte[] Reference(int offsetFromEnd, uint length, byte[] after)
        {
            byte[] reserve = new byte[20];
            reserve[2] = 0x10;
            int cabinet = Base().Reserve(20, 0, 0, reserve).Build().Length;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(reserve.AsSpan(4), unchecked((uint)(cabinet + offsetFromEnd)));
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(reserve.AsSpan(8), length);
            return Base().Reserve(20, 0, 0, reserve).Trailing(after).Build();
        }
        yield return ("no reserve", Base().Build());
        yield return ("a reserve of 20 zero bytes", Base().Reserve(20, 0, 0).Build());
        yield return ("a reserve of bytes 1 to 20", Base().Reserve(20, 0, 0, Enumerable.Range(1, 20).Select(i => (byte)i).ToArray()).Build());
        yield return ("R:ro20 offset cbCabinet + 8", Reference(8, 56, new byte[64]));
        yield return ("R:ro20 area 8 short of the end", Reference(0, 56, new byte[64]));
        yield return ("R:ro20 length 1", Reference(0, 1, new byte[64]));
        yield return ("an area of zero bytes", Reference(0, 56, new byte[56]));
        byte[] notContentInfo = [0x30, 0x03, 0x02, 0x01, 0x01];
        yield return ("DER that is no ContentInfo", Reference(0, (uint)notContentInfo.Length, notContentInfo));
        byte[] data = [0x30, 0x0F, 0x06, 0x09, 0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 0x01, 0x07, 0x01, 0xA0, 0x02, 0x04, 0x00];
        yield return ("a ContentInfo of data", Reference(0, (uint)data.Length, data));
        byte[] signed = Signed(CabSignedFixture.Build);
        int at = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(signed.AsSpan(44));
        int length = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(signed.AsSpan(48));
        byte[] half = signed[..(at + length / 2)];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(half.AsSpan(48), (uint)(length / 2));
        yield return ("a signature truncated to half its length", half);
        byte[] retagged = (byte[])signed.Clone();
        retagged[at] = 0x31;
        yield return ("a signature whose first tag is SET", retagged);
    }

    [Fact]
    public unsafe void The_check_asks_Windows_about_the_file_only_after_the_guard_and_never_when_it_has_a_verdict()
    {
        // CABS SF-01: Check builds the guard's chains before Windows' call for the cabinet, and makes no such call when
        // a chain needs a root that is not installed.
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        byte[] signed = new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored([1, 2, 3]))
            .AddFile("signed.txt", 0, 0, 3).Sign(CabSignedFixture.Build).Build();
        string path = Path.Combine(_folder, "wired.cab");
        File.WriteAllBytes(path, signed);
        foreach (uint status in new[] { 0u, 0x20u })
        {
            var calls = new List<string>();
            string line = CabinetTrust.Check(path, (_, _, _, _, _) => { calls.Add("chain"); return status; }, (action, data) =>
            {
                calls.Add($"windows {data->Choice}.{data->StateAction}");
                return CabinetTrust.NativeTrustCall(action, data);
            });
            Assert.True(SignatureTrustAnswer.TryParse(line, out var answer));
            Assert.Equal("chain", calls[0]);
            // The test signature's root is no installed root: Windows itself says so when it is asked.
            Assert.Equal(unchecked((int)0x800B0109), answer.Embedded);
            if (status == 0) Assert.Equal(["windows 1.1", "windows 1.2"], calls.Where(call => call.StartsWith("windows 1.", StringComparison.Ordinal)));
            else Assert.DoesNotContain(calls, call => call.StartsWith("windows 1.", StringComparison.Ordinal));
        }
    }

    [Fact]
    public unsafe void A_catalog_is_asked_about_only_after_the_guard_and_never_when_it_has_a_verdict()
    {
        // CABS SF-01 for the catalog search: a Windows file that one of the system's catalogs lists and Windows accepts.
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        string system = Environment.SystemDirectory;
        foreach (string name in new[] { "notepad.exe", "kernel32.dll", "ntdll.dll", "cmd.exe" })
        {
            string path = Path.Combine(system, name);
            if (!File.Exists(path)) continue;
            using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (CabinetTrust.VerifyCatalogs(path, file, CabinetTrust.NativeChainCall, CabinetTrust.NativeTrustCall) != 0) continue;
            foreach (uint status in new[] { 0u, 0x10000u })
            {
                var calls = new List<string>();
                // The run that lets Windows be asked keeps the real guard and only records the order (CABS V-05): Windows
                // is asked about a catalog only where the guard passes, so the test never makes it add a root.
                CabinetTrust.ChainCall chain = status == 0
                    ? (certificate, store, flags, usage, time) =>
                    {
                        calls.Add("chain " + usage);
                        return CabinetTrust.NativeChainCall(certificate, store, flags, usage, time);
                    }
                    : (_, _, _, usage, _) => { calls.Add("chain " + usage); return status; };
                int? result = CabinetTrust.VerifyCatalogs(path, file, chain,
                    (action, data) =>
                    {
                        calls.Add($"windows {data->Choice}.{data->StateAction}");
                        return CabinetTrust.NativeTrustCall(action, data);
                    });
                Assert.StartsWith("chain " + CabinetTrust.CodeSigning, calls[0], StringComparison.Ordinal);
                if (status == 0)
                {
                    Assert.Equal(0, result);
                    Assert.Contains("windows 2.1", calls);
                    Assert.True(calls.IndexOf("chain " + CabinetTrust.CodeSigning) < calls.IndexOf("windows 2.1"));
                }
                else
                {
                    Assert.Equal(unchecked((int)0x800B010A), result);
                    Assert.DoesNotContain(calls, call => call.StartsWith("windows", StringComparison.Ordinal));
                }
            }
            return;
        }
        Assert.Skip("No system file that a catalog lists and Windows accepts was found.");
    }

    private static byte[] Signed(Func<byte[], byte[]> fixture) => new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored([1, 2, 3]))
        .AddFile("signed.txt", 0, 0, 3).Sign(fixture).Build();

    private static void Write(string path, Variant variant) =>
        File.WriteAllBytes(path, Signed(cabinet => CabSignedFixture.Build(cabinet, variant)));

    /// <summary>The guard's builds other than those of the bags' certificates (<see cref="GuardAll"/> has them too).</summary>
    private static List<Build> Guard(string path, Func<Build, uint> status, out int? verdict) =>
        [.. GuardAll(path, status, out verdict).Where(chain => chain.Flags != CabinetTrust.BagChainFlags)];

    private static List<Build> GuardAll(string path, Func<Build, uint> status, out int? verdict)
    {
        var built = new List<Build>();
        verdict = CabinetTrust.RootGuard(path, Recorder(built, status));
        return built;
    }

    /// <summary>The guard of the cabinet's own signature with <paramref name="stores"/> as the signer stores.</summary>
    private static List<Build> GuardWith(string path, nint[] stores, Func<Build, uint> status, out int? verdict)
    {
        var built = new List<Build>();
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        verdict = CabinetTrust.GuardedEmbedded(path, file, CabinetTrust.CabinetSubject, Recorder(built, status), stores);
        return [.. built.Where(chain => chain.Flags != CabinetTrust.BagChainFlags)];
    }

    /// <summary>A chain call that records each build in <paramref name="built"/> and answers <paramref name="status"/>.</summary>
    private static CabinetTrust.ChainCall Recorder(List<Build> built, Func<Build, uint> status) => (certificate, store, flags, usage, time) =>
    {
        Assert.NotEqual(0, store);
        using var copy = new X509Certificate2(certificate);
        using var additional = new X509Store(store);
        var build = new Build(copy.GetNameInfo(X509NameType.SimpleName, false), flags, usage, time,
            [.. additional.Certificates.Select(item => item.GetNameInfo(X509NameType.SimpleName, false))]);
        built.Add(build);
        return status(build);
    };

    /// <summary>The time stamp's time at which <paramref name="build"/> was asked for: within a minute of the fixture's
    /// five minutes before now.</summary>
    private static DateTime StampTime(Build build)
    {
        DateTime time = Assert.NotNull(build.Time);
        Assert.InRange(time, DateTime.UtcNow.AddMinutes(-7), DateTime.UtcNow.AddMinutes(-4));
        return time;
    }

    /// <summary>An in-memory certificate store with <paramref name="certificates"/> (close it with CertCloseStore).</summary>
    private static nint MemoryStore(params X509Certificate2[] certificates)
    {
        nint store = ProbeCertOpenStore(2 /* CERT_STORE_PROV_MEMORY */, 0, 0, 0, 0);
        Assert.NotEqual(0, store);
        foreach (var certificate in certificates)
            Assert.True(ProbeCertAddEncodedCertificateToStore(store, 1 /* X509_ASN_ENCODING */, certificate.RawData,
                (uint)certificate.RawData.Length, 4 /* CERT_STORE_ADD_ALWAYS */, 0));
        return store;
    }

    [DllImport("crypt32.dll", EntryPoint = "CertOpenStore", SetLastError = true)]
    private static extern nint ProbeCertOpenStore(nint provider, uint encoding, nint cryptProvider, uint flags, nint parameter);

    [DllImport("crypt32.dll", EntryPoint = "CertAddEncodedCertificateToStore", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ProbeCertAddEncodedCertificateToStore(nint store, uint encoding, byte[] encoded, uint size,
        uint disposition, nint context);

    [DllImport("crypt32.dll", EntryPoint = "CertCloseStore")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ProbeCertCloseStore(nint store, uint flags);
}
