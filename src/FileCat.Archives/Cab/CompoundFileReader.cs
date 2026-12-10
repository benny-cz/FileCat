using System.Buffers.Binary;
using System.Text;
using FileCat.Core.Archives.Cab;

namespace FileCat.Archives.Cab;

internal sealed record CompoundStreamEntry(string RawName, uint StartSector, long Size);
internal sealed record CompoundStreamDescriptor(uint[] Chain, long Size, bool Mini);

internal sealed class NotAnInstallerPackageException() : IOException("Not a Windows Installer package.");

internal sealed class CompoundFileReader : IDisposable
{
    internal const int MaxEntries = 16_384;
    internal const int MaxFatSectors = 65_536;
    internal const int FatCacheSectors = 64;
    internal const int MaxChainSectors = 4_194_304;
    private const uint End = 0xffff_fffe;
    private const uint Free = 0xffff_ffff;
    private const uint Fat = 0xffff_fffd;
    private const uint Difat = 0xffff_fffc;
    private const int MiniSectorBytes = 64;
    private const int MiniCutoff = 4096;
    private static readonly Guid InstallerClass = new("000C1084-0000-0000-C000-000000000046");

    private readonly ICabSource source;
    private readonly HostBudget budget;
    private readonly int sectorSize;
    private readonly uint[] fatSectors;
    private readonly Dictionary<uint, (byte[] Bytes, LinkedListNode<uint> Node)> fatCache = [];
    private readonly LinkedList<uint> fatAge = [];
    private readonly uint miniStart;
    private readonly uint miniCount;
    private readonly uint rootStart;
    private readonly long rootSize;
    private uint[]? miniFatChain;
    private bool miniStateFailed;
    private uint[]? rootChain;
    private readonly List<CompoundStreamDescriptor> retained = [];
    private bool disposed;

    private CompoundFileReader(ICabSource source, HostBudget budget, int sectorSize, uint[] fatSectors,
        uint miniStart, uint miniCount, uint rootStart, long rootSize, Guid rootClass,
        IReadOnlyList<CompoundStreamEntry> rootStreams)
    {
        this.source = source;
        this.budget = budget;
        this.sectorSize = sectorSize;
        this.fatSectors = fatSectors;
        this.miniStart = miniStart;
        this.miniCount = miniCount;
        this.rootStart = rootStart;
        this.rootSize = rootSize;
        RootClassId = rootClass;
        RootStreams = rootStreams;
    }

    internal Guid RootClassId { get; }
    internal IReadOnlyList<CompoundStreamEntry> RootStreams { get; }

    internal static CompoundFileReader Open(ICabSource source, HostBudget budget, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(budget);
        if (source.Length < 512) throw Damaged("The compound-file header is cut short.");
        byte[] head = Read(source, budget, 0, 512);
        ReadOnlySpan<byte> signature = [0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1];
        if (!head.AsSpan(0, 8).SequenceEqual(signature))
            throw Damaged("The compound-file signature is missing.");
        ushort version = U16(head.AsSpan(26));
        ushort shift = U16(head.AsSpan(30));
        if (version is not (3 or 4) || U16(head.AsSpan(28)) != 0xfffe ||
            shift != (version == 3 ? 9 : 12) || U16(head.AsSpan(32)) != 6 || U32(head.AsSpan(56)) != MiniCutoff)
            throw Damaged("The compound-file header has unsupported sector settings.");
        int sectorSize = 1 << shift;
        long physicalSectors = Math.Max(0, source.Length / sectorSize - 1);
        uint declaredFat = U32(head.AsSpan(44)), declaredDifat = U32(head.AsSpan(72));
        int difatSlots = sectorSize / 4 - 1;
        int maxDifat = (MaxFatSectors - 109 + difatSlots - 1) / difatSlots;
        if (declaredFat > MaxFatSectors || declaredDifat > maxDifat)
            throw Damaged("The compound-file allocation table is too large.");

        var fat = new List<uint>((int)declaredFat);
        var seenFat = new HashSet<uint>();
        void AddFat(uint index)
        {
            if (index == Free) return;
            if (index >= Difat || index >= physicalSectors || !seenFat.Add(index))
                throw Damaged("The compound-file FAT sector is invalid.");
            fat.Add(index);
            if (fat.Count > MaxFatSectors) throw Damaged("The compound-file FAT is too large.");
        }
        for (int i = 0; i < 109; i++) AddFat(U32(head.AsSpan(76 + 4 * i)));
        uint nextDifat = U32(head.AsSpan(68));
        var seenDifat = new HashSet<uint>();
        for (uint i = 0; i < declaredDifat; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (nextDifat >= Difat || nextDifat >= physicalSectors || !seenDifat.Add(nextDifat))
                throw Damaged("The compound-file DIFAT chain is invalid.");
            Step(budget);
            byte[] bytes = Read(source, budget, ((long)nextDifat + 1) * sectorSize, sectorSize);
            for (int slot = 0; slot < difatSlots; slot++) AddFat(U32(bytes.AsSpan(slot * 4)));
            nextDifat = U32(bytes.AsSpan(difatSlots * 4));
        }
        if (nextDifat != End || fat.Count != declaredFat)
            throw Damaged("The compound-file FAT count or DIFAT chain differs from its header.");

        // The directory is bounded before its flat array is allocated. FAT sectors are cached on demand.
        var file = new CompoundFileReader(source, budget, sectorSize, fat.ToArray(),
            U32(head.AsSpan(60)), U32(head.AsSpan(64)), 0, 0, Guid.Empty, []);
        try
        {
            byte[] directory = file.ReadDirectory(U32(head.AsSpan(48)), ct);
            if (directory.Length < 128) throw Damaged("The compound-file directory is empty.");
            var root = directory.AsSpan(0, 128);
            if (root[66] != 5 || new Guid(root.Slice(80, 16)) != InstallerClass)
                throw new NotAnInstallerPackageException();
            uint rootStart = U32(root[116..]);
            long rootSize = version == 3 ? U32(root[120..]) : CheckedLength(U64(root[120..]));
            Guid rootClass = new(root.Slice(80, 16));
            IReadOnlyList<CompoundStreamEntry> streams = ReadRootStreams(directory, version, ct);
            return new CompoundFileReader(source, budget, sectorSize, fat.ToArray(),
                U32(head.AsSpan(60)), U32(head.AsSpan(64)), rootStart, rootSize, rootClass, streams);
        }
        finally { file.Dispose(); }
    }

    private byte[] ReadDirectory(uint first, CancellationToken ct)
    {
        int maxSectors = MaxEntries * 128 / sectorSize + 1;
        using var result = new MemoryStream(Math.Min(MaxEntries * 128, sectorSize * 4));
        var seen = new HashSet<uint>();
        uint sector = first;
        for (int i = 0; sector != End; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (i == maxSectors || !seen.Add(sector)) throw Damaged("The compound-file directory chain is too long or loops.");
            Step(budget);
            byte[] bytes = ReadSector(sector, true);
            result.Write(bytes);
            sector = NextFat(sector);
        }
        if (result.Length / 128 > MaxEntries)
            throw Damaged("The compound-file directory has more than 16,384 entries.");
        return result.ToArray();
    }

    private static IReadOnlyList<CompoundStreamEntry> ReadRootStreams(byte[] directory, ushort version,
        CancellationToken ct)
    {
        int count = directory.Length / 128;
        uint first = U32(directory.AsSpan(76));
        var pending = new Stack<uint>();
        var seen = new HashSet<uint>();
        var streams = new List<CompoundStreamEntry>();
        if (first != Free) pending.Push(first);
        while (pending.Count != 0)
        {
            ct.ThrowIfCancellationRequested();
            uint index = pending.Pop();
            if (index >= count) throw Damaged("A compound-file sibling points outside the directory.");
            if (!seen.Add(index)) continue;
            ReadOnlySpan<byte> entry = directory.AsSpan(checked((int)index * 128), 128);
            uint right = U32(entry[72..]), left = U32(entry[68..]);
            if (right != Free) pending.Push(right);
            if (left != Free) pending.Push(left);
            if (entry[66] != 2) continue;
            int nameBytes = U16(entry[64..]);
            if (nameBytes is < 2 or > 64 || (nameBytes & 1) != 0 ||
                U16(entry.Slice(nameBytes - 2, 2)) != 0)
                throw Damaged("A compound-file stream name is invalid.");
            string name = Encoding.Unicode.GetString(entry[..(nameBytes - 2)]);
            long size = version == 3 ? U32(entry[120..]) : CheckedLength(U64(entry[120..]));
            streams.Add(new(name, U32(entry[116..]), size));
        }
        return streams;
    }

    internal Stream OpenStream(CompoundStreamEntry entry, CancellationToken ct) => OpenStream(entry, ct, true);

    internal Stream OpenStream(CompoundStreamEntry entry, CancellationToken ct, bool budgetedReads)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        bool mini = entry.Size < MiniCutoff;
        uint[] chain = mini ? BuildMiniChain(entry.StartSector, entry.Size, ct) :
            BuildPhysicalChain(entry.StartSector, entry.Size, ct);
        return new CfbStream(this, chain, entry.Size, mini, budgetedReads, ownsIndices: true);
    }

    internal CompoundStreamDescriptor RetainStream(CompoundStreamEntry entry, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        bool mini = entry.Size < MiniCutoff;
        uint[] chain = mini ? BuildMiniChain(entry.StartSector, entry.Size, ct) :
            BuildPhysicalChain(entry.StartSector, entry.Size, ct);
        int unit = mini ? MiniSectorBytes : sectorSize;
        long required = entry.Size / unit + (entry.Size % unit == 0 ? 0 : 1);
        bool incomplete = chain.LongLength != required;
        if (mini && !incomplete)
        {
            long available = rootChain!.LongLength * sectorSize;
            for (int i = 0; i < chain.Length; i++)
            {
                long bytes = Math.Min(MiniSectorBytes, entry.Size - (long)i * MiniSectorBytes);
                if (chain[i] * (long)MiniSectorBytes + bytes > available)
                {
                    incomplete = true;
                    break;
                }
            }
        }
        if (incomplete)
        {
            budget.ReleaseIndices(chain.Length);
            throw Damaged("A compound-file stream ends before its declared size.");
        }
        var descriptor = new CompoundStreamDescriptor(chain, entry.Size, mini);
        retained.Add(descriptor);
        return descriptor;
    }

    internal Stream OpenStream(CompoundStreamDescriptor descriptor, bool budgetedReads = false) =>
        new CfbStream(this, descriptor.Chain, descriptor.Size, descriptor.Mini, budgetedReads, ownsIndices: false);

    /// <summary>Gives back a retained descriptor that was not kept (a stream that proved not to be a cabinet).</summary>
    internal void Release(CompoundStreamDescriptor descriptor)
    {
        if (retained.Remove(descriptor)) budget.ReleaseIndices(descriptor.Chain.Length);
    }

    /// <summary>Whether a stream is a cabinet candidate: its first 26 bytes satisfy
    /// <see cref="CabHeader.LooksLikeCabinet"/>. They are read from its first sector or mini sector (64 bytes) without
    /// building its chain, so a stream that is no candidate costs no chain and, after the limit of 64 cabinets, does
    /// not count as a candidate that remained (E-02, E-06).</summary>
    internal bool StartsLikeCabinet(CompoundStreamEntry entry, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        const int prefix = 26;
        if (entry.Size < prefix) return false;
        long physical;
        if (entry.Size < MiniCutoff)
        {
            EnsureMiniState(ct);
            long rootOffset = entry.StartSector * (long)MiniSectorBytes;
            if (entry.StartSector >= miniFatChain!.Length * (long)sectorSize / 4 || rootOffset + prefix > rootSize)
                return false;
            long rootIndex = rootOffset / sectorSize;
            if (rootIndex >= rootChain!.Length) return false;
            physical = PhysicalOffset(rootChain[rootIndex]) + rootOffset % sectorSize;
        }
        else
        {
            if (!SectorFits(entry.StartSector)) return false;
            physical = PhysicalOffset(entry.StartSector);
        }
        Span<byte> head = stackalloc byte[prefix];
        ReadPhysical(physical, head, true);
        return CabHeader.LooksLikeCabinet(head);
    }

    private uint[] BuildMiniChain(uint start, long size, CancellationToken ct)
    {
        EnsureMiniState(ct);
        long addressable = Math.Min(miniFatChain!.Length * (long)sectorSize / 4,
            rootSize / MiniSectorBytes + (rootSize % MiniSectorBytes == 0 ? 0 : 1));
        return BuildChain(start, size, MiniSectorBytes, NextMini, index => index < addressable, addressable, ct);
    }

    private uint[] BuildPhysicalChain(uint start, long size, CancellationToken ct) =>
        BuildChain(start, size, sectorSize, NextFat, index => SectorFits(index), source.Length / sectorSize - 1, ct);

    private uint[] BuildChain(uint start, long size, int unit, Func<uint, uint> next,
        Func<uint, bool> valid, long addressable, CancellationToken ct)
    {
        long required = size / unit + (size % unit == 0 ? 0 : 1);
        if (required > MaxChainSectors || required > HostBudget.MaxRetainedIndices)
            throw Damaged("A compound-file chain exceeds its limit.");
        if (required == 0) return [];
        // Nothing is sized from the declared length before it is checked against the file: a chain longer than
        // the units the file can address, or one that starts outside them, cannot be complete (E-03).
        if (required > addressable || !valid(start))
            throw Damaged("A compound-file stream does not fit its allocation space.");
        if (!budget.TryRetainIndices((int)required)) throw new IOException("The compound-file index budget is exhausted.");
        try
        {
            uint[] result = new uint[(int)required];
            // Floyd's cycle check: `current` is the tortoise, `fast` the hare.
            uint current = start, fast = start;
            for (int i = 0; i < result.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (!valid(current)) throw Damaged("A compound-file chain points outside its allocation space.");
                Step(budget);
                result[i] = current;
                if (i == result.Length - 1)
                {
                    Step(budget);
                    if (next(current) == current) throw Damaged("A compound-file stream chain loops.");
                    break;
                }
                current = next(current);
                if (current == End)
                {
                    Array.Resize(ref result, i + 1);
                    budget.ReleaseIndices((int)required - result.Length);
                    break;
                }
                fast = Advance(Advance(fast, next, budget), next, budget);
                if (current == fast) throw Damaged("A compound-file stream chain loops.");
            }
            return result;
        }
        catch
        {
            budget.ReleaseIndices((int)required);
            throw;
        }
    }

    private static uint Advance(uint current, Func<uint, uint> next, HostBudget budget)
    {
        if (current == End) return End;
        Step(budget);
        return next(current);
    }

    private void EnsureMiniState(CancellationToken ct)
    {
        // A root mini stream or mini FAT that failed once is not rebuilt for every later mini stream.
        if (miniStateFailed) throw Damaged("The compound-file mini streams are unusable.");
        try
        {
            if (rootChain is null) rootChain = BuildPhysicalChain(rootStart, rootSize, ct);
            if (miniFatChain is not null) return;
            if (miniCount > MaxChainSectors || miniCount > source.Length / sectorSize)
                throw Damaged("The compound-file mini FAT is too large.");
            miniFatChain = BuildPhysicalChain(miniStart, checked((long)miniCount * sectorSize), ct);
        }
        catch (InvalidDataException)
        {
            miniStateFailed = true;
            throw;
        }
    }

    private uint NextMini(uint miniSector)
    {
        if (miniFatChain is null || miniSector >= miniFatChain.Length * (long)sectorSize / 4)
            throw Damaged("A mini-sector has no mini FAT entry.");
        long entryAt = miniSector * 4L;
        uint fatSector = miniFatChain[entryAt / sectorSize];
        Span<byte> bytes = stackalloc byte[4];
        ReadPhysical(PhysicalOffset(fatSector) + entryAt % sectorSize, bytes, true);
        uint next = U32(bytes);
        if (next is Fat or Difat or Free) throw Damaged("A mini FAT entry is not a data sector.");
        if (next != End && next >= miniFatChain.Length * (long)sectorSize / 4)
            throw Damaged("A mini FAT entry points outside the mini FAT.");
        return next;
    }

    private uint NextFat(uint sector)
    {
        if (!SectorFits(sector)) throw Damaged("A compound-file chain points outside the file.");
        int entriesPerSector = sectorSize / 4;
        long table = sector / (long)entriesPerSector;
        if (table >= fatSectors.Length) throw Damaged("A sector has no FAT entry.");
        uint fatSector = fatSectors[table];
        byte[] bytes = CachedFat(fatSector);
        uint next = U32(bytes.AsSpan((int)(sector % entriesPerSector) * 4));
        if (next is Fat or Difat or Free) throw Damaged("A FAT entry is not a data sector.");
        if (next != End && !SectorFits(next)) throw Damaged("A FAT entry points outside the file.");
        return next;
    }

    private byte[] CachedFat(uint index)
    {
        if (fatCache.TryGetValue(index, out var hit))
        {
            fatAge.Remove(hit.Node);
            fatAge.AddFirst(hit.Node);
            return hit.Bytes;
        }
        byte[] bytes = ReadSector(index, true);
        if (fatCache.Count == FatCacheSectors)
        {
            uint old = fatAge.Last!.Value;
            fatAge.RemoveLast();
            fatCache.Remove(old);
        }
        var node = fatAge.AddFirst(index);
        fatCache.Add(index, (bytes, node));
        return bytes;
    }

    private byte[] ReadSector(uint index, bool charge)
    {
        byte[] bytes = new byte[sectorSize];
        ReadPhysical(PhysicalOffset(index), bytes, charge);
        return bytes;
    }

    private long PhysicalOffset(uint sector)
    {
        if (!SectorFits(sector)) throw Damaged("A compound-file sector is outside the file.");
        return ((long)sector + 1) * sectorSize;
    }

    private bool SectorFits(uint sector) => sector < Difat && sector < (source.Length / sectorSize - 1);

    private void ReadPhysical(long offset, Span<byte> buffer, bool charge)
    {
        if (offset < 0 || offset > source.Length || buffer.Length > source.Length - offset)
            throw Damaged("A compound-file read is outside the file.");
        if (charge && !budget.TryRead(buffer.Length)) throw new IOException("The compound-file read budget is exhausted.");
        source.ReadExactly(offset, buffer);
    }

    private static byte[] Read(ICabSource source, HostBudget budget, long offset, int bytes)
    {
        if (offset < 0 || offset > source.Length || bytes > source.Length - offset)
            throw Damaged("A compound-file read is outside the file.");
        if (!budget.TryRead(bytes)) throw new IOException("The compound-file read budget is exhausted.");
        byte[] data = new byte[bytes];
        source.ReadExactly(offset, data);
        return data;
    }

    private static void Step(HostBudget budget)
    {
        if (!budget.TryChainSteps(1)) throw new IOException("The compound-file chain-step budget is exhausted.");
    }

    private static long CheckedLength(ulong size) => size <= long.MaxValue ? (long)size :
        throw Damaged("A compound-file stream size is too large.");
    private static InvalidDataException Damaged(string text) => new(text);
    private static ushort U16(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt16LittleEndian(bytes);
    private static uint U32(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32LittleEndian(bytes);
    private static ulong U64(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt64LittleEndian(bytes);

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (var descriptor in retained) budget.ReleaseIndices(descriptor.Chain.Length);
        retained.Clear();
        if (miniFatChain is not null) budget.ReleaseIndices(miniFatChain.Length);
        if (rootChain is not null) budget.ReleaseIndices(rootChain.Length);
        fatCache.Clear();
        fatAge.Clear();
    }

    private sealed class CfbStream(CompoundFileReader file, uint[] chain, long length, bool mini,
        bool budgetedReads, bool ownsIndices) : Stream
    {
        private long position;
        private bool disposed;
        public override bool CanRead => !disposed;
        public override bool CanSeek => !disposed;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position
        {
            get => position;
            set => position = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
        }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (position >= length || buffer.IsEmpty) return 0;
            int total = (int)Math.Min(buffer.Length, length - position);
            int done = 0;
            while (done < total)
            {
                long logical = position + done;
                int unit = mini ? MiniSectorBytes : file.sectorSize;
                if (logical / unit >= chain.Length)
                    throw Damaged("A compound-file stream ends before its declared size.");
                uint sector = chain[logical / unit];
                int inside = (int)(logical % unit);
                int piece = Math.Min(total - done, unit - inside);
                long physical;
                if (mini)
                {
                    long rootOffset = sector * (long)MiniSectorBytes + inside;
                    if (rootOffset + piece > file.rootSize)
                        throw Damaged("A mini-sector lies outside the root mini stream.");
                    long rootIndex = rootOffset / file.sectorSize;
                    if (rootIndex >= file.rootChain!.Length)
                        throw Damaged("The root mini stream ends before its declared size.");
                    uint rootSector = file.rootChain[rootIndex];
                    physical = file.PhysicalOffset(rootSector) + rootOffset % file.sectorSize;
                }
                else physical = file.PhysicalOffset(sector) + inside;
                file.ReadPhysical(physical, buffer.Slice(done, piece), budgetedReads);
                done += piece;
            }
            position += total;
            return total;
        }
        public override long Seek(long offset, SeekOrigin origin)
        {
            long next = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => checked(position + offset),
                SeekOrigin.End => checked(length + offset),
                _ => throw new ArgumentOutOfRangeException(nameof(origin)),
            };
            if (next < 0) throw new IOException("A stream cannot seek before its start.");
            return position = next;
        }
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (!disposed && ownsIndices) file.budget.ReleaseIndices(chain.Length);
            disposed = true;
            base.Dispose(disposing);
        }
    }
}
