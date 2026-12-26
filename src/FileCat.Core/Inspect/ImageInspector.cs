using System.Buffers.Binary;
using System.Text;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Metadata;
using FileCat.Core.Resources;
using static FileCat.Core.Inspect.ReportValues;

namespace FileCat.Core.Inspect;

/// <summary>
/// Image inspector (plan §16.1): format, dimensions, depth, animation, color profile, resolution, and EXIF orientation,
/// camera, and date, read from bounded headers without decoding pixels.
/// </summary>
public static class ImageInspector
{
    private const int HeadBytes = 256 * 1024;

    public static InspectionReport? Inspect(IContentSource source, CancellationToken ct)
    {
        var r = new ContentReader(source);
        var b = r.Read(0, HeadBytes);
        string? format = Format(b);
        if (format is null) return null;
        var warnings = new List<LocalizedText>();
        var image = new List<InspectionField> { (InspectMsg.FormatText, Code(format)) };
        List<InspectionField>? tags = null;
        (int Width, int Height)? tiffSize = null;
        if (format == "TIFF") tags = Exif(b, 0, b.Length, out tiffSize);
        if ((ImageHeader.Parse(b, ct) ?? tiffSize) is { } size)
        {
            image.Add(new(InspectMsg.DimensionsText, InspectMsg.WidthAndHeightInPixelsText(size.Width, size.Height)) { Key = InspectionSection.Keys.Dimensions });
            long pixels = (long)size.Width * size.Height;
            image.Add((InspectMsg.PixelsText, pixels < 10_000 ? InspectMsg.PixelCountText(pixels) : InspectMsg.MegapixelsText(pixels / 1_000_000d)));
        }
        else warnings.Add(InspectMsg.DimensionsCouldNotBeReadText);
        var sections = new List<InspectionSection> { new(InspectMsg.ImageText, image) };
        if (tags is { Count: > 0 }) sections.Add(new InspectionSection(InspectMsg.TagsText, tags));
        switch (format)
        {
            case "PNG": Png(b, image, sections, ct); break;
            case "GIF": Gif(b, image, ct); break;
            case "JPEG": Jpeg(b, image, sections, warnings, ct); break;
            case "BMP":
                if (b.Length >= 32) image.Add((InspectMsg.BitsPerPixelText, Plain(U16L(b, 28))));
                break;
            case "WebP": WebP(b, image); break;
        }
        return new InspectionReport(InspectMsg.ImageReportText(format), sections, warnings);
    }

    [FormatIdentifiers]
    private static string? Format(byte[] b)
    {
        if (b.Length >= 8 && b.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return "PNG";
        if (b.Length >= 6 && b[0] == 'G' && b[1] == 'I' && b[2] == 'F') return "GIF";
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "JPEG";
        if (b.Length >= 26 && b[0] == 'B' && b[1] == 'M') return "BMP";
        if (b.Length >= 12 && b.AsSpan(0, 4).SequenceEqual("RIFF"u8) && b.AsSpan(8, 4).SequenceEqual("WEBP"u8)) return "WebP";
        if (b.Length >= 6 && b[0] == 0 && b[1] == 0 && b[2] == 1 && b[3] == 0) return "ICO";
        if (b.Length >= 4 && (b[0] == 'I' && b[1] == 'I' && b[2] == 42 && b[3] == 0 || b[0] == 'M' && b[1] == 'M' && b[2] == 0 && b[3] == 42)) return "TIFF";
        return null;
    }

    private static void Png(byte[] b, List<InspectionField> image, List<InspectionSection> sections, CancellationToken ct)
    {
        if (b.Length >= 29)
        {
            image.Add((InspectMsg.BitDepthText, Plain(b[24])));
            image.Add((InspectMsg.ColorText, b[25] switch
            {
                0 => InspectMsg.GrayscaleText, 2 => Code("RGB"), 3 => InspectMsg.PaletteText, 4 => InspectMsg.GrayscaleWithAlphaText, 6 => InspectMsg.RgbWithAlphaText,
                _ => InspectMsg.UnknownTypeText(b[25]),
            }));
            image.Add((InspectMsg.InterlacedText, b[28] == 1 ? InspectMsg.ValueWithMeaningText(InspectMsg.YesText, Code("Adam7")) : InspectMsg.NoText));
        }
        var text = new List<InspectionField>();
        int at = 8;
        for (int chunks = 0; at + 8 <= b.Length && chunks < 1000; chunks++)
        {
            ct.ThrowIfCancellationRequested();
            int length = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(at)), int.MaxValue);
            string type = Encoding.ASCII.GetString(b, at + 4, 4);
            int data = at + 8;
            switch (type)
            {
                case "acTL" when data + 8 <= b.Length:
                    image.Add((InspectMsg.AnimationText, InspectMsg.FramesOfApngText(BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(data)))));
                    break;
                case "iCCP" when data < b.Length:
                    image.Add((InspectMsg.ColorProfileText, InspectMsg.EmbeddedIccProfileNamedText(Z(b, data, 80))));
                    break;
                case "sRGB":
                    image.Add((InspectMsg.ColorSpaceText, Code("sRGB")));
                    break;
                case "pHYs" when data + 9 <= b.Length && b[data + 8] == 1:
                    image.Add(new(InspectMsg.ResolutionText, InspectMsg.DotsPerInchText(PerInch(b.AsSpan(data)), PerInch(b.AsSpan(data + 4))))
                    { Key = InspectionSection.Keys.Resolution });
                    break;
                case "tEXt" when data < b.Length && text.Count < 10:
                    string key = Z(b, data, 80);
                    int valueAt = data + key.Length + 1;
                    int valueLength = Math.Min(length - key.Length - 1, 200);
                    if (valueLength > 0 && valueAt + valueLength <= b.Length) text.Add((Outside(key), Outside(Printable(Encoding.Latin1.GetString(b, valueAt, valueLength)))));
                    break;
                case "IEND":
                    at = b.Length;
                    continue;
            }
            if (length > b.Length) break;
            at = data + length + 4;
        }
        if (text.Count > 0) sections.Add(new InspectionSection(InspectMsg.TextInImageText, text));
    }

    /// <summary>A count of pixels in a meter, as whole pixels in an inch.</summary>
    private static long PerInch(ReadOnlySpan<byte> perMeter) => (long)Math.Round(BinaryPrimitives.ReadUInt32BigEndian(perMeter) * 0.0254, MidpointRounding.AwayFromZero);

    private static void Gif(byte[] b, List<InspectionField> image, CancellationToken ct)
    {
        image.Add((InspectMsg.VersionText, Outside(Encoding.ASCII.GetString(b, 3, 3))));
        if (b.Length < 13) return;
        int at = 13;
        if ((b[10] & 0x80) != 0) at += 3 << ((b[10] & 7) + 1);
        int frames = 0;
        bool loops = false, cutOff = false;
        while (at < b.Length && frames < 100_000)
        {
            ct.ThrowIfCancellationRequested();
            byte block = b[at];
            if (block == 0x3B) break;
            if (block == 0x21 && at + 2 < b.Length)
            {
                if (b[at + 1] == 0xFF && at + 14 <= b.Length && Encoding.ASCII.GetString(b, at + 3, 11) is "NETSCAPE2.0" or "ANIMEXTS1.0") loops = true;
                at = SkipSubBlocks(b, at + 2);
            }
            else if (block == 0x2C && at + 10 <= b.Length)
            {
                frames++;
                int next = at + 10;
                if ((b[at + 9] & 0x80) != 0) next += 3 << ((b[at + 9] & 7) + 1);
                at = SkipSubBlocks(b, next + 1);
            }
            else break;
            if (at < 0)
            {
                cutOff = true;
                break;
            }
        }
        var counted = cutOff ? InspectMsg.AtLeastFramesCountedText(frames, HeadBytes) : Count(frames);
        image.Add((InspectMsg.FramesText, loops && (frames != 1 || cutOff) ? Fmt.List([counted, InspectMsg.LoopsText], ListKind.Plain) : counted));
    }

    private static int SkipSubBlocks(byte[] b, int at)
    {
        while (at < b.Length)
        {
            int size = b[at];
            if (size == 0) return at + 1;
            at += size + 1;
        }
        return -1;
    }

    private static void Jpeg(byte[] b, List<InspectionField> image, List<InspectionSection> sections, List<LocalizedText> warnings, CancellationToken ct)
    {
        int at = 2;
        bool exifWithoutDisplayedFields = false;
        while (at + 4 <= b.Length)
        {
            ct.ThrowIfCancellationRequested();
            if (b[at] != 0xFF)
            {
                at++;
                continue;
            }
            byte marker = b[at + 1];
            if (marker is 0xD8 or 0x01 or 0xFF || marker is >= 0xD0 and <= 0xD7)
            {
                at += marker == 0xFF ? 1 : 2;
                continue;
            }
            if (marker is 0xD9 or 0xDA) break;
            int length = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(at + 2));
            int data = at + 4;
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC) && data + 6 <= b.Length)
            {
                image.Add(new(InspectMsg.EncodingText, marker switch
                {
                    0xC0 => InspectMsg.PictureEncodingNameText(PictureEncoding.Baseline), 0xC1 => InspectMsg.PictureEncodingNameText(PictureEncoding.ExtendedSequential),
                    0xC2 => InspectMsg.PictureEncodingNameText(PictureEncoding.Progressive), 0xC3 => InspectMsg.PictureEncodingNameText(PictureEncoding.Lossless),
                    _ => Code($"SOF{marker - 0xC0}"),
                })
                { Key = InspectionSection.Keys.Encoding });
                image.Add((InspectMsg.BitsPerSampleText, Plain(b[data])));
                int components = b[data + 5];
                LocalizedText? meaning = components switch { 1 => InspectMsg.GrayscaleText, 3 => InspectMsg.InColorText, 4 => Code("CMYK"), _ => null };
                image.Add((InspectMsg.ComponentsText, meaning is { } known ? InspectMsg.ValueWithMeaningText(Plain(components), known) : Plain(components)));
            }
            else if (marker == 0xE1 && data + 6 <= b.Length && b.AsSpan(data, 6).SequenceEqual("Exif\0\0"u8))
            {
                int tiff = data + 6, end = Math.Min(b.Length, data + length - 2);
                if (!ReadableExifDirectory(b, tiff, end)) warnings.Add(InspectMsg.ExifBlockCouldNotBeReadText);
                else if (Exif(b, tiff, end, out _) is { Count: > 0 } exif) sections.Add(new InspectionSection(Code("EXIF"), exif) { Key = InspectionSection.Keys.Exif });
                else exifWithoutDisplayedFields = true;
            }
            else if (marker == 0xE2 && data + 12 <= b.Length && b.AsSpan(data, 12).SequenceEqual("ICC_PROFILE\0"u8))
            {
                image.Add((InspectMsg.ColorProfileText, InspectMsg.EmbeddedIccProfileText));
            }
            at += 2 + length;
        }
        if (exifWithoutDisplayedFields && !sections.Any(s => s.Key == InspectionSection.Keys.Exif))
            image.Add((Code("EXIF"), InspectMsg.PresentWithoutShownFieldsText));
    }

    private static bool ReadableExifDirectory(byte[] b, int tiff, int end)
    {
        if (tiff < 0 || end > b.Length || tiff + 8 > end) return false;
        bool little = b[tiff] == 'I' && b[tiff + 1] == 'I';
        bool big = b[tiff] == 'M' && b[tiff + 1] == 'M';
        if (!little && !big) return false;
        ushort magic = little ? BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(tiff + 2)) : BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(tiff + 2));
        if (magic != 42) return false;
        uint offset = little ? BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(tiff + 4)) : BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(tiff + 4));
        long ifd = (long)tiff + offset;
        if (offset < 8 || ifd + 2 > end) return false;
        ushort count = little ? BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan((int)ifd)) : BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan((int)ifd));
        return ifd + 2L + 12L * count <= end;
    }

    /// <summary>IFD0 of a TIFF/EXIF block: orientation, camera, and date; for a TIFF file also its dimensions.</summary>
    internal static List<InspectionField> Exif(byte[] b, int tiff, int end, out (int Width, int Height)? size)
    {
        var fields = new List<InspectionField>();
        size = null;
        int width = 0, height = 0;
        if (tiff + 8 > end) return fields;
        bool little = b[tiff] == 'I';
        ushort U16(int at) => at + 2 <= end ? little ? BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at)) : BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(at)) : (ushort)0;
        uint U32(int at) => at + 4 <= end ? little ? BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at)) : BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(at)) : 0;
        long ifd = tiff + U32(tiff + 4);
        if (ifd + 2 > end) return fields;
        int count = Math.Min((int)U16((int)ifd), 256);
        for (int i = 0; i < count; i++)
        {
            int e = (int)ifd + 2 + i * 12;
            if (e + 12 > end) break;
            ushort tag = U16(e), type = U16(e + 2);
            uint n = U32(e + 4);
            string Ascii()
            {
                long at = n <= 4 ? e + 8 : (long)tiff + U32(e + 8);
                int len = (int)Math.Min(n, 128);
                return type == 2 && at >= 0 && at + len <= end ? Printable(Encoding.ASCII.GetString(b, (int)at, len).TrimEnd('\0', ' ')) : "";
            }
            void Add(LocalizedText name, string value)
            {
                if (value.Length > 0) fields.Add((name, Outside(value)));
            }
            int Number() => type == 3 ? U16(e + 8) : (int)Math.Min(U32(e + 8), int.MaxValue);
            switch (tag)
            {
                case 0x0100: width = Number(); break;
                case 0x0101: height = Number(); break;
                case 0x0112:
                    var orientation = (ExifOrientation)U16(e + 8);
                    fields.Add(new(InspectMsg.OrientationText, Enum.IsDefined(orientation) ? InspectMsg.ExifOrientationNameText(orientation) : InspectMsg.UnknownValueText((int)orientation))
                    { Key = InspectionSection.Keys.Orientation });
                    break;
                case 0x010F: Add(InspectMsg.CameraMakerText, Ascii()); break;
                case 0x0110: Add(InspectMsg.CameraModelText, Ascii()); break;
                case 0x0132: Add(InspectMsg.DateText, Ascii()); break;
                case 0x0131: Add(InspectMsg.SoftwareText, Ascii()); break;
            }
        }
        if (width > 0 && height > 0) size = (width, height);
        return fields;
    }

    private static void WebP(byte[] b, List<InspectionField> image)
    {
        if (b.Length < 16) return;
        string chunk = Encoding.ASCII.GetString(b, 12, 4);
        image.Add(new(InspectMsg.EncodingText, chunk switch
        {
            "VP8 " => InspectMsg.PictureEncodingNameText(PictureEncoding.Lossy), "VP8L" => InspectMsg.PictureEncodingNameText(PictureEncoding.Lossless),
            "VP8X" => InspectMsg.PictureEncodingNameText(PictureEncoding.Extended), _ => Outside(chunk),
        })
        { Key = InspectionSection.Keys.Encoding });
        if (chunk == "VP8X" && b.Length >= 21)
        {
            byte flags = b[20];
            if ((flags & 0x02) != 0) image.Add((InspectMsg.AnimationText, InspectMsg.YesText));
            if ((flags & 0x10) != 0) image.Add((InspectMsg.AlphaText, InspectMsg.YesText));
            if ((flags & 0x20) != 0) image.Add((InspectMsg.ColorProfileText, InspectMsg.EmbeddedIccProfileText));
            if ((flags & 0x08) != 0) image.Add((Code("EXIF"), InspectMsg.PresentText));
        }
    }

    private static ushort U16L(byte[] b, int at) => at + 2 <= b.Length ? BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at)) : (ushort)0;

    private static string Z(byte[] b, int at, int max)
    {
        int end = Array.IndexOf(b, (byte)0, at, Math.Min(max, b.Length - at));
        return Printable(Encoding.Latin1.GetString(b, at, (end < 0 ? Math.Min(max, b.Length - at) : end - at)));
    }

    private static string Printable(string s) => new(s.Select(c => char.IsControl(c) ? '?' : c).ToArray());
}

/// <summary>How a JPEG or a WebP file stores its picture.</summary>
internal enum PictureEncoding { Baseline, ExtendedSequential, Progressive, Lossless, Lossy, Extended }

/// <summary>How a program must turn a picture before it shows it, by the number of the EXIF field.</summary>
internal enum ExifOrientation
{
    Normal = 1, MirroredHorizontally, Rotated180, MirroredVertically, MirroredHorizontallyRotated270, Rotated90, MirroredHorizontallyRotated90, Rotated270,
}
