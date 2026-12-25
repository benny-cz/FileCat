using System.Formats.Asn1;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using static FileCat.Core.Inspect.ReportValues;

namespace FileCat.Core.Inspect;

/// <summary>
/// A CMS (PKCS #7) SignedData blob read without verifying anything: the certificates it carries and which of them the
/// signer names. For code signatures whose trust FileCat does not judge (Mach-O's, for one).
/// </summary>
internal static class SignedData
{
    public static (string? Signer, List<LocalizedText[]> Certificates)? Read(ReadOnlyMemory<byte> blob)
    {
        var loaded = new List<X509Certificate2>();
        try
        {
            var contentInfo = new AsnReader(blob, AsnEncodingRules.BER).ReadSequence();
            if (contentInfo.ReadObjectIdentifier() != "1.2.840.113549.1.7.2") return null;
            var signedData = contentInfo.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0)).ReadSequence();
            signedData.ReadInteger();
            signedData.ReadSetOf();
            signedData.ReadSequence();
            if (signedData.HasData && signedData.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0)))
            {
                var set = signedData.ReadSetOf(new Asn1Tag(TagClass.ContextSpecific, 0));
                while (set.HasData && loaded.Count < 32)
                {
                    var der = set.ReadEncodedValue();
                    if (Asn1Tag.Decode(der.Span, out _).HasSameClassAndValue(Asn1Tag.Sequence)) loaded.Add(X509CertificateLoader.LoadCertificate(der.Span));
                }
            }
            if (signedData.HasData && signedData.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 1))) signedData.ReadEncodedValue();
            X509Certificate2? signer = null;
            var signerInfos = signedData.ReadSetOf();
            if (signerInfos.HasData)
            {
                var info = signerInfos.ReadSequence();
                info.ReadInteger();
                if (info.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence))
                {
                    // Issuer and serial number.
                    var sid = info.ReadSequence();
                    byte[] issuer = sid.ReadEncodedValue().ToArray();
                    var serial = sid.ReadIntegerBytes().ToArray();
                    signer = loaded.FirstOrDefault(c => c.IssuerName.RawData.AsSpan().SequenceEqual(issuer) && Trim(c.SerialNumberBytes.Span).SequenceEqual(Trim(serial)));
                }
                else
                {
                    // Subject key identifier.
                    var keyId = info.ReadOctetString(new Asn1Tag(TagClass.ContextSpecific, 0));
                    signer = loaded.FirstOrDefault(c => c.Extensions.OfType<X509SubjectKeyIdentifierExtension>().FirstOrDefault()?.SubjectKeyIdentifierBytes.Span.SequenceEqual(keyId) == true);
                }
            }
            return (signer?.GetNameInfo(X509NameType.SimpleName, false), loaded.Select(Row).ToList());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A damaged or hostile blob: nothing to show from it.
            return null;
        }
        finally
        {
            foreach (var certificate in loaded) certificate.Dispose();
        }
    }

    /// <summary>The table of the certificates that came with a signature.</summary>
    public static InspectionSection Section(IReadOnlyList<LocalizedText[]> certificates) => new(InspectMsg.CertificatesText(certificates.Count), [])
    {
        Table = new([InspectMsg.SubjectText, InspectMsg.IssuerText, InspectMsg.ValidFromText, InspectMsg.ValidToText, InspectMsg.ThumbprintSha1Text], certificates),
    };

    /// <summary>A certificate's row in that table.</summary>
    public static LocalizedText[] Row(X509Certificate2 certificate) =>
    [
        Outside(certificate.GetNameInfo(X509NameType.SimpleName, false)), Outside(certificate.GetNameInfo(X509NameType.SimpleName, true)),
        Code(Day(certificate.NotBefore)), Code(Day(certificate.NotAfter)), Code(certificate.Thumbprint),
    ];

    /// <summary>The day in UTC, as ISO 8601 writes it.</summary>
    [return: Technical]
    public static string Day(DateTime time) => time.ToUniversalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static ReadOnlySpan<byte> Trim(ReadOnlySpan<byte> serial)
    {
        int i = 0;
        while (i < serial.Length - 1 && serial[i] == 0) i++;
        return serial[i..];
    }
}
