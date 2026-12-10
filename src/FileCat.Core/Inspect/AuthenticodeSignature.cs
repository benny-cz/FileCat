using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FileCat.Core.Archives.Cab;

namespace FileCat.Core.Inspect;

internal sealed class AuthenticodeSignatureFacts
{
    internal List<(string, string)> Fields { get; } = [];
    internal List<string[]> Certificates { get; } = [];
    internal HashAlgorithmName? Algorithm;
    internal byte[]? SignedHash;
    internal int Signatures;
}

// PE preserves its certificate-table rules. A cabinet has one bounded SignedData envelope.
internal static class AuthenticodeSignature
{
    private const string SignedDataOid = "1.2.840.113549.1.7.2";
    private const string NestedSignatureOid = "1.3.6.1.4.1.311.2.4.1";

    internal static void Read(ReadOnlyMemory<byte> blob, AuthenticodeSignatureFacts into) => Pkcs7(blob, into, 0, cabinet: false);

    internal static void ReadCab(ReadOnlyMemory<byte> blob, AuthenticodeSignatureFacts into)
    {
        into.Algorithm = null;
        into.SignedHash = null;
        try
        {
            if (blob.Length > CabSignatureLocator.MaxBytes) throw new AsnContentException("The cabinet signature area exceeds 4 MiB.");
            var envelope = new AsnReader(blob, AsnEncodingRules.BER);
            var record = envelope.ReadEncodedValue();
            var padding = blob.Span[record.Length..];
            if (padding.Length > 7 || padding.ContainsAnyExcept((byte)0))
                throw new AsnContentException("The cabinet signature has invalid padding.");
            Pkcs7(record, into, 0, cabinet: true);
        }
        catch (Exception error) when (error is AsnContentException or CryptographicException)
        {
            into.Algorithm = null;
            into.SignedHash = null;
            throw;
        }
    }

    private const string IndirectDataOid = "1.3.6.1.4.1.311.2.1.4";
    private const string Md5Oid = "1.2.840.113549.2.5";

    private static void Pkcs7(ReadOnlyMemory<byte> blob, AuthenticodeSignatureFacts facts, int nested, bool cabinet)
    {
        var contentInfo = new AsnReader(blob, AsnEncodingRules.BER).ReadSequence();
        if (contentInfo.ReadObjectIdentifier() != SignedDataOid)
        {
            if (cabinet) throw new AsnContentException("The cabinet signature does not contain SignedData.");
            return;
        }
        if (cabinet && facts.Signatures >= 8) throw new AsnContentException("The cabinet signature contains more than eight signatures.");
        var envelope = contentInfo.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0));
        var signedData = envelope.ReadSequence();
        if (cabinet)
        {
            contentInfo.ThrowIfNotEmpty();
            envelope.ThrowIfNotEmpty();
        }
        facts.Signatures++;
        signedData.ReadInteger();
        signedData.ReadSetOf();
        // SpcIndirectDataContent: the hash of the file that was signed.
        var encapsulated = signedData.ReadSequence();
        string contentType = encapsulated.ReadObjectIdentifier();
        byte[]? digest = null;
        string? digestOid = null;
        if (encapsulated.HasData && (!cabinet || contentType == IndirectDataOid))
        {
            var explicitContent = encapsulated.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0));
            var indirect = explicitContent.ReadSequence();
            indirect.ReadEncodedValue();
            var digestInfo = indirect.ReadSequence();
            var digestAlgorithm = digestInfo.ReadSequence();
            digestOid = digestAlgorithm.ReadObjectIdentifier();
            digest = digestInfo.ReadOctetString();
            if (cabinet)
            {
                if (digestAlgorithm.HasData) digestAlgorithm.ReadNull();
                digestAlgorithm.ThrowIfNotEmpty();
                digestInfo.ThrowIfNotEmpty();
                indirect.ThrowIfNotEmpty();
                explicitContent.ThrowIfNotEmpty();
                encapsulated.ThrowIfNotEmpty();
            }
        }
        var loaded = new List<X509Certificate2>();
        try
        {
            if (signedData.HasData && signedData.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0)))
            {
                var set = signedData.ReadSetOf(new Asn1Tag(TagClass.ContextSpecific, 0));
                int seen = 0;
                while (set.HasData && (cabinet ? seen < 32 : loaded.Count < 32))
                {
                    seen++;
                    var der = set.ReadEncodedValue();
                    if (Asn1Tag.Decode(der.Span, out _).HasSameClassAndValue(Asn1Tag.Sequence)) loaded.Add(X509CertificateLoader.LoadCertificate(der.Span));
                }
                if (cabinet && set.HasData) throw new AsnContentException("The cabinet signature contains more than 32 certificates in one signature.");
            }
            if (signedData.HasData && signedData.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 1))) signedData.ReadEncodedValue();
            string prefix = nested == 0 ? "" : "Nested signature: ";
            var signerInfos = signedData.ReadSetOf();
            if (cabinet) signedData.ThrowIfNotEmpty();
            if (signerInfos.HasData)
            {
                var signer = signerInfos.ReadSequence();
                signer.ReadInteger();
                var sid = signer.ReadSequence();
                byte[] issuer = sid.ReadEncodedValue().ToArray();
                var serial = sid.ReadIntegerBytes().ToArray();
                string digestAlgorithm = HashName(signer.ReadSequence().ReadObjectIdentifier());
                var signingCertificate = loaded.FirstOrDefault(c => c.IssuerName.RawData.AsSpan().SequenceEqual(issuer) && TrimZeros(c.SerialNumberBytes.Span).SequenceEqual(TrimZeros(serial)));
                if (signingCertificate is not null)
                {
                    facts.Fields.Add((prefix + "Signed by", signingCertificate.GetNameInfo(X509NameType.SimpleName, false)));
                    facts.Fields.Add((prefix + "Issued by", signingCertificate.GetNameInfo(X509NameType.SimpleName, true)));
                    facts.Fields.Add((prefix + "Certificate valid", $"{signingCertificate.NotBefore.ToUniversalTime():yyyy-MM-dd} to {signingCertificate.NotAfter.ToUniversalTime():yyyy-MM-dd}"));
                }
                facts.Fields.Add((prefix + "Hash", digestAlgorithm));
                if (signer.HasData && signer.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0)))
                {
                    var attributes = signer.ReadSetOf(new Asn1Tag(TagClass.ContextSpecific, 0));
                    while (attributes.HasData)
                    {
                        var attribute = attributes.ReadSequence();
                        string oid = attribute.ReadObjectIdentifier();
                        var values = attribute.ReadSetOf();
                        if (oid == "1.3.6.1.4.1.311.2.1.12" && values.HasData && ProgramName(values.ReadSequence()) is { Length: > 0 } program)
                            facts.Fields.Add((prefix + "Program name", PeInspector.Printable(program)));
                    }
                }
                signer.ReadSequence();
                signer.ReadOctetString();
                if (signer.HasData && signer.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 1)))
                {
                    var attributes = signer.ReadSetOf(new Asn1Tag(TagClass.ContextSpecific, 1));
                    while (attributes.HasData)
                    {
                        var attribute = attributes.ReadSequence();
                        string oid = attribute.ReadObjectIdentifier();
                        var values = attribute.ReadSetOf();
                        switch (oid)
                        {
                            case "1.2.840.113549.1.9.6" when values.HasData: // a counter-signature: its signing time
                                if (CounterSignatureTime(values.ReadSequence()) is { } when) facts.Fields.Add((prefix + "Time stamp", $"{when:u}"));
                                break;
                            case "1.3.6.1.4.1.311.3.3.1" when values.HasData: // an RFC 3161 time stamp
                                if (TimeStampTime(values.ReadEncodedValue()) is { } time) facts.Fields.Add((prefix + "Time stamp", $"{time:u} (RFC 3161)"));
                                break;
                            case NestedSignatureOid when nested == 0 || cabinet:
                                while (values.HasData)
                                {
                                    var inner = values.ReadEncodedValue();
                                    Pkcs7(inner, facts, nested + 1, cabinet);
                                }
                                break;
                        }
                    }
                }
                if (cabinet) signer.ThrowIfNotEmpty();
                if (nested == 0 && digestOid is not null)
                {
                    var algorithm = digestOid switch
                    {
                        "1.3.14.3.2.26" => HashAlgorithmName.SHA1,
                        "2.16.840.1.101.3.4.2.1" => HashAlgorithmName.SHA256,
                        "2.16.840.1.101.3.4.2.2" => HashAlgorithmName.SHA384,
                        "2.16.840.1.101.3.4.2.3" => HashAlgorithmName.SHA512,
                        Md5Oid when cabinet => HashAlgorithmName.MD5,
                        _ => (HashAlgorithmName?)null,
                    };
                    int length = digestOid switch
                    {
                        "1.3.14.3.2.26" => 20,
                        "2.16.840.1.101.3.4.2.1" => 32,
                        "2.16.840.1.101.3.4.2.2" => 48,
                        "2.16.840.1.101.3.4.2.3" => 64,
                        Md5Oid => 16,
                        _ => 0,
                    };
                    if (!cabinet || length != 0 && digest?.Length == length)
                    {
                        facts.Algorithm = algorithm;
                        facts.SignedHash = digest;
                    }
                }
            }
            foreach (var certificate in loaded)
                facts.Certificates.Add([certificate.GetNameInfo(X509NameType.SimpleName, false), certificate.GetNameInfo(X509NameType.SimpleName, true),
                    $"{certificate.NotBefore.ToUniversalTime():yyyy-MM-dd}", $"{certificate.NotAfter.ToUniversalTime():yyyy-MM-dd}", certificate.Thumbprint]);
        }
        finally
        {
            foreach (var certificate in loaded) certificate.Dispose();
        }
    }

    private static ReadOnlySpan<byte> TrimZeros(ReadOnlySpan<byte> serial)
    {
        int i = 0;
        while (i < serial.Length - 1 && serial[i] == 0) i++;
        return serial[i..];
    }

    private static string HashName(string oid) => oid switch
    {
        "1.3.14.3.2.26" => "SHA-1",
        "2.16.840.1.101.3.4.2.1" => "SHA-256",
        "2.16.840.1.101.3.4.2.2" => "SHA-384",
        "2.16.840.1.101.3.4.2.3" => "SHA-512",
        "1.2.840.113549.2.5" => "MD5",
        _ => oid,
    };

    /// <summary>SpcSpOpusInfo's program name: a BMP or IA5 string under a [0] tag.</summary>
    private static string? ProgramName(AsnReader opus)
    {
        if (!opus.HasData || !opus.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0))) return null;
        var name = opus.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0));
        var tag = name.PeekTag();
        if (tag.HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0))) return name.ReadCharacterString(UniversalTagNumber.BMPString, new Asn1Tag(TagClass.ContextSpecific, 0));
        if (tag.HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 1))) return name.ReadCharacterString(UniversalTagNumber.IA5String, new Asn1Tag(TagClass.ContextSpecific, 1));
        return null;
    }

    /// <summary>A PKCS #9 counter-signature's signing time (a SignerInfo's authenticated attribute).</summary>
    private static DateTimeOffset? CounterSignatureTime(AsnReader signerInfo)
    {
        signerInfo.ReadInteger();
        signerInfo.ReadEncodedValue();
        signerInfo.ReadSequence();
        if (!signerInfo.HasData || !signerInfo.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0))) return null;
        var attributes = signerInfo.ReadSetOf(new Asn1Tag(TagClass.ContextSpecific, 0));
        while (attributes.HasData)
        {
            var attribute = attributes.ReadSequence();
            if (attribute.ReadObjectIdentifier() != "1.2.840.113549.1.9.5") continue;
            var values = attribute.ReadSetOf();
            return values.PeekTag().HasSameClassAndValue(new Asn1Tag(UniversalTagNumber.UtcTime)) ? values.ReadUtcTime() : values.ReadGeneralizedTime();
        }
        return null;
    }

    /// <summary>An RFC 3161 time-stamp token's time: SignedData → TSTInfo → genTime.</summary>
    private static DateTimeOffset? TimeStampTime(ReadOnlyMemory<byte> token)
    {
        var contentInfo = new AsnReader(token, AsnEncodingRules.BER).ReadSequence();
        if (contentInfo.ReadObjectIdentifier() != SignedDataOid) return null;
        var signedData = contentInfo.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0)).ReadSequence();
        signedData.ReadInteger();
        signedData.ReadSetOf();
        var encapsulated = signedData.ReadSequence();
        encapsulated.ReadObjectIdentifier();
        var info = new AsnReader(encapsulated.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0)).ReadOctetString(), AsnEncodingRules.DER).ReadSequence();
        info.ReadInteger();
        info.ReadObjectIdentifier();
        info.ReadSequence();
        info.ReadIntegerBytes();
        return info.ReadGeneralizedTime();
    }
}
