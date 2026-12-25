using System.Buffers.Binary;
using System.Text;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Localization;

namespace FileCat.Archives.Cab;

internal sealed record HostCabinet(long Offset, long Length, string Name, LocalizedText Details);
internal sealed record PeCabinetList(IReadOnlyList<HostCabinet> Cabinets, bool Cut);

internal static class PeCabinetLocator
{
    internal const int MaxHeaderOffset = 1_048_576;
    internal const int MaxSections = 96;
    internal const int MaxResourceEntries = 25_000;
    internal const int MaxOverlayScan = 16_777_216;
    internal const int ScanBufferBytes = 65_536;
    [Technical] private const string RawDataType = "RCDATA";

    private readonly record struct Section(long VirtualAddress, long RawStart, long RawSize);
    private readonly record struct ResourcePart(string Text, int? Id)
    {
        internal static ResourcePart Empty => new("", null);
    }
    private readonly record struct ResourceVisit(uint Relative, int Level, ResourcePart Type, ResourcePart Name,
        ResourcePart Language, bool Data);

    internal static PeCabinetList Find(ICabSource source, HostBudget budget, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(budget);
        ct.ThrowIfCancellationRequested();
        var cabinets = new List<HostCabinet>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var read = new BudgetedSource(source, budget);
        bool cut = false, resourcesCut = false;
        try
        {
            if (source.Length < 64) return new(cabinets, false);
            byte[] dos = Read(read, 0, 64);
            if (!dos.AsSpan(0, 2).SequenceEqual("MZ"u8)) return new(cabinets, false);
            long peAt = U32(dos.AsSpan(0x3c));
            if (peAt > MaxHeaderOffset || !Fits(peAt, 24, source.Length)) return new(cabinets, false);
            byte[] coff = Read(read, peAt, 24);
            if (!coff.AsSpan(0, 4).SequenceEqual("PE\0\0"u8)) return new(cabinets, false);
            int sectionCount = U16(coff.AsSpan(6));
            int optionalBytes = U16(coff.AsSpan(20));
            long optionalAt = peAt + 24;
            long sectionAt = optionalAt + optionalBytes;
            if (sectionCount > MaxSections || !Fits(optionalAt, optionalBytes, source.Length) ||
                !Fits(sectionAt, sectionCount * 40L, source.Length)) return new(cabinets, false);
            byte[] optional = Read(read, optionalAt, optionalBytes);
            if (optional.Length < 2) return new(cabinets, false);
            int magic = U16(optional);
            int countAt = magic switch { 0x10b => 92, 0x20b => 108, _ => -1 };
            if (countAt < 0 || countAt + 4 > optional.Length) return new(cabinets, false);
            uint directoryCount = U32(optional.AsSpan(countAt));
            int directoryAt = countAt + 4;
            byte[] rawSections = Read(read, sectionAt, sectionCount * 40);
            var sections = new Section[sectionCount];
            long overlayStart = sectionAt + sectionCount * 40L;
            for (int i = 0; i < sectionCount; i++)
            {
                ReadOnlySpan<byte> part = rawSections.AsSpan(i * 40, 40);
                long rawStart = U32(part[20..]), rawSize = U32(part[16..]);
                if (!Fits(rawStart, rawSize, source.Length)) return new(cabinets, false);
                sections[i] = new(U32(part[12..]), rawStart, rawSize);
                overlayStart = Math.Max(overlayStart, rawStart + rawSize);
            }

            long overlayEnd = source.Length;
            if (directoryCount > 4 && directoryAt + 5 * 8 <= optional.Length)
            {
                long certificateAt = U32(optional.AsSpan(directoryAt + 4 * 8));
                long certificateBytes = U32(optional.AsSpan(directoryAt + 4 * 8 + 4));
                if (certificateAt >= overlayStart && Fits(certificateAt, certificateBytes, source.Length))
                    overlayEnd = certificateAt;
            }

            if (directoryCount > 2 && directoryAt + 3 * 8 <= optional.Length)
            {
                long resourceRva = U32(optional.AsSpan(directoryAt + 2 * 8));
                long resourceBytes = U32(optional.AsSpan(directoryAt + 2 * 8 + 4));
                if (resourceBytes >= 16 && TryMap(sections, resourceRva, resourceBytes, out long resourceAt))
                    SearchResources(read, budget, ct, sections, resourceAt, resourceBytes, cabinets, names, ref cut, ref resourcesCut);
            }
            // A resource walk that reached its entry limit is incomplete, but the overlay is an independent step
            // (EMBEDDED_AND_SIGNATURES §2.2): only a full list or an exhausted budget stops it.
            if (!cut && overlayStart < overlayEnd)
                SearchOverlay(read, budget, ct, overlayStart, overlayEnd, cabinets, names, ref cut);
        }
        catch (HostBudgetEndException)
        {
            cut = true;
        }
        return new(cabinets, cut || resourcesCut);
    }

    private static void SearchResources(BudgetedSource read, HostBudget budget, CancellationToken ct,
        Section[] sections, long baseAt, long length, List<HostCabinet> cabinets, HashSet<string> names, ref bool cut,
        ref bool entriesCut)
    {
        long end = baseAt + length;
        var visited = new HashSet<(uint, int)>();
        var ranges = new HashSet<(long, long)>();
        var pending = new Stack<ResourceVisit>();
        pending.Push(new(0, 0, ResourcePart.Empty, ResourcePart.Empty, ResourcePart.Empty, false));
        int entries = 0;
        bool entryLimitReached = false;
        while (pending.Count != 0 && !cut)
        {
            ct.ThrowIfCancellationRequested();
            var visit = pending.Pop();
            if (visit.Data)
            {
                if (!Fits(baseAt + visit.Relative, 16, end)) continue;
                byte[] data = Read(read, baseAt + visit.Relative, 16);
                long rva = U32(data), size = U32(data.AsSpan(4));
                if (size < CabFormat.HeaderBytes || !TryMap(sections, rva, size, out long position) ||
                    !ranges.Add((position, size))) continue;
                if (!CabHeader.LooksLikeCabinet(Read(read, position, 26))) continue;
                if (!budget.TryCandidate()) throw new HostBudgetEndException();
                if (!TryCabinet(read, ct, position, size, resource: true, out long extent)) continue;
                if (cabinets.Count == HostBudget.MaxCabinets) { cut = true; break; }
                // l10n: technical (a part of the cabinet's file name)
                string type = visit.Type.Id is 10 ? RawDataType : visit.Type.Id is int id ? $"TYPE{id}" : Safe(visit.Type.Text);
                var typeDetails = visit.Type.Id is 10 ? LocalizedText.Of(MessageArg.Code(RawDataType)) : visit.Type.Id is int number
                    ? CabMsg.ResourceTypeText(number) : LocalizedText.Of(MessageArg.Name(CabTexts.ShortName(visit.Type.Text)));
                string name = visit.Name.Id is int nameId ? $"#{nameId}" : Safe(visit.Name.Text);
                string language = visit.Language.Id?.ToString() ?? Safe(visit.Language.Text);
                var details = CabMsg.ResourceDetailsText(typeDetails, CabTexts.ShortName(visit.Name.Text), language); // CAB-H-10
                Add(cabinets, names, position, extent, $"{type}-{name}-{language}.cab", details);
                continue;
            }
            if (!visited.Add((visit.Relative, visit.Level)) || !Fits(baseAt + visit.Relative, 16, end)) continue;
            byte[] header = Read(read, baseAt + visit.Relative, 16);
            int named = U16(header.AsSpan(12));
            int count = named + U16(header.AsSpan(14));
            long tableAt = baseAt + visit.Relative + 16;
            if (!Fits(tableAt, count * 8L, end)) continue;
            if (count == 0) continue;
            int take = Math.Min(count, MaxResourceEntries - entries);
            if (take == 0) { entriesCut = true; break; }
            if (take != count) entryLimitReached = true;
            byte[] table = Read(read, tableAt, take * 8);
            entries += take;
            for (int i = take - 1; i >= 0; i--)
            {
                ReadOnlySpan<byte> entry = table.AsSpan(i * 8, 8);
                uint first = U32(entry), second = U32(entry[4..]);
                ResourcePart part;
                if (i < named)
                {
                    if ((first & 0x80000000) == 0 || !TryResourceName(read, baseAt, end, first & 0x7fffffff, out string text))
                        continue;
                    part = new(text, null);
                }
                else part = new($"#{first & 0xffff}", (int)(first & 0xffff));
                ResourcePart type = visit.Level == 0 ? part : visit.Type;
                ResourcePart name = visit.Level == 1 ? part : visit.Name;
                ResourcePart language = visit.Level == 2 ? part : visit.Language;
                bool subdirectory = (second & 0x80000000) != 0;
                uint relative = second & 0x7fffffff;
                if (visit.Level < 2 && subdirectory)
                    pending.Push(new(relative, visit.Level + 1, type, name, language, false));
                else if (visit.Level == 2 && !subdirectory)
                    pending.Push(new(relative, 3, type, name, language, true));
            }
        }
        if (entryLimitReached) entriesCut = true;
    }

    private static void SearchOverlay(BudgetedSource read, HostBudget budget, CancellationToken ct,
        long start, long end, List<HostCabinet> cabinets, HashSet<string> names, ref bool cut)
    {
        long position = start, scanned = 0;
        while (position < end && scanned < MaxOverlayScan && !cut)
        {
            ct.ThrowIfCancellationRequested();
            int count = (int)Math.Min(ScanBufferBytes, Math.Min(end - position, MaxOverlayScan - scanned + 3));
            byte[] buffer = Read(read, position, count);
            if (count < 4) { scanned += count; position += count; break; }
            bool moved = false;
            int index = 0;
            int maxStart = (int)Math.Min(count - 4, MaxOverlayScan - scanned - 1);
            for (; index <= maxStart; index++)
            {
                if (!buffer.AsSpan(index, 4).SequenceEqual("MSCF"u8)) continue;
                long hit = position + index;
                if (!Fits(hit, 26, end) || !CabHeader.LooksLikeCabinet(Read(read, hit, 26))) continue;
                if (!budget.TryCandidate()) throw new HostBudgetEndException();
                if (!TryCabinet(read, ct, hit, end - hit, resource: false, out long extent)) continue;
                if (cabinets.Count == HostBudget.MaxCabinets) { cut = true; return; }
                Add(cabinets, names, hit, extent, $"overlay-{hit:X8}.cab", CabMsg.AppendedDataText(hit)); // CAB-H-11
                scanned += index;
                position = hit + extent;
                moved = true;
                break;
            }
            if (moved) continue;
            long advance = Math.Min(count - 3, MaxOverlayScan - scanned);
            position += advance;
            scanned += advance;
        }
        if (position < end && scanned == MaxOverlayScan) cut = true;
    }

    private static bool TryCabinet(BudgetedSource read, CancellationToken ct, long start, long available,
        bool resource, out long extent)
    {
        extent = 0;
        ct.ThrowIfCancellationRequested();
        if (available < CabFormat.HeaderBytes) return false;
        byte[] head = Read(read, start, CabFormat.HeaderBytes);
        long declared = U32(head.AsSpan(8));
        if (declared < CabFormat.HeaderBytes || declared > available) return false;
        try
        {
            var header = CabHeader.Read(read, start, start + (resource ? available : declared), ct);
            if (header.FileTableDamage is not null || header.Files.Count != header.DeclaredFileCount ||
                header.FileTableEnd > declared || CabRules.DamagedRuns(header, declared).Any(value => value) ||
                header.Folders.Any(folder => folder.CoffCabStart > declared ||
                    folder.CCFData != 0 && folder.CoffCabStart == declared)) return false;
            extent = resource ? available : declared;
            if (!resource)
            {
                ReadOnlySpan<byte> reserve = header.HeaderReserve.Span;
                if ((header.Flags & CabFormat.HasReserve) != 0 && reserve.Length >= 20 &&
                    reserve[..4].SequenceEqual("\0\0\u0010\0"u8))
                {
                    long signatureAt = U32(reserve[4..]);
                    long signatureBytes = U32(reserve[8..]);
                    if (signatureAt == declared && signatureBytes is >= 2 and <= CabSignatureLocator.MaxBytes &&
                        signatureBytes <= available - declared) extent += signatureBytes;
                }
            }
            return true;
        }
        catch (InvalidDataException) { return false; }
        catch (EndOfStreamException) { return false; }
    }

    private static bool TryResourceName(BudgetedSource read, long baseAt, long end, uint relative, out string name)
    {
        name = "";
        if (!Fits(baseAt + relative, 2, end)) return false;
        byte[] header = Read(read, baseAt + relative, 2);
        int units = U16(header);
        if (!Fits(baseAt + relative + 2, units * 2L, end)) return false;
        int retained = Math.Min(units, HostBudget.NamePartChars);
        name = Encoding.Unicode.GetString(Read(read, baseAt + relative + 2, retained * 2));
        return true;
    }

    private static bool TryMap(Section[] sections, long rva, long size, out long offset)
    {
        foreach (var section in sections)
        {
            long local = rva - section.VirtualAddress;
            if (local < 0 || local > section.RawSize || size > section.RawSize - local) continue;
            offset = section.RawStart + local;
            return true;
        }
        offset = 0;
        return false;
    }

    private static string Safe(string text)
    {
        Span<char> chars = stackalloc char[Math.Min(text.Length, HostBudget.NamePartChars)];
        for (int i = 0; i < chars.Length; i++)
        {
            char value = text[i];
            chars[i] = value is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '-'
                ? value : '_';
        }
        return new string(chars);
    }

    private static void Add(List<HostCabinet> cabinets, HashSet<string> names, long start, long length,
        [Technical] string proposed, LocalizedText details)
    {
        string name = proposed;
        for (int suffix = 2; !names.Add(name); suffix++)
            name = proposed[..^4] + $" ({suffix}).cab"; // l10n: technical (a file name)
        cabinets.Add(new(start, length, name, details));
    }

    private static bool Fits(long start, long size, long limit) => start >= 0 && size >= 0 &&
        start <= limit && size <= limit - start;
    private static byte[] Read(BudgetedSource source, long offset, int length)
    {
        byte[] bytes = new byte[length];
        source.ReadExactly(offset, bytes);
        return bytes;
    }
    private static ushort U16(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt16LittleEndian(bytes);
    private static uint U32(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32LittleEndian(bytes);

    private sealed class HostBudgetEndException : IOException { }

    private sealed class BudgetedSource(ICabSource source, HostBudget budget) : ICabSource
    {
        public long Length => source.Length;
        public void ReadExactly(long offset, Span<byte> buffer)
        {
            if (!Fits(offset, buffer.Length, source.Length)) throw Fault.New<InvalidDataException>(CabMsg.PeRangeLiesOutsideFileText);
            if (!budget.TryRead(buffer.Length)) throw new HostBudgetEndException();
            source.ReadExactly(offset, buffer);
        }
    }
}
