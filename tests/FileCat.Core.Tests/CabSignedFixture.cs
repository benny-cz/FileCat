using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FileCat.Tests;

// Structural Authenticode fixture generated entirely in memory from EX16 and FORMAT.md A.9.
internal static class CabSignedFixture
{
    private const string SignedDataOid = "1.2.840.113549.1.7.2";
    private const string IndirectOid = "1.3.6.1.4.1.311.2.1.4";
    private const string Sha256Oid = "2.16.840.1.101.3.4.2.1";
    private const string RsaOid = "1.2.840.113549.1.1.1";
    private const string NestedSignatureOid = "1.3.6.1.4.1.311.2.4.1";
    private const string CounterSignatureOid = "1.2.840.113549.1.9.6";
    private const string TimeStampTokenOid = "1.3.6.1.4.1.311.3.3.1";
    private const string TstInfoOid = "1.2.840.113549.1.9.16.1.4";
    private const string FillerOid = "2.999.1"; // the arc for examples: no reader knows it, so it is skipped
    private const string TimeStampPolicyOid = "2.999.2"; // a TSTInfo policy from the arc for examples
    private const string DataOid = "1.2.840.113549.1.7.1";
    private const string ContentTypeOid = "1.2.840.113549.1.9.3";
    private const string MessageDigestOid = "1.2.840.113549.1.9.4";
    private const string SigningTimeOid = "1.2.840.113549.1.9.5";
    private const string SigningCertificateV2Oid = "1.2.840.113549.1.9.16.2.47";
    private static readonly Asn1Tag ExplicitZero = new(TagClass.ContextSpecific, 0, isConstructed: true);
    private static readonly Asn1Tag UnsignedAttributes = new(TagClass.ContextSpecific, 1, isConstructed: true);
    private static readonly Lazy<(RSA Key, X509Certificate2 Certificate)> Signer =
        new(() => CreateSigner("CN=FileCat CAB test signature (untrusted)", "1.3.6.1.5.5.7.3.3"));
    private static readonly Lazy<(RSA Key, X509Certificate2 Certificate)> CounterSigner =
        new(() => CreateSigner("CN=FileCat CAB test countersignature (untrusted)", "1.3.6.1.5.5.7.3.8"));
    private static readonly Lazy<(RSA Key, X509Certificate2 Certificate)> Stamper =
        new(() => CreateSigner("CN=FileCat CAB test time stamp (untrusted)", "1.3.6.1.5.5.7.3.8", criticalUsage: true));
    private static readonly Lazy<(RSA Key, X509Certificate2 Certificate)> SecondSigner =
        new(() => CreateSigner("CN=FileCat CAB test second signer (untrusted)", "1.3.6.1.5.5.7.3.3"));
    private static readonly Lazy<(RSA Key, X509Certificate2 Certificate)> SecondCounterSigner =
        new(() => CreateSigner("CN=FileCat CAB test second countersignature (untrusted)", "1.3.6.1.5.5.7.3.8"));
    private static readonly Lazy<(RSA Key, X509Certificate2 Certificate)> SecondStamper =
        new(() => CreateSigner("CN=FileCat CAB test second time stamp (untrusted)", "1.3.6.1.5.5.7.3.8", criticalUsage: true));
    private static readonly Lazy<(RSA Key, X509Certificate2 Certificate)> Unrelated =
        new(() => CreateSigner("CN=FileCat CAB test unrelated (untrusted)", "1.3.6.1.5.5.7.3.3"));

    /// <summary>The certificate of the test signer that every fixture's (first) SignerInfo names.</summary>
    internal static X509Certificate2 SignerCertificate => Signer.Value.Certificate;

    /// <summary>The certificate of the second test signer of <see cref="BuildWithSecondSigner"/>.</summary>
    internal static X509Certificate2 SecondSignerCertificate => SecondSigner.Value.Certificate;

    /// <summary>The certificate of the test countersigner (PKCS #9 time stamps).</summary>
    internal static X509Certificate2 CounterSignerCertificate => CounterSigner.Value.Certificate;

    /// <summary>The certificate of the test time-stamp signer (RFC 3161 tokens).</summary>
    internal static X509Certificate2 StamperCertificate => Stamper.Value.Certificate;

    /// <summary>The certificate of the second test countersigner (<see cref="Variant.SecondCountersignature"/>).</summary>
    internal static X509Certificate2 SecondCounterSignerCertificate => SecondCounterSigner.Value.Certificate;

    /// <summary>The certificate of the second test time-stamp signer (<see cref="Variant.SecondToken"/>).</summary>
    internal static X509Certificate2 SecondStamperCertificate => SecondStamper.Value.Certificate;

    /// <summary>The certificate of no signer that <see cref="Variant.UnrelatedCertificate"/> puts in the bag.</summary>
    internal static X509Certificate2 UnrelatedCertificate => Unrelated.Value.Certificate;

    internal static byte[] Build(byte[] cabinet) => Build(cabinet, []);

    internal static byte[] BuildWithNestedSignatures(byte[] cabinet, int nestedCount) =>
        Build(cabinet, Enumerable.Repeat(Build(cabinet), nestedCount));

    internal static byte[] BuildWithWrongLinkHash(byte[] cabinet) => Build(cabinet, [], wrongLinkHash: true);

    /// <summary>The signature with two time stamps in its unsigned attributes, as Authenticode carries them: a PKCS #9
    /// countersignature, whose signer's certificate is in the outer certificate bag, and an RFC 3161 token (a signed
    /// message with its own certificate). Neither is a valid time stamp; they identify their signers.</summary>
    internal static byte[] BuildWithTimeStamps(byte[] cabinet) =>
        Build(cabinet, [], stamps: Stamps.PlaceholderCountersignature | Stamps.PlaceholderToken);

    /// <summary>The time stamps a fixture puts in the signer's unsigned attributes.</summary>
    [Flags]
    internal enum Stamps
    {
        None = 0,
        /// <summary>A PKCS #9 countersignature without signed attributes: it names its signer, and is no valid time stamp.</summary>
        PlaceholderCountersignature = 1,
        /// <summary>An RFC 3161 token whose content is a hash, not a TSTInfo: it names its signer only.</summary>
        PlaceholderToken = 2,
        /// <summary>A PKCS #9 countersignature with content type, signing time and the digest of the signature.</summary>
        ValidCountersignature = 4,
        /// <summary>An RFC 3161 token with a TSTInfo over the signature and an ESS signing-certificate attribute.</summary>
        ValidToken = 8,
    }

    /// <summary>The signature with the time stamps <paramref name="stamps"/> in its unsigned attributes.</summary>
    internal static byte[] BuildWithStamps(byte[] cabinet, Stamps stamps) => Build(cabinet, [], stamps: stamps);

    /// <summary>One flaw of the valid time stamps (<see cref="Stamps.ValidCountersignature"/>, <see cref="Stamps.ValidToken"/>).</summary>
    internal enum StampFlaw
    {
        None,
        /// <summary>One bit of the time stamp's own signature value is changed.</summary>
        BadSignature,
        /// <summary>The countersignature has no signing-time attribute (a token's TSTInfo always has its time).</summary>
        WithoutTime,
        /// <summary>The digest of the countersigned signature, or the token's message imprint, has one bit changed.</summary>
        WrongDigest,
        /// <summary>The time stamp's certificate is in neither the token nor the signature's certificate bag.</summary>
        WithoutCertificate,
        /// <summary>The token's set of SignerInfos is empty (a countersignature has no such flaw).</summary>
        WithoutSigner,
    }

    /// <summary>The options of a signed fixture, for tests that compare many variants.</summary>
    internal sealed record Variant
    {
        public bool SignerCertificate { get; init; } = true;
        public bool BadSignature { get; init; }
        public bool SecondSigner { get; init; }
        public bool SecondCertificate { get; init; } = true;
        public bool BadSecondSignature { get; init; }
        /// <summary>A certificate that belongs to no signer is in the bag.</summary>
        public bool UnrelatedCertificate { get; init; }
        public Stamps Stamps { get; init; }
        public StampFlaw Flaw { get; init; }
        /// <summary>Zero bytes in an unsigned attribute of the valid countersignature, which make it encode longer than a
        /// token, so that the DER order of the signer's unsigned attributes puts the token first.</summary>
        public int CountersignatureFiller { get; init; }
        /// <summary>A second countersignature that verifies, by a second test countersigner, among the countersignature
        /// attribute's values (after the first in the DER order, unless <see cref="CountersignatureFiller"/> makes the first
        /// longer).</summary>
        public bool SecondCountersignature { get; init; }
        /// <summary>A second token, by a second test time-stamp signer, among the token attribute's values (after the
        /// first in the DER order, unless <see cref="TokenFiller"/> makes the first longer).</summary>
        public bool SecondToken { get; init; }
        /// <summary>The flaw of the second countersignature or token.</summary>
        public StampFlaw SecondFlaw { get; init; }
        /// <summary>Zero bytes in an unsigned attribute of the valid token's SignerInfo, which make it encode longer.</summary>
        public int TokenFiller { get; init; }
        /// <summary>With <see cref="SecondSigner"/>: the valid token's message imprint is over the second signer's
        /// signature, which the DER order of the set puts first when the first signer carries a time stamp.</summary>
        public bool TokenOverSecondSignature { get; init; }
        /// <summary>The valid countersignature's and the valid token's SignerInfos name their signer by its subject key
        /// identifier (CMS version 3) instead of its issuer and serial number.</summary>
        public bool KeyIdentifiedStamps { get; init; }
        /// <summary>The signed content's type in place of SPC_INDIRECT_DATA (its content stays the same).</summary>
        public string? ContentType { get; init; }
        /// <summary>The signed content is an INTEGER, which no SPC_INDIRECT_DATA decoder reads.</summary>
        public bool UndecodableContent { get; init; }
        /// <summary>The (first) SignerInfo is the second test signer's, with its certificate in the bag.</summary>
        public bool SignerIsSecond { get; init; }
        /// <summary>The signed link hash has one bit changed: a bad digest.</summary>
        public bool WrongDigest { get; init; }
        /// <summary>A nested signature (1.3.6.1.4.1.311.2.4.1) in the signer's unsigned attributes, built from this
        /// variant over the same cabinet.</summary>
        public Variant? Nested { get; init; }
        /// <summary>A value of the nested-signature attribute given as it is encoded (after <see cref="Nested"/>'s).</summary>
        public byte[]? NestedValue { get; init; }
        /// <summary>A value of the time-stamp token attribute given as it is encoded (after the tokens of
        /// <see cref="Stamps"/>).</summary>
        public byte[]? TokenValue { get; init; }
        /// <summary>With <see cref="SecondSigner"/>: zero bytes in an unsigned attribute of the second SignerInfo, which make
        /// it encode longer than a time-stamped first one, so that the DER order of the set keeps the stamped signer first
        /// (V2-11 of the guard verification record).</summary>
        public int SecondSignerFiller { get; init; }
        /// <summary>That many more certificates in the bag, each self-signed with a key of its own and belonging to no
        /// signer (V2-08 of the guard verification record).</summary>
        public int ExtraCertificates { get; init; }
        /// <summary>A value of the countersignature attribute given as it is encoded (after the countersignatures of
        /// <see cref="Stamps"/>).</summary>
        public byte[]? CountersignatureValue { get; init; }
        /// <summary>A certificate in the bag issued by <see cref="IssuingCaCertificate"/>, which is not in the bag
        /// (R-01 of the focused verification of the guard).</summary>
        public bool IssuedCertificate { get; init; }
    }

    private static readonly Lazy<(byte[] Ca, byte[] Issued)> Issuing = new(() =>
    {
        var notBefore = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var notAfter = new DateTimeOffset(2040, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using var caKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var caRequest = new CertificateRequest("CN=FileCat CAB test issuing CA (untrusted)", caKey, HashAlgorithmName.SHA256);
        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var ca = caRequest.CreateSelfSigned(notBefore, notAfter);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=FileCat CAB test issued (untrusted)", key, HashAlgorithmName.SHA256);
        using var issued = request.Create(ca, notBefore.AddDays(1), notAfter.AddDays(-1), [1, 2, 3, 4]);
        return (ca.RawData, issued.RawData);
    });

    /// <summary>The issuer of <see cref="Variant.IssuedCertificate"/>'s certificate, for a test's signer store.</summary>
    internal static X509Certificate2 IssuingCaCertificate => X509CertificateLoader.LoadCertificate(Issuing.Value.Ca);

    /// <summary>
    /// Self-signed certificates that belong to no signer, made once. Only their encoding is used, so each is made as
    /// CreateSelfSigned makes it (the request's own name as issuer, a signature by its key, a random serial number of eight
    /// bytes) without the private key that it then attaches: macOS pairs a certificate with its key through a keychain, about
    /// half a second each, which held the first signed fixture of every test process there for two minutes.
    /// </summary>
    private static readonly Lazy<byte[][]> Extra = new(() => [.. Enumerable.Range(0, 256).Select(i =>
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN=FileCat CAB test extra {i} (untrusted)", key, HashAlgorithmName.SHA256);
        using var certificate = request.Create(request.SubjectName, X509SignatureGenerator.CreateForECDsa(key),
            new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2040, 1, 1, 0, 0, 0, TimeSpan.Zero),
            RandomNumberGenerator.GetBytes(8));
        return certificate.RawData;
    })]);

    /// <summary>A ContentInfo of data (1.2.840.113549.1.7.1) with an empty OCTET STRING: CMS content that is no signed
    /// message.</summary>
    internal static readonly byte[] DataContentInfo =
        [0x30, 0x0F, 0x06, 0x09, 0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 0x01, 0x07, 0x01, 0xA0, 0x02, 0x04, 0x00];

    /// <summary>The signature that <paramref name="variant"/> describes.</summary>
    internal static byte[] Build(byte[] cabinet, Variant variant) =>
        Build(cabinet, [.. variant.Nested is { } nested ? [Build(cabinet, nested)] : Array.Empty<byte[]>(),
                .. variant.NestedValue is { } value ? [value] : Array.Empty<byte[]>()], wrongLinkHash: variant.WrongDigest,
            signerIsSecond: variant.SignerIsSecond, stamps: variant.Stamps, flaw: variant.Flaw, signerCertificate: variant.SignerCertificate,
            secondSigner: variant.SecondSigner, secondCertificate: variant.SecondCertificate, badSignature: variant.BadSignature,
            badSecondSignature: variant.BadSecondSignature, unrelatedCertificate: variant.UnrelatedCertificate,
            countersignatureFiller: variant.CountersignatureFiller, secondCountersignature: variant.SecondCountersignature,
            secondToken: variant.SecondToken, secondFlaw: variant.SecondFlaw, tokenFiller: variant.TokenFiller,
            tokenOverSecondSignature: variant.TokenOverSecondSignature, keyIdentified: variant.KeyIdentifiedStamps,
            contentType: variant.ContentType, undecodableContent: variant.UndecodableContent, rawToken: variant.TokenValue,
            secondSignerFiller: variant.SecondSignerFiller, extraCertificates: variant.ExtraCertificates,
            rawCountersignature: variant.CountersignatureValue, issuedCertificate: variant.IssuedCertificate);

    /// <summary>As <see cref="BuildWithTimeStamps"/>, with the RFC 3161 token's certificate in the outer certificate bag
    /// instead of the token's own.</summary>
    internal static byte[] BuildWithTimeStampCertificateOutside(byte[] cabinet) =>
        Build(cabinet, [], stamps: Stamps.PlaceholderCountersignature | Stamps.PlaceholderToken, stamperOutside: true);

    /// <summary>The signature without its signer's certificate in the certificate bag.</summary>
    internal static byte[] BuildWithoutSignerCertificate(byte[] cabinet) => Build(cabinet, [], signerCertificate: false);

    /// <summary>A signed message with an empty set of SignerInfos.</summary>
    internal static byte[] BuildWithoutSigner(byte[] cabinet) => Build(cabinet, [], signer: false);

    /// <summary>
    /// The signature with a second SignerInfo after the first: a second test signer's signature over the same
    /// authenticated attributes, with its certificate in the bag. Its encoding is longer than the first's (a longer
    /// issuer name), so the DER order of the set keeps it second.
    /// </summary>
    internal static byte[] BuildWithSecondSigner(byte[] cabinet) => Build(cabinet, [], secondSigner: true);

    /// <summary>As <see cref="BuildWithSecondSigner"/>, without the second signer's certificate in the bag.</summary>
    internal static byte[] BuildWithSecondSignerCertificateMissing(byte[] cabinet) =>
        Build(cabinet, [], secondSigner: true, secondCertificate: false);

    /// <summary>The signature of <see cref="Build(byte[])"/> whose signer's signature value has one bit changed.</summary>
    internal static byte[] BuildWithBadSignerSignature(byte[] cabinet) => Build(cabinet, [], badSignature: true);

    /// <summary>As <see cref="BuildWithSecondSigner"/>, with one bit of the second signer's signature value changed.</summary>
    internal static byte[] BuildWithBadSecondSignature(byte[] cabinet) => Build(cabinet, [], secondSigner: true, badSecondSignature: true);

    /// <summary>As <see cref="BuildWithSecondSigner"/>, without the first signer's certificate in the bag.</summary>
    internal static byte[] BuildWithSecondSignerAndFirstCertificateMissing(byte[] cabinet) =>
        Build(cabinet, [], secondSigner: true, signerCertificate: false);

    /// <summary>
    /// The signature of <see cref="Build(byte[])"/> with one more unsigned attribute, of an object identifier from the
    /// arc for examples (2.999), which readers skip, whose value is an OCTET STRING of <paramref name="fillerBytes"/>
    /// zero bytes: a large signature area.
    /// </summary>
    internal static byte[] BuildWithFiller(byte[] cabinet, int fillerBytes) => Build(cabinet, [], filler: fillerBytes);

    private static byte[] Build(byte[] cabinet, IEnumerable<byte[]> nested, bool wrongLinkHash = false, Stamps stamps = Stamps.None,
        int filler = 0, bool stamperOutside = false, bool signerCertificate = true, bool signer = true,
        bool secondSigner = false, bool secondCertificate = true, bool badSignature = false, bool badSecondSignature = false,
        StampFlaw flaw = StampFlaw.None, bool unrelatedCertificate = false, int countersignatureFiller = 0,
        bool secondCountersignature = false, bool secondToken = false, StampFlaw secondFlaw = StampFlaw.None, int tokenFiller = 0,
        bool tokenOverSecondSignature = false, bool keyIdentified = false, string? contentType = null, bool undecodableContent = false,
        bool signerIsSecond = false, byte[]? rawToken = null, int secondSignerFiller = 0, int extraCertificates = 0,
        byte[]? rawCountersignature = null, bool issuedCertificate = false)
    {
        byte[] indirect = new byte[142];
        Convert.FromHexString("30818B3056060A2B06010401823702011CA1480410A6B586D5B4A12466AE05A217DA8E60D6043431323030060A2B06010401823702050131220420").CopyTo(indirect, 0);
        SHA256.HashData(cabinet.AsSpan(8, 4)).CopyTo(indirect, 59);
        if (wrongLinkHash) indirect[59] ^= 1;
        Convert.FromHexString("3031300D060960864801650304020105000420").CopyTo(indirect, 91);
        Digest(cabinet).CopyTo(indirect, 110);
        if (undecodableContent) indirect = [0x02, 0x01, 0x01];
        byte[] attributes = new byte[126];
        Convert.FromHexString("A07C3010060A2B06010401823702010C31023000301906092A864886F70D010903310C060A2B060104018237020104301C060A2B06010401823702010B310E300C060A2B060104018237020115302F06092A864886F70D01090431220420").CopyTo(attributes, 0);
        SHA256.HashData(indirect.AsSpan(indirect.Length > 3 ? 3 : 0)).CopyTo(attributes, 94);
        var (key, certificate) = signerIsSecond ? SecondSigner.Value : Signer.Value;
        byte[] signature, secondSignature = [];
        attributes[0] = 0x31;
        lock (key)
            signature = key.SignData(attributes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        if (secondSigner)
            lock (SecondSigner.Value.Key)
                secondSignature = SecondSigner.Value.Key.SignData(attributes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        attributes[0] = 0xa0;
        if (badSignature) signature[^1] ^= 1;
        if (badSecondSignature) secondSignature[^1] ^= 1;

        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier(SignedDataOid);
            using (writer.PushSequence(ExplicitZero))
            using (writer.PushSequence())
            {
                writer.WriteInteger(1);
                using (writer.PushSetOf()) Algorithm(Sha256Oid);
                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier(contentType ?? IndirectOid);
                    using (writer.PushSequence(ExplicitZero)) writer.WriteEncodedValue(indirect);
                }
                using (writer.PushSequence(ExplicitZero))
                {
                    if (signerCertificate) writer.WriteEncodedValue(certificate.RawData);
                    if ((stamps & Stamps.PlaceholderCountersignature) != 0 ||
                        (stamps & Stamps.ValidCountersignature) != 0 && flaw != StampFlaw.WithoutCertificate)
                        writer.WriteEncodedValue(CounterSigner.Value.Certificate.RawData);
                    if (unrelatedCertificate) writer.WriteEncodedValue(Unrelated.Value.Certificate.RawData);
                    if (secondCountersignature && secondFlaw != StampFlaw.WithoutCertificate)
                        writer.WriteEncodedValue(SecondCounterSigner.Value.Certificate.RawData);
                    if (stamperOutside) writer.WriteEncodedValue(Stamper.Value.Certificate.RawData);
                    if (secondSigner && secondCertificate) writer.WriteEncodedValue(SecondSigner.Value.Certificate.RawData);
                    if (extraCertificates > 0)
                        foreach (byte[] extra in Extra.Value.Take(extraCertificates)) writer.WriteEncodedValue(extra);
                    if (issuedCertificate) writer.WriteEncodedValue(Issuing.Value.Issued);
                }
                using (writer.PushSetOf())
                {
                    if (signer)
                    using (writer.PushSequence())
                    {
                        writer.WriteInteger(1);
                        using (writer.PushSequence())
                        {
                            writer.WriteEncodedValue(certificate.IssuerName.RawData);
                            writer.WriteIntegerUnsigned(certificate.SerialNumberBytes.Span);
                        }
                        Algorithm(Sha256Oid);
                        writer.WriteEncodedValue(attributes);
                        Algorithm(RsaOid);
                        writer.WriteOctetString(signature);
                        var unsigned = new List<(string Oid, IEnumerable<byte[]> Values)>();
                        if (nested.Any()) unsigned.Add((NestedSignatureOid, nested));
                        var counterSignatures = new List<byte[]>();
                        if ((stamps & Stamps.PlaceholderCountersignature) != 0) counterSignatures.Add(SignerInfo(CounterSigner.Value, signature));
                        if ((stamps & Stamps.ValidCountersignature) != 0)
                            counterSignatures.Add(ValidCountersignature(CounterSigner.Value, signature, flaw, countersignatureFiller, keyIdentified));
                        if (secondCountersignature) counterSignatures.Add(ValidCountersignature(SecondCounterSigner.Value, signature, secondFlaw, 0));
                        if (rawCountersignature is not null) counterSignatures.Add(rawCountersignature);
                        if (counterSignatures.Count > 0) unsigned.Add((CounterSignatureOid, counterSignatures));
                        var tokens = new List<byte[]>();
                        if ((stamps & Stamps.PlaceholderToken) != 0) tokens.Add(Token(signature, includeCertificate: !stamperOutside));
                        if ((stamps & Stamps.ValidToken) != 0)
                            tokens.Add(ValidToken(Stamper.Value, tokenOverSecondSignature ? secondSignature : signature, flaw, tokenFiller,
                                keyIdentified));
                        if (secondToken) tokens.Add(ValidToken(SecondStamper.Value, signature, secondFlaw, 0));
                        if (rawToken is not null) tokens.Add(rawToken);
                        if (tokens.Count > 0) unsigned.Add((TimeStampTokenOid, tokens));
                        if (filler > 0) unsigned.Add((FillerOid, [OctetString(new byte[filler])]));
                        if (unsigned.Count > 0)
                        {
                            using (writer.PushSetOf(UnsignedAttributes))
                                foreach (var (oid, values) in unsigned)
                                    using (writer.PushSequence())
                                    {
                                        writer.WriteObjectIdentifier(oid);
                                        using (writer.PushSetOf())
                                            foreach (byte[] entry in values) writer.WriteEncodedValue(entry);
                                    }
                        }
                    }
                    if (secondSigner)
                    using (writer.PushSequence())
                    {
                        var second = SecondSigner.Value.Certificate;
                        writer.WriteInteger(1);
                        using (writer.PushSequence())
                        {
                            writer.WriteEncodedValue(second.IssuerName.RawData);
                            writer.WriteIntegerUnsigned(second.SerialNumberBytes.Span);
                        }
                        Algorithm(Sha256Oid);
                        writer.WriteEncodedValue(attributes);
                        Algorithm(RsaOid);
                        writer.WriteOctetString(secondSignature);
                        if (secondSignerFiller > 0)
                            using (writer.PushSetOf(UnsignedAttributes))
                            using (writer.PushSequence())
                            {
                                writer.WriteObjectIdentifier(FillerOid);
                                using (writer.PushSetOf()) writer.WriteEncodedValue(OctetString(new byte[secondSignerFiller]));
                            }
                    }
                }
            }
        }
        return writer.Encode();

        void Algorithm(string oid)
        {
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier(oid);
                writer.WriteNull();
            }
        }
    }

    /// <summary>A SignerInfo without attributes: version 1, the signer's issuer and serial number, SHA-256, RSA and a
    /// signature over <paramref name="signed"/>.</summary>
    private static byte[] SignerInfo((RSA Key, X509Certificate2 Certificate) signer, byte[] signed)
    {
        byte[] signature;
        lock (signer.Key) signature = signer.Key.SignData(signed, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteInteger(1);
            using (writer.PushSequence())
            {
                writer.WriteEncodedValue(signer.Certificate.IssuerName.RawData);
                writer.WriteIntegerUnsigned(signer.Certificate.SerialNumberBytes.Span);
            }
            AlgorithmIdentifier(writer, Sha256Oid);
            AlgorithmIdentifier(writer, RsaOid);
            writer.WriteOctetString(signature);
        }
        return writer.Encode();
    }

    /// <summary>A ContentInfo with SignedData over a placeholder TSTInfo, with the time-stamp signer's certificate.</summary>
    private static byte[] Token(byte[] signature, bool includeCertificate)
    {
        byte[] tstInfo = SHA256.HashData(signature);
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier(SignedDataOid);
            using (writer.PushSequence(ExplicitZero))
            using (writer.PushSequence())
            {
                writer.WriteInteger(3);
                using (writer.PushSetOf()) AlgorithmIdentifier(writer, Sha256Oid);
                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier(TstInfoOid);
                    using (writer.PushSequence(ExplicitZero)) writer.WriteOctetString(tstInfo);
                }
                if (includeCertificate)
                    using (writer.PushSequence(ExplicitZero)) writer.WriteEncodedValue(Stamper.Value.Certificate.RawData);
                using (writer.PushSetOf()) writer.WriteEncodedValue(SignerInfo(Stamper.Value, tstInfo));
            }
        }
        return writer.Encode();
    }

    /// <summary>
    /// A PKCS #9 countersignature by the test countersigner, as Authenticode's legacy time stamp carries it: signed
    /// attributes with the content type (data), the signing time (five minutes ago) and the SHA-256 of the signature
    /// value it countersigns (RFC 5652 section 11.4), and an RSA signature over them.
    /// </summary>
    private static byte[] ValidCountersignature((RSA Key, X509Certificate2 Certificate) countersigner, byte[] signature,
        StampFlaw flaw, int filler, bool keyIdentified = false) =>
        SignerInfoWithAttributes(countersigner, writer =>
        {
            Attribute(writer, ContentTypeOid, value => value.WriteObjectIdentifier(DataOid));
            if (flaw != StampFlaw.WithoutTime)
                Attribute(writer, SigningTimeOid, value => value.WriteUtcTime(DateTimeOffset.UtcNow.AddMinutes(-5)));
            Attribute(writer, MessageDigestOid, value => value.WriteOctetString(Flawed(SHA256.HashData(signature), flaw)));
        }, flaw == StampFlaw.BadSignature, filler, keyIdentified);

    /// <summary><paramref name="digest"/>, with one bit changed for <see cref="StampFlaw.WrongDigest"/>.</summary>
    private static byte[] Flawed(byte[] digest, StampFlaw flaw)
    {
        if (flaw == StampFlaw.WrongDigest) digest[0] ^= 1;
        return digest;
    }

    /// <summary>
    /// An RFC 3161 time-stamp token by the test time-stamp signer: a TSTInfo (version 1, a policy from the arc for
    /// examples, the SHA-256 imprint of the signature value, serial 1, the time five minutes ago) as the encapsulated
    /// content, the signer's certificate, and a SignerInfo with the content type, the digest of the TSTInfo and an
    /// ESS signing-certificate-v2 attribute (RFC 5816) as signed attributes.
    /// </summary>
    private static byte[] ValidToken((RSA Key, X509Certificate2 Certificate) stamper, byte[] signature, StampFlaw flaw, int filler,
        bool keyIdentified = false)
    {
        var info = new AsnWriter(AsnEncodingRules.DER);
        using (info.PushSequence())
        {
            info.WriteInteger(1);
            info.WriteObjectIdentifier(TimeStampPolicyOid);
            using (info.PushSequence())
            {
                AlgorithmIdentifier(info, Sha256Oid);
                info.WriteOctetString(Flawed(SHA256.HashData(signature), flaw));
            }
            info.WriteInteger(1);
            info.WriteGeneralizedTime(DateTimeOffset.UtcNow.AddMinutes(-5), omitFractionalSeconds: true);
        }
        byte[] tstInfo = info.Encode();
        byte[] signerInfo = SignerInfoWithAttributes(stamper, writer =>
        {
            Attribute(writer, ContentTypeOid, value => value.WriteObjectIdentifier(TstInfoOid));
            Attribute(writer, MessageDigestOid, value => value.WriteOctetString(SHA256.HashData(tstInfo)));
            Attribute(writer, SigningCertificateV2Oid, value =>
            {
                using (value.PushSequence())
                using (value.PushSequence())
                using (value.PushSequence())
                    value.WriteOctetString(SHA256.HashData(stamper.Certificate.RawData));
            });
        }, flaw == StampFlaw.BadSignature, filler, keyIdentified);
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier(SignedDataOid);
            using (writer.PushSequence(ExplicitZero))
            using (writer.PushSequence())
            {
                writer.WriteInteger(3);
                using (writer.PushSetOf()) AlgorithmIdentifier(writer, Sha256Oid);
                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier(TstInfoOid);
                    using (writer.PushSequence(ExplicitZero)) writer.WriteOctetString(tstInfo);
                }
                if (flaw != StampFlaw.WithoutCertificate)
                    using (writer.PushSequence(ExplicitZero)) writer.WriteEncodedValue(stamper.Certificate.RawData);
                using (writer.PushSetOf())
                    if (flaw != StampFlaw.WithoutSigner) writer.WriteEncodedValue(signerInfo);
            }
        }
        return writer.Encode();
    }

    /// <summary>A SignerInfo of <paramref name="signer"/> with the signed attributes <paramref name="attributes"/> writes,
    /// SHA-256 and RSA: the signature is over the attributes' DER encoding as a SET OF (RFC 5652 section 5.4). With
    /// <paramref name="keyIdentified"/>, version 3 and the signer's subject key identifier ([0]) name the signer.</summary>
    private static byte[] SignerInfoWithAttributes((RSA Key, X509Certificate2 Certificate) signer, Action<AsnWriter> attributes,
        bool badSignature = false, int filler = 0, bool keyIdentified = false)
    {
        var set = new AsnWriter(AsnEncodingRules.DER);
        using (set.PushSetOf()) attributes(set);
        byte[] signed = set.Encode();
        byte[] signature;
        lock (signer.Key) signature = signer.Key.SignData(signed, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        if (badSignature) signature[^1] ^= 1;
        signed[0] = 0xa0; // the same SET, as the [0] IMPLICIT field of the SignerInfo
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            if (keyIdentified)
            {
                writer.WriteInteger(3);
                var identifier = signer.Certificate.Extensions.OfType<X509SubjectKeyIdentifierExtension>().Single();
                writer.WriteOctetString(Convert.FromHexString(identifier.SubjectKeyIdentifier!), new Asn1Tag(TagClass.ContextSpecific, 0));
            }
            else
            {
                writer.WriteInteger(1);
                using (writer.PushSequence())
                {
                    writer.WriteEncodedValue(signer.Certificate.IssuerName.RawData);
                    writer.WriteIntegerUnsigned(signer.Certificate.SerialNumberBytes.Span);
                }
            }
            AlgorithmIdentifier(writer, Sha256Oid);
            writer.WriteEncodedValue(signed);
            AlgorithmIdentifier(writer, RsaOid);
            writer.WriteOctetString(signature);
            if (filler > 0)
                using (writer.PushSetOf(UnsignedAttributes))
                    Attribute(writer, FillerOid, value => value.WriteOctetString(new byte[filler]));
        }
        return writer.Encode();
    }

    private static void Attribute(AsnWriter writer, string oid, Action<AsnWriter> value)
    {
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier(oid);
            using (writer.PushSetOf()) value(writer);
        }
    }

    private static byte[] OctetString(byte[] value)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        writer.WriteOctetString(value);
        return writer.Encode();
    }

    private static void AlgorithmIdentifier(AsnWriter writer, string oid)
    {
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier(oid);
            writer.WriteNull();
        }
    }

    private static byte[] Digest(byte[] cabinet)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(cabinet.AsSpan(0, 4));
        hash.AppendData(cabinet.AsSpan(8, 28));
        hash.AppendData(cabinet.AsSpan(40, 2));
        hash.AppendData(cabinet.AsSpan(60));
        return hash.GetHashAndReset();
    }

    private static (RSA Key, X509Certificate2 Certificate) CreateSigner(string subject, string purpose, bool criticalUsage = false)
    {
        var key = RSA.Create(2048);
        try
        {
            var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
            var purposes = new OidCollection { new Oid(purpose) };
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(purposes, criticalUsage));
            request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
            var now = DateTimeOffset.UtcNow;
            return (key, request.CreateSelfSigned(now.AddDays(-1), now.AddDays(30)));
        }
        catch { key.Dispose(); throw; }
    }
}
