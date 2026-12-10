using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using FileCat.Core.Inspect;
using Microsoft.Win32.SafeHandles;

namespace FileCat.ShellHost;

/// <summary>
/// The root guard (EMBEDDED_AND_SIGNATURES §3.3, helper steps 3 and 4; review questions CABS Q-3 and Q-6; the guard
/// review of c7657d3b5). A Windows chain build that may update its roots adds to the computer's AuthRoot store a root that
/// Windows' trusted root list names but the computer lacks, also with <c>WTD_CACHE_ONLY_URL_RETRIEVAL</c> and without
/// any network: measured in a disposable Windows Sandbox, where Microsoft Root Certificate Authority 2011, once removed,
/// was added back by the check of a cabinet it signs. So before each <c>WinVerifyTrust</c> call the helper builds, with
/// root auto update off, the chains that call builds, as the Q-6 CAPI2 logs show them: the same certificates, usages,
/// validation times and additional stores (<see cref="SignatureStep"/>), and, where Windows' choice is not known, each
/// candidate. When one of them
/// needs a root that is not installed, Windows is not asked; the result is the answer Windows gives offline where the
/// guard knows it, and otherwise <see cref="SignatureTrustAnswer.RootNotAdded"/>.
/// </summary>
internal static unsafe partial class CabinetTrust
{
    /// <summary><c>CERT_CHAIN_DISABLE_AUTH_ROOT_AUTO_UPDATE | CERT_CHAIN_CACHE_ONLY_URL_RETRIEVAL</c>.</summary>
    internal const uint GuardChainFlags = 0x104;

    /// <summary>The flags of the chains of the bags' certificates (<see cref="BagChains"/>): the guard's, with
    /// <c>CERT_CHAIN_CACHE_END_CERT</c>, which changes no status (Windows' own builds carry it) and tells these builds
    /// apart.</summary>
    internal const uint BagChainFlags = GuardChainFlags | 0x1;

    /// <summary><c>CERT_CHAIN_TIMESTAMP_TIME</c>: the end certificate is checked at the given time, the others at the
    /// current time. Windows built one cabinet's signer chain with it (Q-3) and the others' without it (Q-6); which one it
    /// uses is not known, so a chain at a time stamp's time is built both ways.</summary>
    internal const uint TimeStampTimeFlag = 0x200;

    internal const int UntrustedRoot = unchecked((int)0x800B0109), Chaining = unchecked((int)0x800B010A),
        ExplicitDistrust = unchecked((int)0x800B0111), BadDigest = unchecked((int)0x80096010),
        NoSignerCertificate = unchecked((int)0x80096002), NoSignature = unchecked((int)0x800B0100),
        CounterSignerError = unchecked((int)0x80096003), TimeStampError = unchecked((int)0x80096005),
        InvalidParameter = 0x57;

    /// <summary>The error bits of a chain that needs a root this computer lacks (<c>CERT_TRUST_IS_UNTRUSTED_ROOT</c>,
    /// <c>CERT_TRUST_IS_PARTIAL_CHAIN</c>), and <c>CERT_TRUST_IS_EXPLICIT_DISTRUST</c>.</summary>
    internal const uint RootBits = 0x20 | 0x10000, DistrustBit = 0x04000000;

    /// <summary><c>CERT_TRUST_IS_REVOKED</c>, which Windows sets with <see cref="DistrustBit"/> on a certificate that a
    /// Disallowed store holds (trust sandbox run 11, stage s20: the signer's chain was 0x04000024).</summary>
    internal const uint RevokedBit = 0x4;

    /// <summary><c>CERT_CHAIN_RETURN_LOWER_QUALITY_CONTEXTS</c>: the engine also returns the other chains it built for the
    /// certificate.</summary>
    internal const uint LowerQualityFlag = 0x80;

    /// <summary>
    /// FileCat's own bit in the status the native chain call returns (no <c>CERT_TRUST_*</c> error uses it): another chain
    /// the engine built for the certificate, a lower-quality context, needs a root that is not installed. Root auto update
    /// adds such roots too: in the trust sandbox's program experiment (the guard review's question 2) a program whose
    /// token carries a cross-certificate was checked with its selected chain trusted through an installed root, and
    /// Windows added the root of the other path to AuthRoot. Windows must then not be asked; the selected chain's status
    /// still gives the offline answer.
    /// </summary>
    internal const uint OtherChainNeedsRoot = 0x80000000;

    private const uint Encoding = 0x00010001; // X509_ASN_ENCODING | PKCS_7_ASN_ENCODING
    private const string TimeStampToken = "1.3.6.1.4.1.311.3.3.1"; // RFC 3161 time stamp, as Authenticode carries it
    private const string CounterSignature = "1.2.840.113549.1.9.6";
    private const string SigningTime = "1.2.840.113549.1.9.5";
    private const string NestedSignature = "1.3.6.1.4.1.311.2.4.1";

    /// <summary>The most nested signatures the guard walks; beyond them Windows' chains are not known.</summary>
    internal const int MaxNested = 32;

    /// <summary>The most certificates of a message's bags the guard chains (<see cref="BagChains"/>; V2-08 of the guard
    /// verification record): each is a chain build with its lower-quality contexts, so a bag of thousands would turn the
    /// check into a time-out. A signature that carries more declines (<see cref="ChainWalk.Unknown"/>). An Authenticode
    /// signature carries its signer's chain, and its time stamp's some more.</summary>
    internal const int MaxBagCertificates = 64;

    /// <summary>The system stores of the current user where Windows looks for a signer's or a countersigner's certificate
    /// that the signed message lacks, after the message's own (Q-6: a certificate in the computer's CA, Root and Trust
    /// stores and in the user's My store was found and chained). The first lookup that misses the message adds them to the
    /// additional store of every chain Windows builds for the message, Root's certificates listed first after the
    /// message's (trust sandbox run 4; the order of the others is not visible there).</summary>
    internal static readonly string[] SignerStores = ["ROOT", "TRUST", "CA", "MY"];

    /// <summary>One guard chain build of <paramref name="certificate"/>, with <paramref name="store"/> as the additional
    /// store, the enhanced key usage <paramref name="usage"/> (none when empty), and the validation time
    /// <paramref name="time"/> (UTC; the current time when null); returns the chain's error status
    /// (<c>CERT_TRUST_STATUS.dwErrorStatus</c>).</summary>
    internal delegate uint ChainCall(nint certificate, nint store, uint flags, string usage, DateTime? time);

    /// <summary>The usage of a signer's chain (<c>szOID_PKIX_KP_CODE_SIGNING</c>) and of a time-stamp signer's
    /// (<c>szOID_PKIX_KP_TIMESTAMP_SIGNING</c>), as Windows' Authenticode policy requests them.</summary>
    internal const string CodeSigning = "1.3.6.1.5.5.7.3.3", TimeStamping = "1.3.6.1.5.5.7.3.8";

    internal static readonly ChainCall NativeChainCall = ChainStatus;

    /// <summary>
    /// The code Windows gives offline for a chain with <paramref name="errorStatus"/> when the chain needs a root that
    /// is not installed (<see cref="RootBits"/>); null when it needs none.
    /// </summary>
    internal static int? GuardVerdict(uint errorStatus) =>
        (errorStatus & RootBits) == 0 ? null
        : (errorStatus & DistrustBit) != 0 ? ExplicitDistrust
        : (errorStatus & 0x10000) != 0 ? Chaining
        : UntrustedRoot;

    /// <summary>The verdict of a time-stamp signer's chain: a time stamp whose chain fails makes Windows report
    /// <c>TRUST_E_TIME_STAMP</c> (Q-6: a valid countersignature and a valid token whose roots were not installed, with the
    /// signer's root installed).</summary>
    internal static int? StampVerdict(uint errorStatus) => GuardVerdict(errorStatus) is null ? null : TimeStampError;

    /// <summary>
    /// The failures to open a signed message that refuse the content itself, so that Windows' own call, which decodes it
    /// the same way, fails before it builds any chain: no signed message of the kinds asked for (<c>CRYPT_E_NO_MATCH</c>,
    /// which <c>CryptQueryObject</c> gives for every absent or malformed signature the Q-4 probe tried), no signature,
    /// an unknown subject form, and the decoder's errors about the bytes. A read, memory or internal failure
    /// (<c>CRYPT_E_FILE_ERROR</c>, <c>CRYPT_E_ASN1_MEMORY</c>, <c>CRYPT_E_ASN1_INTERNAL</c>, <c>NTE_NO_MEMORY</c>, a Win32
    /// error) or a generic one (<c>E_FAIL</c>, <c>CRYPT_E_MSG_ERROR</c>) is none of them: it ends the check unfinished.
    /// The same list decides whether a time stamp could not be read (Windows builds no chain for it) or the check ends.
    /// </summary>
    private static readonly HashSet<int> FormatRefusals =
    [
        unchecked((int)0x80092009), // CRYPT_E_NO_MATCH
        unchecked((int)0x800B0100), // TRUST_E_NOSIGNATURE
        unchecked((int)0x800B0003), // TRUST_E_SUBJECT_FORM_UNKNOWN
        unchecked((int)0x8009200D), // CRYPT_E_BAD_MSG
        unchecked((int)0x80091004), // CRYPT_E_INVALID_MSG_TYPE
        unchecked((int)0x80091005), // CRYPT_E_UNEXPECTED_ENCODING
        unchecked((int)0x8009200A), // CRYPT_E_UNEXPECTED_MSG_TYPE
        unchecked((int)0x80092002), // CRYPT_E_BAD_ENCODE
        unchecked((int)0x80093102), // CRYPT_E_ASN1_EOD
        unchecked((int)0x80093103), // CRYPT_E_ASN1_CORRUPT
        unchecked((int)0x80093104), // CRYPT_E_ASN1_LARGE
        unchecked((int)0x80093105), // CRYPT_E_ASN1_CONSTRAINT
        unchecked((int)0x80093107), // CRYPT_E_ASN1_OVERFLOW
        unchecked((int)0x80093108), // CRYPT_E_ASN1_BADPDU
        unchecked((int)0x8009310A), // CRYPT_E_ASN1_BADREAL
        unchecked((int)0x8009310B), // CRYPT_E_ASN1_BADTAG
        unchecked((int)0x8009310C), // CRYPT_E_ASN1_CHOICE
        unchecked((int)0x8009310D), // CRYPT_E_ASN1_RULE
        unchecked((int)0x8009310E), // CRYPT_E_ASN1_UTF8
        unchecked((int)0x80093133), // CRYPT_E_ASN1_PDU_TYPE
        unchecked((int)0x80093134), // CRYPT_E_ASN1_NYI
        unchecked((int)0x80093201), // CRYPT_E_ASN1_EXTENDED
        unchecked((int)0x80093202), // CRYPT_E_ASN1_NOEOD
    ];

    /// <summary>Whether <paramref name="error"/>, from opening a signed message, is one of <see cref="FormatRefusals"/>.</summary>
    internal static bool IsFormatRefusal(int error) => FormatRefusals.Contains(error);

    /// <summary>
    /// The failures of a signature's or a countersignature's verification (<c>CMSG_CTRL_VERIFY_SIGNATURE_EX</c>,
    /// <c>CryptMsgVerifyCountersignatureEncodedEx</c>) that say it does not verify: a signature value that does not match
    /// the key (<c>STATUS_INVALID_SIGNATURE</c> from the fixtures' changed RSA signatures, as for a token, or
    /// <c>NTE_BAD_SIGNATURE</c>), a signed digest attribute that does not match or is missing; and the format refusals.
    /// A lack of memory or a provider's failure is no answer about the signature and ends the check unfinished (V2-05 of
    /// the guard verification record); any other failure, such as an algorithm crypt32 does not know, follows from the
    /// signature's own bytes, so Windows meets it too, but whether it then takes the signature as failing is not known
    /// (<see cref="Verification.Unknown"/>, R-04 of the focused verification).
    /// </summary>
    private static readonly HashSet<int> SignatureRefusals =
    [
        unchecked((int)0xC000A000), // STATUS_INVALID_SIGNATURE
        unchecked((int)0x80090006), // NTE_BAD_SIGNATURE
        unchecked((int)0x80091007), // CRYPT_E_HASH_VALUE
        unchecked((int)0x80091006), // CRYPT_E_AUTH_ATTR_MISSING
    ];

    /// <summary>The outcomes of a signature's or a countersignature's verification.</summary>
    internal enum Verification { Verifies, Fails, Unknown }

    /// <summary>The failures of a verification that are the computer's, not the signature's: a lack of memory
    /// (<see cref="ResourceFailures"/>) and a cryptographic provider that fails or cannot be loaded.</summary>
    private static readonly HashSet<int> ProviderFailures =
    [
        unchecked((int)0x80090020), // NTE_FAIL
        unchecked((int)0x8009001D), // NTE_PROVIDER_DLL_FAIL
        unchecked((int)0x8009001E), // NTE_PROV_DLL_NOT_FOUND
        unchecked((int)0x80090017), // NTE_PROV_TYPE_NOT_DEF
        unchecked((int)0x80090018), // NTE_PROV_TYPE_ENTRY_BAD
        unchecked((int)0x8009002D), // NTE_INTERNAL_ERROR
        unchecked((int)0x80093101), // CRYPT_E_ASN1_INTERNAL
        unchecked((int)0x80004005), // E_FAIL
    ];

    /// <summary>The outcome of a verification that returned <paramref name="verifies"/>: <see cref="Verification.Fails"/>
    /// for one of <see cref="SignatureRefusals"/> or <see cref="FormatRefusals"/>, a throw for a lack of memory or a
    /// provider's failure, <see cref="Verification.Unknown"/> for any other code.</summary>
    internal static Verification Verified(bool verifies)
    {
        if (verifies) return Verification.Verifies;
        int error = Marshal.GetLastPInvokeError();
        if (SignatureRefusals.Contains(error) || IsFormatRefusal(error)) return Verification.Fails;
        if (ResourceFailures.Contains(error) || ProviderFailures.Contains(error)) throw new Win32Exception(error);
        return Verification.Unknown;
    }

    /// <summary>
    /// Tests: a failure code to report from one of the guard's native checks instead of making it, by the check's name
    /// (<c>signature</c>, <c>countersignature</c>, <c>token</c>, <c>digest</c>, <c>enumeration</c>, <c>store</c>), so that each call
    /// site's handling of a code is tested where it is used (R-06 of the focused verification); null for every check
    /// made. Per thread: the guard runs on its caller's thread.
    /// </summary>
    [ThreadStatic] internal static Func<string, int?>? InjectedFailure;

    /// <summary>Whether a test injected a failure for <paramref name="check"/>; then its code is the last error.</summary>
    private static bool Injected(string check)
    {
        if (InjectedFailure?.Invoke(check) is not int code) return false;
        Marshal.SetLastPInvokeError(code);
        return true;
    }

    /// <summary>The ends of a certificate enumeration (<c>CRYPT_E_NOT_FOUND</c>; <c>ERROR_NO_MORE_FILES</c> from an
    /// external store); any other failure ends the check (V2-05).</summary>
    internal static void EnumerationEnded()
    {
        int error = Marshal.GetLastPInvokeError();
        if (error is not (unchecked((int)0x80092004) or 18 or unchecked((int)0x80070012))) throw new Win32Exception(error);
    }

    /// <summary>
    /// The failures of a token's verification (<c>CryptVerifyTimeStampSignature</c>) whose code Windows was seen to report
    /// as its answer, besides the format refusals of a malformed TSTInfo (trust sandbox run 11 and host parity): a bad
    /// signature, a wrong message imprint, a signer in neither the token nor the message, and a token without a
    /// SignerInfo. Another code is not known to be Windows' answer, so the guard declines for it (V2-13 of the guard
    /// verification record).
    /// </summary>
    private static readonly HashSet<int> ObservedTokenFailures =
    [
        unchecked((int)0xC000A000), // STATUS_INVALID_SIGNATURE
        unchecked((int)0x80090002), // NTE_BAD_HASH
        unchecked((int)0x80092004), // CRYPT_E_NOT_FOUND
        unchecked((int)0x80091008), // CRYPT_E_INVALID_INDEX
    ];

    /// <summary>Whether Windows was seen to answer <paramref name="error"/> for a token that does not verify.</summary>
    internal static bool IsObservedTokenFailure(int error) => ObservedTokenFailures.Contains(error) || IsFormatRefusal(error);

    /// <summary>The failures of a token's verification that are a lack of memory, not an answer about the token: they
    /// end the check unfinished.</summary>
    private static readonly HashSet<int> ResourceFailures =
    [
        unchecked((int)0x8007000E), // E_OUTOFMEMORY
        unchecked((int)0x80070008), // ERROR_NOT_ENOUGH_MEMORY
        unchecked((int)0x8009000E), // NTE_NO_MEMORY
        unchecked((int)0x80093106), // CRYPT_E_ASN1_MEMORY
        unchecked((int)0x80090300), // SEC_E_INSUFFICIENT_MEMORY
        unchecked((int)0xC0000017), // STATUS_NO_MEMORY
    ];

    /// <summary>
    /// The guard for the signature of a catalog that lists the file (helper step 4): null when every chain Windows would
    /// build for it reaches an installed root, or when the catalog carries no signed message; otherwise Windows' offline
    /// answer for the catalog's signature (<see cref="SignatureAnswer"/> without the file's digest, which the catalog's
    /// listing of the file's hash stands for), or <see cref="SignatureTrustAnswer.RootNotAdded"/>.
    /// </summary>
    internal static int? RootGuard(string signedFile, ChainCall chain) => Guarded(signedFile, chain, null, null);

    /// <summary>
    /// The embedded result when the guard keeps Windows from being asked about the cabinet (helper step 3): Windows'
    /// offline answer, which is the first error it finds before the chains (<see cref="SignatureAnswer"/>, the cabinet's
    /// own digest included) or else the first deciding chain's code, or <see cref="SignatureTrustAnswer.RootNotAdded"/>
    /// where that answer is not known. Null when the guard lets Windows be asked.
    /// </summary>
    internal static int? GuardedEmbedded(string path, SafeFileHandle file, Guid subject, ChainCall chain) =>
        GuardedEmbedded(path, file, subject, chain, null);

    /// <summary><see cref="GuardedEmbedded(string, SafeFileHandle, Guid, ChainCall)"/> with
    /// <paramref name="signerStores"/> in place of the user's <see cref="SignerStores"/> (tests: an in-memory store).</summary>
    internal static int? GuardedEmbedded(string path, SafeFileHandle file, Guid subject, ChainCall chain,
        IReadOnlyList<nint>? signerStores) =>
        Guarded(path, chain, message => DigestError(message, path, file, subject), signerStores);

    private static int? Guarded(string path, ChainCall chain, Func<SignedMessage, int?>? digest, IReadOnlyList<nint>? signerStores)
    {
        using var message = SignedMessage.Open(path);
        if (message is null) return null;
        using var step = SignatureStep.Walk(message, signerStores, []);
        var walk = new ChainWalk();
        WalkChains(step, chain, walk, deciding: true);
        int? before = SignatureAnswer(step, digest);
        if (before is not null || walk.AnyFailure || walk.Uncertain || walk.ChainsUnknown)
        {
            int count = 0;
            WalkNested(step, chain, walk, signerStores, ref count);
        }
        return walk.Result(() => before);
    }

    /// <summary>
    /// What the guard's chains say, in Windows' order of answers (signer by signer: the signer's chain, then its time
    /// stamp's): whether one of them needs a root that is not installed, so that Windows must not be asked, and the code of
    /// the first deciding chain that fails when Windows' code for it is known.
    /// </summary>
    internal sealed class ChainWalk
    {
        /// <summary>Whether any chain built needs a root that is not installed.</summary>
        internal bool NeedsRoot { get; private set; }

        /// <summary>Whether a chain that needs a root is not a distrusted one (R-05 of the focused verification): only
        /// then may a decline say that Windows might add a root; otherwise it says that a certificate is distrusted.</summary>
        internal bool NeedsRootBesidesDistrust { get; private set; }

        private void RootNeeded(uint status)
        {
            if ((status & RootBits) == 0) return;
            NeedsRoot = true;
            if ((status & DistrustBit) == 0) NeedsRootBesidesDistrust = true;
        }

        /// <summary>Whether the chains Windows builds are not known (<see cref="Unknown"/>).</summary>
        internal bool ChainsUnknown { get; private set; }

        /// <summary>Whether a chain built so far has any error, so that Windows' primary signature may fail.</summary>
        internal bool AnyFailure { get; private set; }

        /// <summary>Whether nested signatures were walked (<see cref="Nested"/>), decoded or not.</summary>
        internal bool NestedWalked { get; private set; }

        /// <summary>The code of the first deciding chain that fails, when only its root bits fail it.</summary>
        internal int? Answer { get; private set; }

        /// <summary>Whether Windows' answer from the chains is not known: a deciding chain fails with an error other than the
        /// root ones, before or after the first that fails by its root bits alone (trust sandbox run 8: with one signer's
        /// root missing and a later signer distrusted, Windows reported the distrust; run 11, stage s20:
        /// <c>CERT_E_REVOKED</c>), or two candidate builds differ where the answer is not yet known or either could change
        /// it. A first failure by the root bits alone is the answer also where it is a signer's time stamp and a later
        /// signer's chain fails too: trust sandbox run 12 (V2-11 of the guard verification record) found Windows reporting
        /// <c>TRUST_E_TIME_STAMP</c> there, with the time-stamped signer first.</summary>
        internal bool Uncertain { get; private set; }

        /// <summary>Whether a deciding chain was recorded before.</summary>
        private bool _decided;


        /// <summary>A chain whose status decides Windows' answer, and <paramref name="code"/> of a status with root bits.
        /// A status that fails by its root bits alone gives its code where it is the first that fails, and leaves an earlier
        /// answer standing. A distrusted chain (<see cref="DistrustBit"/>, the root bits and <see cref="RevokedBit"/>) gives
        /// <c>TRUST_E_EXPLICIT_DISTRUST</c> only as the first deciding chain, the first signer's: trust sandbox run 11
        /// (stage s20, the signer's certificate in the user's Disallowed store under its installed root) showed that answer
        /// for every cabinet whose first SignerInfo had the distrusted signer, also with a later signer's root missing, and
        /// <c>CERT_E_REVOKED</c> where the distrusted signer came after a signer whose root was missing (V2-07 of the guard
        /// verification record).</summary>
        internal void Deciding(uint status, Func<uint, int?> code)
        {
            status = OtherChains(status);
            bool first = !_decided;
            _decided = true;
            if (status != 0) AnyFailure = true;
            RootNeeded(status);
            if (status == 0) return;
            if (RootOnly(status) || first && Distrusted(status) && code(status) == ExplicitDistrust) Answer ??= code(status);
            else Uncertain = true;
        }

        /// <summary>Two candidate builds of one deciding chain, of which Windows makes one: equal, they are that chain;
        /// different, the chain's outcome is not known, so an answer stays only where an earlier chain gave it and neither
        /// candidate can change it (passing, or failing by its root bits alone; V2-04 of the guard verification
        /// record).</summary>
        internal void Deciding(uint first, uint second, Func<uint, int?> code)
        {
            first = OtherChains(first);
            second = OtherChains(second);
            if (first == second)
            {
                Deciding(first, code);
                return;
            }
            _decided = true;
            AnyFailure = true;
            RootNeeded(first);
            RootNeeded(second);
            if (Answer is null || !KeepsAnswer(first) || !KeepsAnswer(second)) Uncertain = true;
        }

        /// <summary>A status that fails by its root bits alone.</summary>
        private static bool RootOnly(uint status) => (status & RootBits) != 0 && (status & ~RootBits) == 0;

        /// <summary>The status of a distrusted chain as Windows reports it: the distrust, the root bits, and maybe the
        /// revocation Windows sets with the distrust.</summary>
        private static bool Distrusted(uint status) =>
            (status & DistrustBit) != 0 && (status & RootBits) != 0 && (status & ~(RootBits | DistrustBit | RevokedBit)) == 0;

        /// <summary>A later chain's status that leaves an earlier answer standing.</summary>
        private static bool KeepsAnswer(uint status) => status == 0 || RootOnly(status);

        /// <summary>A chain that Windows may build but whose status is not known to decide its answer.</summary>
        internal void Undeciding(uint status)
        {
            status = OtherChains(status);
            if (status != 0) AnyFailure = true;
            RootNeeded(status);
        }

        /// <summary>A status with <see cref="OtherChainNeedsRoot"/>: a root is needed, and the selected chain's own status
        /// remains.</summary>
        private uint OtherChains(uint status)
        {
            if ((status & OtherChainNeedsRoot) == 0) return status;
            NeedsRoot = true;
            NeedsRootBesidesDistrust = true;
            AnyFailure = true;
            return status & ~OtherChainNeedsRoot;
        }

        /// <summary>Nested signatures were walked, their chains deciding nothing: Windows' answer depends on them in ways
        /// not known, so a missing root anywhere makes the guard decline.</summary>
        internal void Nested() => NestedWalked = true;

        /// <summary>The chains Windows builds are not known (an unsettled token, <see cref="StampFacts.Unsettled"/>): the
        /// guard cannot tell that none of them needs a root, so Windows must not be asked, and its answer is known only
        /// where an error comes before the chains.</summary>
        internal void Unknown() => ChainsUnknown = true;

        /// <summary>
        /// The guard's result: null when no chain needs a missing root and the chains are known (Windows may be asked);
        /// otherwise the error Windows finds before the chains (<paramref name="beforeChains"/>), else the first deciding
        /// chain's code, else <see cref="SignatureTrustAnswer.RootNotAdded"/>.
        /// </summary>
        internal int? Result(Func<int?> beforeChains)
        {
            int? result = !NeedsRoot && !ChainsUnknown ? null
                : NestedWalked ? SignatureTrustAnswer.RootNotAdded
                : beforeChains() ?? (Uncertain || ChainsUnknown ? SignatureTrustAnswer.RootNotAdded : Answer ?? SignatureTrustAnswer.RootNotAdded);
            // A decline where every chain that needs a root is distrusted says so (R-05 of the focused verification): run
            // 13's stage s20 declined dual-signed cabinets of a distrusted signer, which Windows answered as distrusted.
            return result == SignatureTrustAnswer.RootNotAdded && NeedsRoot && !NeedsRootBesidesDistrust && !ChainsUnknown
                ? SignatureTrustAnswer.DistrustedNotChecked : result;
        }
    }

    /// <summary>
    /// The chains Windows builds for the message after its signature step (<see cref="SignatureStep"/>), each built by
    /// the guard first and recorded in <paramref name="walk"/>, with the step's chain stores as the additional store.
    /// Every SignerInfo whose certificate was found: its chain for code signing, at the time of its time stamp when that
    /// verifies (and then also with <see cref="TimeStampTimeFlag"/>); then the chains of its time stamp
    /// (<see cref="StampChains"/>). Other countersignatures and tokens of the signer, which Windows was not seen to look
    /// at, are chained too as undeciding (G-03), as is a signer found only among an earlier signer's token certificates
    /// (G-02). An unsettled step leaves Windows' chains unknown. With <paramref name="deciding"/> false (a nested
    /// signature's), no chain decides.
    /// </summary>
    private static void WalkChains(SignatureStep step, ChainCall chain, ChainWalk walk, bool deciding)
    {
        using var additional = step.ChainStores();
        nint stores = additional.Handle;
        bool messageDecides = deciding;
        foreach (var signer in step.Signers)
        {
            if (signer.Certificate == 0) continue;
            var stamp = signer.Stamp;
            deciding = messageDecides && signer.Origin != SignerOrigin.Tokens;
            if (stamp.Time is DateTime time)
            {
                uint first = chain(signer.Certificate, stores, GuardChainFlags, CodeSigning, time);
                uint second = chain(signer.Certificate, stores, GuardChainFlags | TimeStampTimeFlag, CodeSigning, time);
                if (deciding) walk.Deciding(first, second, GuardVerdict);
                else walk.Undeciding(first | second);
                if (stamp.Ambiguous) walk.Undeciding(chain(signer.Certificate, stores, GuardChainFlags, CodeSigning, null));
            }
            else
            {
                uint status = chain(signer.Certificate, stores, GuardChainFlags, CodeSigning, null);
                if (deciding) walk.Deciding(status, GuardVerdict);
                else walk.Undeciding(status);
            }
            StampChains(stamp, stores, chain, walk, deciding);
            foreach (var other in signer.Others) StampChains(other, stores, chain, walk, deciding: false);
        }
        BagChains(step, stores, chain, walk);
        if (step.Unsettled) walk.Unknown();
    }

    /// <summary>
    /// Every certificate of the message's bag and of its time stamps' tokens chained without a usage at the current time,
    /// deciding nothing. Windows' engine, with root auto update, adds a root of its list that it meets on any path through
    /// these certificates, not only on the chain it selects: in the trust sandbox's program experiment (the guard review's
    /// question 2), a program whose token carries DigiCert Trusted Root G4 both self-signed and cross-signed by DigiCert
    /// Assured ID Root CA was checked with the selected chain trusted, through whichever of the two roots was installed,
    /// and Windows added the other to AuthRoot; the engine returned no lower-quality chain for that path. A certificate of
    /// the bags whose own chain needs a root that is not installed keeps Windows from being asked.
    /// </summary>
    private static void BagChains(SignatureStep step, nint stores, ChainCall chain, ChainWalk walk)
    {
        int count = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var issuers = new Queue<byte[]>();
        foreach (nint bag in step.Bags)
        {
            nint certificate = 0;
            try
            {
                while ((certificate = CertEnumCertificatesInStore(bag, certificate)) != 0)
                {
                    if (++count > MaxBagCertificates)
                    {
                        walk.Unknown();
                        return;
                    }
                    walk.Undeciding(chain(certificate, stores, BagChainFlags, "", null));
                    Remember(certificate, seen, issuers);
                }
                Injected("enumeration");
                EnumerationEnded();
            }
            finally { if (certificate != 0) CertFreeCertificateContext(certificate); }
        }
        foreach (var signer in step.Signers)
        {
            if (signer.Certificate != 0) Remember(signer.Certificate, seen, issuers);
            foreach (var stamp in signer.Others.Prepend(signer.Stamp))
                if (stamp.Signer != 0) Remember(stamp.Signer, seen, issuers);
        }
        StoreIssuerChains(step, stores, chain, walk, seen, issuers, count);
    }

    /// <summary>A certificate chained or found: its issuer's name is looked for in the signer stores, once.</summary>
    private static void Remember(nint certificate, HashSet<string> seen, Queue<byte[]> issuers)
    {
        using var copy = new X509Certificate2(certificate);
        if (seen.Add(copy.Thumbprint)) issuers.Enqueue(copy.IssuerName.RawData);
    }

    /// <summary>
    /// The certificates of the signer stores (the user's ROOT, TRUST, CA and MY, with the computer's) that may issue a
    /// certificate of the bags, a signer's or a time stamp's, and those that may issue them in turn, chained like the
    /// bags' certificates, deciding nothing (R-01 of the focused verification of the guard). Windows' engine looks for
    /// issuers in those stores too, and it fetches a missing root of its list for a path it explores (trust sandbox
    /// program run A, stage p02: DigiCert Assured ID Root CA, the issuer of a bag's cross-certificate), so a
    /// cross-certificate in a CA store may lead it to such a root: here the guard finds the missing root itself and
    /// declines. The certificates found count with the bags' toward <see cref="MaxBagCertificates"/>.
    /// </summary>
    private static void StoreIssuerChains(SignatureStep step, nint stores, ChainCall chain, ChainWalk walk,
        HashSet<string> seen, Queue<byte[]> issuers, int count)
    {
        var asked = new HashSet<string>(StringComparer.Ordinal);
        while (issuers.TryDequeue(out byte[]? name))
        {
            if (!asked.Add(Convert.ToBase64String(name))) continue;
            nint found = 0;
            try
            {
                fixed (byte* bytes = name)
                {
                    var subject = new Blob { Size = (uint)name.Length, Data = bytes };
                    while ((found = CertFindCertificateInStore(step.Stores, Encoding, 0, 0x00020007 /* CERT_FIND_SUBJECT_NAME */,
                               &subject, found)) != 0)
                    {
                        using (var copy = new X509Certificate2(found))
                            if (seen.Contains(copy.Thumbprint)) continue;
                        if (++count > MaxBagCertificates)
                        {
                            walk.Unknown();
                            return;
                        }
                        walk.Undeciding(chain(found, stores, BagChainFlags, "", null));
                        Remember(found, seen, issuers);
                    }
                }
                Injected("store");
                EnumerationEnded();
            }
            finally { if (found != 0) CertFreeCertificateContext(found); }
        }
    }

    /// <summary>
    /// The chains of nested signatures (1.3.6.1.4.1.311.2.4.1), which Windows checks when the primary signature fails
    /// (trust sandbox run 5: a nested signature's signer was chained after an untrusted root and after a bad digest, and
    /// not after a primary signature that passed). Walked when the primary signature may fail: an error before its
    /// chains, or a chain with any error. Each nested message is walked as a message of its own, with the stores of the
    /// message it is nested in before its own, and so are the signatures nested in it, up to <see cref="MaxNested"/>;
    /// none of their chains decides, and Windows' answer then depends on them in ways not yet known (Q-6 host parity: a
    /// nested signature's chain error replaced a primary signature that did not verify, while a primary bad digest
    /// stayed), so a missing root anywhere makes the guard decline. A nested value is decoded only here, when it is
    /// walked; one that is no signed message has nothing to chain but is walked all the same: Windows' error for it
    /// replaced the primary answer (V2-06 of the guard verification record: a ContentInfo of data gave
    /// <c>CRYPT_E_INVALID_MSG_TYPE</c> after an untrusted root and after a bad digest).
    /// </summary>
    private static void WalkNested(SignatureStep outer, ChainCall chain, ChainWalk walk, IReadOnlyList<nint>? signerStores, ref int count)
    {
        foreach (byte[] value in outer.NestedValues)
        {
            walk.Nested();
            if (++count > MaxNested)
            {
                walk.Unknown();
                return;
            }
            using var message = SignedMessage.Decode(value);
            if (message is null) continue;
            using var step = SignatureStep.Walk(message, signerStores, outer.ChainStoresNow);
            WalkChains(step, chain, walk, deciding: false);
            WalkNested(step, chain, walk, signerStores, ref count);
        }
    }

    /// <summary>
    /// The chains Windows builds for a time stamp, with <paramref name="stores"/>, the message's chain stores, as the
    /// additional store: a countersignature that verifies with a signing time, its signer for time stamping at that time
    /// (also with <see cref="TimeStampTimeFlag"/>); one without a signing time, its signer for code signing at the current
    /// time, which decides nothing; one that does not verify, its signer for code signing and time stamping, whose error
    /// Windows reports before any chain. A token that verifies: its signer without a usage at the current time, which
    /// Windows builds while it verifies the token, with the message's and the token's certificates (Q-6 CAPI2) or, when
    /// the chain stores held more by then, also with those (the two candidates), and for time stamping at the token's
    /// time. One that does not verify, or that Windows does not look at: the same chains at the current time with the
    /// message's and the token's certificates, deciding nothing. A time-stamp chain that fails gives
    /// <c>TRUST_E_TIME_STAMP</c>.
    /// </summary>
    private static void StampChains(StampFacts stamp, nint stores, ChainCall chain, ChainWalk walk, bool deciding)
    {
        if (stamp.Signer == 0) return;
        Func<uint, int?> code = StampVerdict;
        if (stamp.Kind == StampKind.Countersignature)
        {
            if (stamp.Verifies && stamp.Time is DateTime time)
            {
                uint first = chain(stamp.Signer, stores, GuardChainFlags, TimeStamping, time);
                uint second = chain(stamp.Signer, stores, GuardChainFlags | TimeStampTimeFlag, TimeStamping, time);
                if (deciding) walk.Deciding(first, second, code);
                else walk.Undeciding(first | second);
            }
            if (!stamp.Verifies || stamp.Time is null || stamp.VerificationUnknown)
            {
                walk.Undeciding(chain(stamp.Signer, stores, GuardChainFlags, CodeSigning, null));
                if (!stamp.Verifies || stamp.VerificationUnknown)
                    walk.Undeciding(chain(stamp.Signer, stores, GuardChainFlags, TimeStamping, null));
            }
            return;
        }
        uint plain = chain(stamp.Signer, stamp.TokenStores, GuardChainFlags, "", null);
        uint then = stamp.StoresThen == 0 ? plain : chain(stamp.Signer, stamp.StoresThen, GuardChainFlags, "", null);
        if (stamp.Verifies && stamp.InChainStores && stamp.Time is DateTime at)
        {
            uint first = chain(stamp.Signer, stores, GuardChainFlags, TimeStamping, at);
            uint second = chain(stamp.Signer, stores, GuardChainFlags | TimeStampTimeFlag, TimeStamping, at);
            if (deciding)
            {
                walk.Deciding(plain, then, code);
                walk.Deciding(first, second, code);
            }
            else walk.Undeciding(plain | then | first | second);
        }
        else if (stamp.Verifies && stamp.Time is DateTime other)
        {
            // A token Windows does not look at (G-03), with its own certificates.
            uint first = chain(stamp.Signer, stamp.TokenStores, GuardChainFlags, TimeStamping, other);
            uint second = chain(stamp.Signer, stamp.TokenStores, GuardChainFlags | TimeStampTimeFlag, TimeStamping, other);
            walk.Undeciding(plain | then | first | second);
        }
        else
        {
            walk.Undeciding(plain | then);
            walk.Undeciding(chain(stamp.Signer, stamp.TokenStores, GuardChainFlags, TimeStamping, null));
        }
    }

    /// <summary>
    /// The one time stamp of a signer that Windows checks and decides on: its first PKCS #9 countersignature, or else
    /// its first RFC 3161 token. Q-6: with both, a token that fails is not reported and its signer is not chained, also
    /// when it comes first in the encoded order, and a countersignature that fails is reported although a valid token
    /// follows.
    /// </summary>
    internal static (string Oid, byte[] Value)? Stamp(List<(string Oid, byte[] Value)> attributes)
    {
        foreach (var attribute in attributes) if (attribute.Oid == CounterSignature) return attribute;
        foreach (var attribute in attributes) if (attribute.Oid == TimeStampToken) return attribute;
        return null;
    }

    internal enum StampKind { None, Countersignature, Token }

    /// <summary>A time stamp as the guard reads it: its kind, whether it verifies, its time, its signer's certificate and
    /// the stores of its signer's chains; disposing releases the certificate, the stores and the token.</summary>
    private sealed class StampFacts : IDisposable
    {
        private SignedMessage? _token;
        private StoreCollection? _tokenStores, _storesThen;
        private bool _signerElsewhere;

        internal StampKind Kind { get; private set; }
        internal byte[]? Value { get; private set; }
        internal bool Verifies { get; private set; }
        internal DateTime? Time { get; private set; }

        /// <summary>A token's: the code with which its verification fails (Windows reports the same), or
        /// ERROR_INVALID_PARAMETER for a token attribute with two tokens.</summary>
        internal int? Error { get; private set; }

        /// <summary>The token attribute holds two tokens: Windows verifies neither and answers ERROR_INVALID_PARAMETER,
        /// raw (the guard review's G-03 observations).</summary>
        internal bool TwoTokens { get; private set; }

        /// <summary>The signer has two attributes of this stamp's kind, which was not observed, or the stamp's
        /// verification failed in a way whose outcome is not known: Windows may take this stamp or not, so the signer's
        /// chain is also built at the current time, deciding nothing.</summary>
        internal bool Ambiguous { get; private set; }

        /// <summary>A countersignature whose verification failed with a code that says neither that it verifies nor that
        /// it does not (<see cref="Verification.Unknown"/>): the chains of both outcomes are built.</summary>
        internal bool VerificationUnknown { get; private set; }

        /// <summary>
        /// A token whose signer is in neither the token nor the message but in another verified token, where Windows'
        /// verification of the token might find it: whether this token verifies for Windows, and which chains it builds,
        /// is not known. So is a token on a later SignerInfo whose check against that SignerInfo's own signature comes
        /// out otherwise than against the first's, which Windows 26100 takes (V2-12 of the guard verification record). (A signer store is not searched: trust sandbox run 10 found Windows answering
        /// <c>CRYPT_E_NOT_FOUND</c> for a token whose signer only Root, CA or the user's My held, also after a signer's
        /// lookup had missed the message.)
        /// </summary>
        internal bool Unsettled { get; private set; }

        /// <summary>Whether the token's certificates went into the chain stores (a token Windows verifies).</summary>
        internal bool InChainStores { get; private set; }

        internal nint Signer { get; private set; }

        /// <summary>A token's: the message's certificates and the token's, as Windows' verification of it sees them.</summary>
        internal nint TokenStores => _tokenStores?.Handle ?? 0;

        /// <summary>A token's, when the chain stores held more than the message's when Windows verified it: those and the
        /// token's, the other candidate store of the token signer's first chain; 0 otherwise.</summary>
        internal nint StoresThen => _storesThen?.Handle ?? 0;

        internal bool HasToken => _token is not null;

        /// <summary>The certificates of a token the step has not taken (one that did not verify, or one Windows does not
        /// look at); 0 for none.</summary>
        internal nint TokenBag => _token?.Store ?? 0;

        internal static StampFacts Of(SignatureStep step, uint index, (string Oid, byte[] Value)? attribute, bool windows) =>
            attribute switch
            {
                (CounterSignature, var value) => Countersignature(step, index, value, windows),
                (TimeStampToken, var value) => Token(step, index, value, windows),
                _ => new StampFacts(),
            };

        /// <summary>A PKCS #9 countersignature. Windows looks for its signer as for a signer: in the message, then, adding
        /// them to the chain stores, in the signer stores (trust sandbox run 4: a countersigner missing from the message put
        /// them into the signer's chain). One Windows does not look at (<paramref name="windows"/> false) changes no
        /// store.</summary>
        private static StampFacts Countersignature(SignatureStep step, uint index, byte[] value, bool windows)
        {
            var facts = new StampFacts
            {
                Kind = StampKind.Countersignature, Value = value,
                Ambiguous = step.Message.StampShape(index, CounterSignature).Attributes > 1,
            };
            try
            {
                nint? found = SignedMessage.CounterSigner(value, windows ? step.Message.Store : step.Everything);
                if (found == 0 && windows)
                {
                    step.AddSignerStores();
                    found = SignedMessage.CounterSigner(value, step.Stores);
                }
                facts.Signer = found ?? 0;
                var verification = facts.Signer == 0 ? Verification.Fails : step.Message.CountersignatureVerifies(index, value, facts.Signer);
                // An outcome that is not known (R-04 of the focused verification): the chains of both outcomes are built,
                // as for a signer with two stamp attributes, and the answer is not known.
                facts.VerificationUnknown = verification == Verification.Unknown;
                facts.Verifies = verification != Verification.Fails;
                facts.Ambiguous |= facts.VerificationUnknown;
                facts.Time = facts.Verifies ? SignedMessage.SigningTimeOf(value) : null;
                return facts;
            }
            catch
            {
                facts.Dispose();
                throw;
            }
        }

        /// <summary>An RFC 3161 token: verified with the message's certificates; its signer looked up in the token and the
        /// message.</summary>
        private static StampFacts Token(SignatureStep step, uint index, byte[] value, bool windows)
        {
            var message = step.Message;
            var (attributes, values) = message.StampShape(index, TimeStampToken);
            var (error, time) = values > 1 ? (InvalidParameter, null) : message.TokenVerification(value, 0);
            // Windows (build 26100) checked every token against the first SignerInfo's signature (GN-2), which another
            // build may not do (V2-12 of the guard verification record): for a token on a later SignerInfo whose check
            // against its own SignerInfo's signature comes out otherwise, the chains Windows builds are not known.
            bool buildDependent = values <= 1 && index != 0 && message.TokenVerification(value, index) != (error, time);
            var facts = new StampFacts
            {
                Kind = StampKind.Token, Value = value, Verifies = error is null, Time = time, Error = error,
                TwoTokens = values > 1, Ambiguous = attributes > 1, Unsettled = buildDependent,
            };
            try
            {
                facts._token = SignedMessage.Decode(value); // null: Windows cannot read it either and builds no chain
                if (facts._token is not { } token || token.SignerCount() == 0) return facts;
                facts._tokenStores = new StoreCollection(message.Store, token.Store);
                facts.Signer = token.Signer(facts._tokenStores.Handle, 0);
                if (!windows) return facts;
                var then = step.ChainStoresNow;
                if (then.Count > 1) facts._storesThen = new StoreCollection([.. then, token.Store]);
                facts._signerElsewhere = facts.Signer == 0 && !facts.Verifies && !facts.TwoTokens;
                return facts;
            }
            catch
            {
                facts.Dispose();
                throw;
            }
        }

        /// <summary>After the signature step: a token whose signer was not found is unsettled when another verified token
        /// holds it.</summary>
        internal void Settle(SignatureStep step)
        {
            if (!_signerElsewhere || _token is not { } token) return;
            Unsettled |= step.TokenStores.Any(store => token.Holds(store, 0));
        }

        /// <summary>The verified token, whose certificates the signature step keeps among the chain stores.</summary>
        internal SignedMessage TakeToken()
        {
            var token = _token ?? throw new InvalidOperationException("No token.");
            _token = null;
            InChainStores = true;
            return token;
        }

        public void Dispose()
        {
            if (Signer != 0) CertFreeCertificateContext(Signer);
            Signer = 0;
            _storesThen?.Dispose();
            _tokenStores?.Dispose();
            _token?.Dispose();
        }
    }

    /// <summary>
    /// The error Windows reports before any chain error, found without building a chain; null when there is none. In
    /// Windows' order, as the Q-6 host matrix and sandbox showed it: a message without certificates has no signature
    /// (also when a signer's certificate is in a signer store); then the digest of <paramref name="digest"/>; then, signer
    /// by signer, a signature that does not verify (<c>TRUST_E_NOSIGNATURE</c>) and a time stamp (<see cref="Stamp"/>)
    /// that does not: a PKCS #9 countersignature (<c>TRUST_E_COUNTER_SIGNER</c>) or an RFC 3161 token (the code of its
    /// verification); and last, a signer whose certificate is in neither the message nor a signer store
    /// (<c>TRUST_E_NO_SIGNER_CERT</c>). Before a signer's time stamp is verified, a token attribute with two tokens gives
    /// Windows' <c>ERROR_INVALID_PARAMETER</c> (0x57). A signer found only among an earlier signer's token certificates,
    /// two attributes of its stamp's kind, or an unsettled token make the answer unknown from there on:
    /// <see cref="SignatureTrustAnswer.RootNotAdded"/>.
    /// </summary>
    private static int? SignatureAnswer(SignatureStep step, Func<SignedMessage, int?>? digest)
    {
        var message = step.Message;
        if (message.CertificateCount() == 0) return NoSignature;
        if (digest?.Invoke(message) is int digestError) return digestError;
        bool missing = false;
        foreach (var signer in step.Signers)
        {
            if (signer.Certificate == 0)
            {
                missing = true;
                continue;
            }
            if (signer.Origin == SignerOrigin.Tokens) return SignatureTrustAnswer.RootNotAdded;
            switch (message.SignatureVerifies(signer.Index, signer.Certificate))
            {
                case Verification.Fails: return NoSignature;
                case Verification.Unknown: return SignatureTrustAnswer.RootNotAdded;
            }
            var stamp = signer.Stamp;
            if (stamp.TwoTokens) return InvalidParameter;
            if (stamp.Ambiguous || stamp.Unsettled) return SignatureTrustAnswer.RootNotAdded;
            // A countersignature that does not verify, also one whose content the decoder refuses (cs-data, host parity
            // for V2-13 of the guard verification record), is Windows' TRUST_E_COUNTER_SIGNER; a token failure other than
            // the observed ones is not known.
            if (stamp.Kind == StampKind.Countersignature && !stamp.Verifies) return CounterSignerError;
            if (stamp.Kind == StampKind.Token && stamp.Error is int error)
                return IsObservedTokenFailure(error) ? error : SignatureTrustAnswer.RootNotAdded;
        }
        return missing ? NoSignerCertificate : null;
    }

    /// <summary>
    /// The error Windows reports for the file's content against the digest its signature carries, by the subject's
    /// interface package (<c>CryptSIPVerifyIndirectData</c>, which computes the digest as <c>WinVerifyTrust</c> does and
    /// builds no chain): none when it matches, <c>TRUST_E_BAD_DIGEST</c> when it fails with that code, and
    /// <c>TRUST_E_NOSIGNATURE</c> for signed content that does not decode as Authenticode's indirect data (Q-6 host
    /// parity). Any other outcome, a failure without a code among them (V2-13 of the guard verification record), is not
    /// known: <see cref="SignatureTrustAnswer.RootNotAdded"/>. A decoding failure other than a format refusal ends the
    /// check.
    /// </summary>
    private static int? DigestError(SignedMessage message, string path, SafeFileHandle file, Guid subject)
    {
        byte[]? content = message.Content();
        if (content is null) return SignatureTrustAnswer.RootNotAdded;
        void* indirect = null;
        uint size = 0;
        fixed (byte* bytes = content)
            if (!CryptDecodeObjectEx(Encoding, (byte*)2003 /* SPC_INDIRECT_DATA_CONTENT_STRUCT */, bytes, (uint)content.Length,
                    0x8000 /* CRYPT_DECODE_ALLOC_FLAG */, null, &indirect, &size))
            {
                int error = Marshal.GetLastPInvokeError();
                return IsFormatRefusal(error) ? NoSignature : throw new Win32Exception(error);
            }
        try
        {
            fixed (char* name = path)
            {
                var info = new SipSubjectInfo
                {
                    Size = (uint)sizeof(SipSubjectInfo), SubjectType = &subject, File = file.DangerousGetHandle(),
                    FileName = name, DigestAlgorithm = ((SipIndirectData*)indirect)->DigestAlgorithm, EncodingType = Encoding,
                };
                if (!Injected("digest") && CryptSIPVerifyIndirectData(&info, indirect)) return null;
                return DigestFailure(Marshal.GetLastPInvokeError());
            }
        }
        finally { LocalFree((nint)indirect); }
    }

    /// <summary>The answer for a digest check that failed with <paramref name="error"/>: <c>TRUST_E_BAD_DIGEST</c>, the code
    /// Windows reports, where the subject interface package gave it; otherwise not known.</summary>
    internal static int DigestFailure(int error) => error == BadDigest ? BadDigest : SignatureTrustAnswer.RootNotAdded;

    /// <summary>The native chain call: <c>CertGetCertificateChain</c> with <paramref name="flags"/> and
    /// <see cref="LowerQualityFlag"/>; the selected chain's error status, with <see cref="OtherChainNeedsRoot"/> when a
    /// lower-quality chain needs a root that is not installed.</summary>
    private static uint ChainStatus(nint certificate, nint store, uint flags, string usage, DateTime? time)
    {
        nint oid = usage.Length == 0 ? 0 : Marshal.StringToCoTaskMemAnsi(usage);
        try
        {
            // No usage: the chain is built without a requested usage, as Windows builds a token signer's first chain.
            var parameters = new ChainParameters
            {
                Size = (uint)sizeof(ChainParameters),
                RequestedUsage = new()
                {
                    Type = 0 /* USAGE_MATCH_TYPE_AND */,
                    Usage = oid == 0 ? default : new() { Count = 1, Identifiers = (nint)(&oid) },
                },
            };
            long fileTime = time is DateTime at ? at.ToFileTimeUtc() : 0;
            nint context;
            if (!CertGetCertificateChain(0, certificate, time is null ? null : &fileTime, store, &parameters, flags | LowerQualityFlag,
                    null, &context))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            try
            {
                var chain = (ChainContext*)context;
                uint status = chain->ErrorStatus;
                for (uint i = 0; i < chain->LowerQualityCount; i++)
                    if ((chain->LowerQuality[i]->ErrorStatus & RootBits) != 0) return status | OtherChainNeedsRoot;
                return status;
            }
            finally { CertFreeCertificateChain(context); }
        }
        finally { if (oid != 0) Marshal.FreeCoTaskMem(oid); }
    }

    /// <summary>A decoded signed message with the store of its certificates; disposing releases both.</summary>
    private sealed class SignedMessage : IDisposable
    {
        private readonly nint _message;

        private SignedMessage(nint message, nint store) { _message = message; Store = store; }

        internal nint Store { get; }

        /// <summary>
        /// The signed message of a cabinet (by its subject interface package) or of a catalog file; null when the file
        /// carries none that can be decoded, which Windows' own call then reports without building a chain (it decodes
        /// the message the same way). Any other failure, such as a lack of memory, ends the check unfinished rather than
        /// asking Windows without the guard.
        /// </summary>
        internal static SignedMessage? Open(string path)
        {
            nint store = 0, message = 0;
            uint encoding, contentType, formatType;
            fixed (char* name = path)
                if (!CryptQueryObject(1 /* CERT_QUERY_OBJECT_FILE */, name, 0x500 /* PKCS7_SIGNED | PKCS7_SIGNED_EMBED */,
                        2 /* CERT_QUERY_FORMAT_FLAG_BINARY */, 0, &encoding, &contentType, &formatType, &store, &message, null))
                {
                    int error = Marshal.GetLastPInvokeError();
                    return IsFormatRefusal(error) ? null : throw new Win32Exception(error);
                }
            return new SignedMessage(message, store);
        }

        /// <summary>A signed message held in an attribute value, such as an RFC 3161 time-stamp token; null when its
        /// content is refused (<see cref="FormatRefusals"/>) or is a ContentInfo of another type than signed data, whose
        /// signed-message parameters cannot be read (V2-06 of the guard verification record; Windows reads no signature
        /// from it either). Any other failure ends the check (G-05).</summary>
        internal static SignedMessage? Decode(ReadOnlySpan<byte> encoded)
        {
            nint message = CryptMsgOpenToDecode(Encoding, 0, 0, 0, null, null);
            if (message == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
            fixed (byte* bytes = encoded)
                if (!CryptMsgUpdate(message, bytes, (uint)encoded.Length, true))
                {
                    int error = Marshal.GetLastPInvokeError();
                    CryptMsgClose(message);
                    return IsFormatRefusal(error) ? null : throw new Win32Exception(error);
                }
            uint type = 0, size = sizeof(uint);
            if (!CryptMsgGetParam(message, 1 /* CMSG_TYPE_PARAM */, 0, &type, &size))
            {
                int error = Marshal.GetLastPInvokeError();
                CryptMsgClose(message);
                throw new Win32Exception(error);
            }
            if (type != 2 /* CMSG_SIGNED */)
            {
                CryptMsgClose(message);
                return null;
            }
            nint store = CertOpenStore(1 /* CERT_STORE_PROV_MSG */, Encoding, 0, 0, (void*)message);
            if (store == 0)
            {
                int error = Marshal.GetLastPInvokeError();
                CryptMsgClose(message);
                throw new Win32Exception(error);
            }
            return new SignedMessage(message, store);
        }

        /// <summary>How many SignerInfos the message has.</summary>
        internal uint SignerCount() => Count(5 /* CMSG_SIGNER_COUNT_PARAM */);

        /// <summary>How many certificates the message carries.</summary>
        internal uint CertificateCount() => Count(11 /* CMSG_CERT_COUNT_PARAM */);

        private uint Count(uint kind)
        {
            uint count = 0, size = sizeof(uint);
            if (!CryptMsgGetParam(_message, kind, 0, &count, &size)) throw new Win32Exception(Marshal.GetLastPInvokeError());
            return count;
        }

        /// <summary>The certificate of the SignerInfo at <paramref name="index"/>, looked up in <paramref name="store"/>,
        /// or 0 when the store lacks it. Any other failure ends the check (fail closed).</summary>
        internal nint Signer(nint store, uint index)
        {
            void* info = Parameter(7 /* CMSG_SIGNER_CERT_INFO_PARAM */, index, out _);
            if (info is null) throw new Win32Exception(Marshal.GetLastPInvokeError());
            try { return Lookup(store, info); }
            finally { NativeMemory.Free(info); }
        }

        /// <summary>Whether <paramref name="store"/> holds the certificate of the SignerInfo at <paramref name="index"/>.</summary>
        internal bool Holds(nint store, uint index)
        {
            nint found = Signer(store, index);
            if (found == 0) return false;
            CertFreeCertificateContext(found);
            return true;
        }

        /// <summary>A countersignature decoded as CMSG_SIGNER_INFO (free with <c>LocalFree</c>); null when its content is
        /// refused, so that Windows reads it no better and builds no chain for it. Any other failure ends the check.</summary>
        private static SignerInfoHead* DecodeSignerInfo(ReadOnlySpan<byte> encodedSignerInfo)
        {
            void* decoded = null;
            uint size = 0;
            fixed (byte* bytes = encodedSignerInfo)
                if (!CryptDecodeObjectEx(Encoding, (byte*)500 /* PKCS7_SIGNER_INFO */, bytes, (uint)encodedSignerInfo.Length,
                        0x8000 /* CRYPT_DECODE_ALLOC_FLAG */, null, &decoded, &size))
                {
                    int error = Marshal.GetLastPInvokeError();
                    return IsFormatRefusal(error) ? null : throw new Win32Exception(error);
                }
            return (SignerInfoHead*)decoded;
        }

        /// <summary>The certificate of a PKCS #9 countersigner, looked up in <paramref name="store"/>, or 0; null when the
        /// countersignature's content is refused, so that Windows looks up no certificate for it.</summary>
        internal static nint? CounterSigner(ReadOnlySpan<byte> encodedSignerInfo, nint store)
        {
            var signer = DecodeSignerInfo(encodedSignerInfo);
            if (signer is null) return null;
            try
            {
                var certificate = new CertInfo { SerialNumber = signer->SerialNumber, Issuer = signer->Issuer };
                return Lookup(store, &certificate);
            }
            finally { LocalFree((nint)signer); }
        }

        /// <summary>The signing time (UTC) of the PKCS #9 countersignature <paramref name="encodedSignerInfo"/>, from its
        /// signed attributes; null when it has none.</summary>
        internal static DateTime? SigningTimeOf(ReadOnlySpan<byte> encodedSignerInfo)
        {
            var signer = DecodeSignerInfo(encodedSignerInfo);
            if (signer is null) return null;
            try
            {
                var attributes = signer->AuthenticatedAttributes;
                for (uint i = 0; i < attributes.Count; i++)
                {
                    Attribute* attribute = attributes.Items + i;
                    if (Marshal.PtrToStringAnsi((nint)attribute->ObjectId) != SigningTime || attribute->ValueCount == 0) continue;
                    long fileTime = 0;
                    uint size = sizeof(long);
                    if (!CryptDecodeObjectEx(Encoding, (byte*)17 /* PKCS_UTC_TIME */, attribute->Values[0].Data,
                            attribute->Values[0].Size, 0, null, &fileTime, &size))
                    {
                        int error = Marshal.GetLastPInvokeError();
                        return IsFormatRefusal(error) ? null : throw new Win32Exception(error);
                    }
                    return DateTime.FromFileTimeUtc(fileTime);
                }
                return null;
            }
            finally { LocalFree((nint)signer); }
        }

        private static nint Lookup(nint store, void* certificateInfo)
        {
            nint found = CertGetSubjectCertificateFromStore(store, Encoding, certificateInfo);
            if (found != 0) return found;
            int error = Marshal.GetLastPInvokeError();
            return error == unchecked((int)0x80092004) /* CRYPT_E_NOT_FOUND */ ? 0 : throw new Win32Exception(error);
        }

        /// <summary>The unsigned attributes of the SignerInfo at <paramref name="index"/>: each value with its OID, in
        /// their encoded order.</summary>
        internal List<(string Oid, byte[] Value)> UnsignedAttributes(uint index)
        {
            var list = new List<(string Oid, byte[] Value)>();
            void* data = Parameter(10 /* CMSG_SIGNER_UNAUTH_ATTR_PARAM */, index, out _);
            if (data is null)
            {
                int error = Marshal.GetLastPInvokeError();
                // None is CRYPT_E_ATTRIBUTES_MISSING; any other failure ends the check (fail closed).
                return error == unchecked((int)0x8009100F) ? list : throw new Win32Exception(error);
            }
            try
            {
                var attributes = (Attributes*)data;
                for (uint i = 0; i < attributes->Count; i++)
                {
                    Attribute* attribute = attributes->Items + i;
                    string oid = Marshal.PtrToStringAnsi((nint)attribute->ObjectId) ?? string.Empty;
                    for (uint v = 0; v < attribute->ValueCount; v++)
                        list.Add((oid, new ReadOnlySpan<byte>(attribute->Values[v].Data, (int)attribute->Values[v].Size).ToArray()));
                }
            }
            finally { NativeMemory.Free(data); }
            return list;
        }

        /// <summary>How many unsigned attributes of the SignerInfo at <paramref name="index"/> have the OID
        /// <paramref name="oid"/>, and how many values the first of them has.</summary>
        internal (int Attributes, int Values) StampShape(uint index, string oid)
        {
            void* data = Parameter(10 /* CMSG_SIGNER_UNAUTH_ATTR_PARAM */, index, out _);
            if (data is null)
            {
                int error = Marshal.GetLastPInvokeError();
                return error == unchecked((int)0x8009100F) ? (0, 0) : throw new Win32Exception(error);
            }
            try
            {
                var attributes = (Attributes*)data;
                int count = 0, values = 0;
                for (uint i = 0; i < attributes->Count; i++)
                {
                    Attribute* attribute = attributes->Items + i;
                    if (Marshal.PtrToStringAnsi((nint)attribute->ObjectId) != oid) continue;
                    if (count++ == 0) values = (int)attribute->ValueCount;
                }
                return (count, values);
            }
            finally { NativeMemory.Free(data); }
        }

        /// <summary>The message's inner content: for Authenticode, the encoded indirect data with the signed digest.</summary>
        internal byte[]? Content() => Bytes(2 /* CMSG_CONTENT_PARAM */, 0);

        /// <summary>Whether the signature of the SignerInfo at <paramref name="index"/> verifies with
        /// <paramref name="certificate"/>'s key (<c>CMSG_CTRL_VERIFY_SIGNATURE_EX</c>, which builds no chain); a failure
        /// that is no answer about the signature throws (<see cref="Verified"/>).</summary>
        internal Verification SignatureVerifies(uint index, nint certificate)
        {
            var parameters = new VerifySignatureParameters
            {
                Size = (uint)sizeof(VerifySignatureParameters), SignerIndex = index,
                SignerType = 2 /* CMSG_VERIFY_SIGNER_CERT */, Signer = certificate,
            };
            return Verified(!Injected("signature") && CryptMsgControl(_message, 0, 19 /* CMSG_CTRL_VERIFY_SIGNATURE_EX */, &parameters));
        }

        /// <summary>Whether the PKCS #9 countersignature <paramref name="value"/> of the SignerInfo at
        /// <paramref name="index"/> verifies with <paramref name="certificate"/>, its signer's
        /// (<c>CryptMsgVerifyCountersignatureEncodedEx</c>); a failure that is no answer about it throws
        /// (<see cref="Verified"/>).</summary>
        internal Verification CountersignatureVerifies(uint index, byte[] value, nint certificate)
        {
            byte[] signer = Bytes(28 /* CMSG_ENCODED_SIGNER */, index) ?? throw new Win32Exception(Marshal.GetLastPInvokeError());
            fixed (byte* signerBytes = signer)
            fixed (byte* counterBytes = value)
                return Verified(!Injected("countersignature") && CryptMsgVerifyCountersignatureEncodedEx(0, Encoding, signerBytes,
                    (uint)signer.Length, counterBytes, (uint)value.Length, 2 /* CMSG_VERIFY_SIGNER_CERT */, (void*)certificate, 0, null));
        }

        /// <summary>
        /// The verification of the RFC 3161 token <paramref name="value"/> (<c>CryptVerifyTimeStampSignature</c>, which
        /// builds no chain, with the message's certificates) over the signature value of the SignerInfo at
        /// <paramref name="over"/>: the first SignerInfo's, whichever SignerInfo carries the token, as Windows 26100 checks
        /// it (Q-6 host parity: a token on the SignerInfo encoded second, over that SignerInfo's own signature, gave
        /// <c>NTE_BAD_HASH</c>), or the token's own SignerInfo's (V2-12): the code with which it fails (Windows
        /// reports the same codes: a malformed TSTInfo, a bad signature, a wrong imprint, a certificate in neither the
        /// token nor the message), or the token's time (UTC) when it verifies. A lack of memory ends the check
        /// (<see cref="ResourceFailures"/>).
        /// </summary>
        internal (int? Error, DateTime? Time) TokenVerification(byte[] value, uint over)
        {
            byte[] signature = Bytes(27 /* CMSG_ENCRYPTED_DIGEST */, over) ?? throw new Win32Exception(Marshal.GetLastPInvokeError());
            TimeStampContext* context = null;
            nint stamper = 0, store = 0;
            fixed (byte* tokenBytes = value)
            fixed (byte* signed = signature)
            {
                if (Injected("token") || !CryptVerifyTimeStampSignature(tokenBytes, (uint)value.Length, signed,
                        (uint)signature.Length, Store, (void**)&context, &stamper, &store))
                {
                    int error = Marshal.GetLastPInvokeError();
                    return ResourceFailures.Contains(error) ? throw new Win32Exception(error) : (error, null);
                }
            }
            try
            {
                if (context is null || context->TimeStamp is null) throw new Win32Exception(unchecked((int)0x80004005));
                return (null, DateTime.FromFileTimeUtc(context->TimeStamp->Time));
            }
            finally
            {
                if (context is not null) CryptMemFree(context);
                if (stamper != 0) CertFreeCertificateContext(stamper);
                if (store != 0) CertCloseStore(store, 0);
            }
        }

        private byte[]? Bytes(uint kind, uint index)
        {
            void* data = Parameter(kind, index, out uint size);
            if (data is null) return null;
            try { return new ReadOnlySpan<byte>(data, (int)size).ToArray(); }
            finally { NativeMemory.Free(data); }
        }

        /// <summary>A message parameter in native memory, which does not move: the structures Windows writes there point
        /// into the same block. The caller frees it with <see cref="NativeMemory.Free"/>; null when the message has none.</summary>
        private void* Parameter(uint kind, uint index, out uint size)
        {
            uint needed = 0;
            size = 0;
            if (!CryptMsgGetParam(_message, kind, index, null, &needed) || needed == 0) return null;
            void* data = NativeMemory.Alloc(needed);
            if (!CryptMsgGetParam(_message, kind, index, data, &needed))
            {
                NativeMemory.Free(data);
                return null;
            }
            size = needed;
            return data;
        }

        public void Dispose()
        {
            CryptMsgClose(_message);
            CertCloseStore(Store, 0);
        }
    }

    /// <summary>A collection store over other stores, for lookups and chains that see the certificates of each.</summary>
    private sealed class StoreCollection : IDisposable
    {
        internal StoreCollection(params nint[] stores)
        {
            Handle = CertOpenStore(11 /* CERT_STORE_PROV_COLLECTION */, 0, 0, 0, null);
            if (Handle == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
            foreach (nint store in stores)
                if (!CertAddStoreToCollection(Handle, store, 0, 0))
                {
                    int error = Marshal.GetLastPInvokeError();
                    CertCloseStore(Handle, 0);
                    throw new Win32Exception(error);
                }
        }

        internal nint Handle { get; }

        public void Dispose() => CertCloseStore(Handle, 0);
    }

    /// <summary>Where a signer's certificate was found: in the message, in the signer stores, or only among the
    /// certificates of an earlier signer's verified token (G-02: not seen whether Windows looks there).</summary>
    internal enum SignerOrigin { None, Message, Stores, Tokens }

    /// <summary>A SignerInfo after Windows' signature step: its index, its certificate (0 when none was found) and where
    /// that was found, its time stamp, and its other countersignatures and tokens; disposing releases them.</summary>
    private sealed class SignerFacts(uint index, nint certificate, SignerOrigin origin) : IDisposable
    {
        internal uint Index => index;
        internal nint Certificate { get; private set; } = certificate;
        internal SignerOrigin Origin => origin;
        internal StampFacts Stamp { get; set; } = new();
        internal List<StampFacts> Others { get; } = [];

        public void Dispose()
        {
            if (Certificate != 0) CertFreeCertificateContext(Certificate);
            Certificate = 0;
            Stamp.Dispose();
            foreach (var other in Others) other.Dispose();
        }
    }

    /// <summary>
    /// Windows' signature step for a message, which comes before any chain it builds for it (trust sandbox run 4: a
    /// second signer missing from the message put the signer stores into the first signer's chain). Signer by signer: the
    /// signer's certificate, looked up in the message, then in <see cref="SignerStores"/> of the current user (opened
    /// read-only), then among the verified tokens of the signers before it; and its time stamp (<see cref="Stamp"/>). The
    /// first lookup of a signer or countersigner that misses the message adds the signer stores, and each token that
    /// verifies adds its certificates, to the chain stores: the additional store of every chain Windows then builds for
    /// the message, in that order (the CAPI2 listings: the message's certificates, then Root's). Disposing releases the
    /// certificates, tokens and stores.
    /// </summary>
    private sealed class SignatureStep : IDisposable
    {
        private readonly List<nint> _opened;
        private readonly StoreCollection _stores, _everything;
        private readonly List<nint> _chainStores;
        private readonly List<SignedMessage> _tokens = [];
        private readonly List<SignerFacts> _signers = [];
        private readonly List<byte[]> _nestedValues = [];

        private SignatureStep(SignedMessage message, List<nint> opened, StoreCollection stores, StoreCollection everything,
            IReadOnlyList<nint> outer)
        {
            Message = message;
            _opened = opened;
            _stores = stores;
            _everything = everything;
            _chainStores = [.. outer, message.Store];
        }

        /// <summary>The values of the nested-signature attributes of the SignerInfos, in their order, as encoded: decoded
        /// only when walked (<see cref="WalkNested"/>; V2-06 of the guard verification record), so that a value that cannot
        /// be decoded ends only a check that walks it, where Windows reads it too.</summary>
        internal IReadOnlyList<byte[]> NestedValues => _nestedValues;

        internal SignedMessage Message { get; }

        /// <summary>The signer stores.</summary>
        internal nint Stores => _stores.Handle;

        /// <summary>The message's certificates and the signer stores'.</summary>
        internal nint Everything => _everything.Handle;

        /// <summary>The stores of the tokens that verified so far.</summary>
        internal IEnumerable<nint> TokenStores => _tokens.Select(token => token.Store);

        /// <summary>The chain stores so far.</summary>
        internal IReadOnlyList<nint> ChainStoresNow => [.. _chainStores];

        /// <summary>The certificate bags of the message and of every token read (<see cref="BagChains"/>).</summary>
        internal IEnumerable<nint> Bags
        {
            get
            {
                yield return Message.Store;
                foreach (var token in _tokens) yield return token.Store;
                foreach (var signer in _signers)
                    foreach (var stamp in signer.Others.Prepend(signer.Stamp))
                        if (stamp.TokenBag != 0) yield return stamp.TokenBag;
            }
        }

        /// <summary>Whether a lookup missed the message, so that the signer stores are among the chain stores.</summary>
        internal bool SignerStoresAdded { get; private set; }

        internal IReadOnlyList<SignerFacts> Signers => _signers;

        /// <summary>Whether a token's verification depends on where Windows looks for its signer
        /// (<see cref="StampFacts.Unsettled"/>).</summary>
        internal bool Unsettled => _signers.Any(signer => signer.Stamp.Unsettled);

        /// <summary>The step for <paramref name="message"/>, with the user's signer stores, or with
        /// <paramref name="signerStores"/> in their place (tests); a nested message's chain stores begin with
        /// <paramref name="outer"/>, those of the message it is nested in.</summary>
        internal static SignatureStep Walk(SignedMessage message, IReadOnlyList<nint>? signerStores, IReadOnlyList<nint> outer)
        {
            var opened = new List<nint>();
            StoreCollection? stores = null;
            SignatureStep step;
            try
            {
                if (signerStores is null)
                    foreach (string name in SignerStores)
                    {
                        nint store;
                        fixed (char* text = name)
                            store = CertOpenStore(10 /* CERT_STORE_PROV_SYSTEM_W */, 0, 0,
                                0x10000 /* CERT_SYSTEM_STORE_CURRENT_USER */ | 0x8000 /* CERT_STORE_READONLY_FLAG */, text);
                        if (store == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
                        opened.Add(store);
                    }
                nint[] siblings = signerStores is null ? [.. opened] : [.. signerStores];
                stores = new StoreCollection(siblings);
                step = new SignatureStep(message, opened, stores, new StoreCollection([message.Store, .. siblings]), outer);
            }
            catch
            {
                stores?.Dispose();
                foreach (nint store in opened) CertCloseStore(store, 0);
                throw;
            }
            try
            {
                step.Run();
                return step;
            }
            catch
            {
                step.Dispose();
                throw;
            }
        }

        private void Run()
        {
            uint count = Message.SignerCount();
            for (uint index = 0; index < count; index++)
            {
                var (certificate, origin) = Find(index);
                var signer = new SignerFacts(index, certificate, origin);
                _signers.Add(signer);
                var attributes = Message.UnsignedAttributes(index);
                foreach (var (oid, value) in attributes)
                    if (oid == NestedSignature) _nestedValues.Add(value);
                if (certificate == 0) continue;
                var stamp = CabinetTrust.Stamp(attributes);
                signer.Stamp = StampFacts.Of(this, index, stamp, windows: true);
                foreach (var other in attributes)
                    if ((other.Oid is CounterSignature or TimeStampToken) && !ReferenceEquals(other.Value, stamp?.Value))
                        signer.Others.Add(StampFacts.Of(this, index, other, windows: false));
                if (signer.Stamp is { Kind: StampKind.Token, Verifies: true, HasToken: true })
                {
                    var token = signer.Stamp.TakeToken();
                    _tokens.Add(token);
                    _chainStores.Add(token.Store);
                }
            }
            foreach (var signer in _signers) signer.Stamp.Settle(this);
        }

        /// <summary>The certificate of the SignerInfo at <paramref name="index"/> and where it was found.</summary>
        private (nint Certificate, SignerOrigin Origin) Find(uint index)
        {
            nint found = Message.Signer(Message.Store, index);
            if (found != 0) return (found, SignerOrigin.Message);
            AddSignerStores();
            found = Message.Signer(_stores.Handle, index);
            if (found != 0) return (found, SignerOrigin.Stores);
            foreach (var token in _tokens)
            {
                found = Message.Signer(token.Store, index);
                if (found != 0) return (found, SignerOrigin.Tokens);
            }
            return (0, SignerOrigin.None);
        }

        /// <summary>A lookup missed the message: the signer stores join the chain stores (once).</summary>
        internal void AddSignerStores()
        {
            if (SignerStoresAdded) return;
            SignerStoresAdded = true;
            _chainStores.Add(_stores.Handle);
        }

        /// <summary>The chain stores, as one store.</summary>
        internal StoreCollection ChainStores() => new([.. _chainStores]);

        public void Dispose()
        {
            foreach (var signer in _signers) signer.Dispose();
            foreach (var token in _tokens) token.Dispose();
            _everything.Dispose();
            _stores.Dispose();
            foreach (nint store in _opened) CertCloseStore(store, 0);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob
    {
        public uint Size;
        public byte* Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AlgorithmId
    {
        public byte* ObjectId;
        public Blob Parameters;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitBlob
    {
        public uint Size;
        public byte* Data;
        public uint UnusedBits;
    }

    /// <summary>CERT_INFO; the guard fills only the issuer and serial number, which identify a signer.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct CertInfo
    {
        public uint Version;
        public Blob SerialNumber;
        public AlgorithmId SignatureAlgorithm;
        public Blob Issuer;
        public long NotBefore, NotAfter;
        public Blob Subject;
        public AlgorithmId PublicKeyAlgorithm;
        public BitBlob PublicKey;
        public BitBlob IssuerUniqueId, SubjectUniqueId;
        public uint ExtensionCount;
        public void* Extensions;
    }

    /// <summary>CMSG_SIGNER_INFO up to its signed (authenticated) attributes.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct SignerInfoHead
    {
        public uint Version;
        public Blob Issuer;
        public Blob SerialNumber;
        public AlgorithmId HashAlgorithm;
        public AlgorithmId HashEncryptionAlgorithm;
        public Blob EncryptedHash;
        public Attributes AuthenticatedAttributes;
    }

    /// <summary>CRYPT_TIMESTAMP_INFO up to its time (<c>ftTime</c>, at offset 72 on 64-bit Windows).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct TimeStampInfo
    {
        public uint Version;
        public nint PolicyId;
        public AlgorithmId HashAlgorithm;
        public Blob HashedMessage;
        public Blob SerialNumber;
        public long Time;
    }

    /// <summary>CRYPT_TIMESTAMP_CONTEXT.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct TimeStampContext
    {
        public uint EncodedSize;
        public byte* Encoded;
        public TimeStampInfo* TimeStamp;
    }

    /// <summary>The offset of <c>ftTime</c> in CRYPT_TIMESTAMP_INFO as the helper declares it (tests).</summary>
    internal static int TimeStampTimeOffset => (int)Marshal.OffsetOf<TimeStampInfo>(nameof(TimeStampInfo.Time));

    /// <summary>CMSG_CTRL_VERIFY_SIGNATURE_EX_PARA (32 bytes on 64-bit Windows).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct VerifySignatureParameters
    {
        public uint Size;
        public nint Provider;
        public uint SignerIndex, SignerType;
        public nint Signer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Attributes
    {
        public uint Count;
        public Attribute* Items;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Attribute
    {
        public byte* ObjectId;
        public uint ValueCount;
        public Blob* Values;
    }

    /// <summary>CERT_ENHKEY_USAGE: the count and the array of OID strings (16 bytes on 64-bit Windows).</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct EnhancedKeyUsage
    {
        public uint Count;
        public nint Identifiers;
    }

    /// <summary>CERT_USAGE_MATCH: the match type, then the usage at offset 8 (24 bytes).</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct UsageMatch
    {
        public uint Type;
        public EnhancedKeyUsage Usage;
    }

    /// <summary>CERT_CHAIN_PARA without its optional fields: the size, then the requested usage at offset 8 (32 bytes). The
    /// nested structures keep their alignment; flattened, the count would land where the array pointer belongs.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct ChainParameters
    {
        public uint Size;
        public UsageMatch RequestedUsage;
    }

    /// <summary>CERT_CHAIN_CONTEXT up to its lower-quality chains (each a CERT_CHAIN_CONTEXT too).</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct ChainContext
    {
        public uint Size, ErrorStatus, InfoStatus, ChainCount;
        public nint Chains;
        public uint LowerQualityCount;
        public ChainContext** LowerQuality;
    }

    /// <summary>SIP_INDIRECT_DATA: the content type and value, the digest algorithm and the digest.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct SipIndirectData
    {
        public byte* DataObjectId;
        public Blob DataValue;
        public AlgorithmId DigestAlgorithm;
        public Blob Digest;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SipSubjectInfo
    {
        public uint Size;
        public Guid* SubjectType;
        public nint File;
        public char* FileName, DisplayName;
        public uint Reserved1, IntVersion;
        public nint Provider;
        public AlgorithmId DigestAlgorithm;
        public uint Flags, EncodingType, Reserved2, CapiSettings, SecuritySettings, Index, UnionChoice;
        public void* AddInfo, ClientData;
    }

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptQueryObject(uint objectType, void* obj, uint contentTypes, uint formatTypes, uint flags,
        uint* encoding, uint* contentType, uint* formatType, nint* store, nint* message, void** context);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptMsgGetParam(nint message, uint kind, uint index, void* data, uint* size);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptMsgControl(nint message, uint flags, uint control, void* parameter);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    private static partial nint CryptMsgOpenToDecode(uint encoding, uint flags, uint kind, nint provider, void* recipient, void* stream);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptMsgUpdate(nint message, byte* data, uint size, [MarshalAs(UnmanagedType.Bool)] bool final);

    [LibraryImport("crypt32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptMsgClose(nint message);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    private static partial nint CertOpenStore(nint provider, uint encoding, nint cryptProvider, uint flags, void* parameter);

    [LibraryImport("crypt32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CertCloseStore(nint store, uint flags);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CertAddStoreToCollection(nint collection, nint sibling, uint flags, uint priority);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    private static partial nint CertGetSubjectCertificateFromStore(nint store, uint encoding, void* certificateInfo);

    [LibraryImport("crypt32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CertFreeCertificateContext(nint certificate);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    private static partial nint CertEnumCertificatesInStore(nint store, nint previous);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    private static partial nint CertFindCertificateInStore(nint store, uint encoding, uint flags, uint findType, void* findParameter,
        nint previous);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CertGetCertificateChain(nint engine, nint certificate, void* time, nint additionalStore,
        ChainParameters* parameters, uint flags, void* reserved, nint* chain);

    [LibraryImport("crypt32.dll")]
    private static partial void CertFreeCertificateChain(nint chain);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptDecodeObjectEx(uint encoding, byte* structType, byte* encoded, uint size, uint flags,
        void* decodeParameters, void* decoded, uint* decodedSize);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptSIPVerifyIndirectData(SipSubjectInfo* subject, void* indirect);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptMsgVerifyCountersignatureEncodedEx(nint provider, uint encoding, byte* signerInfo,
        uint signerInfoSize, byte* counterSignature, uint counterSignatureSize, uint signerType, void* signer, uint flags,
        void* extra);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptVerifyTimeStampSignature(byte* token, uint tokenSize, byte* data, uint dataSize,
        nint additionalStore, void** context, nint* signer, nint* store);

    [LibraryImport("crypt32.dll")]
    private static partial void CryptMemFree(void* memory);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint memory);
}
