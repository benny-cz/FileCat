using FileCat.Core.Archives.Cab;
using FileCat.Core.Content;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.State;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Archives.Cab;

internal sealed class EmbeddedCabinetHostReader : IMemberReader, IVolumeStreams, IVolumeRediscovery,
    IListingNotes, IArchiveLength
{
    internal const int MaxExternalNames = 64;

    private sealed record Cabinet(string Name, LocalizedText Details, long Length, Func<Stream> Open);
    private readonly string path;
    private readonly ICabFileAccess files;
    private readonly IDisposable? access;
    private readonly Stream host;
    private readonly CompoundFileReader? compound;
    private readonly List<Stream> external = [];
    private readonly List<Cabinet> cabinets = [];
    private readonly Dictionary<string, CabLookup> lookups = new(StringComparer.Ordinal);
    private readonly HashSet<string> acceptedIdentities = new(StringComparer.Ordinal);
    private readonly List<LocalizedText> notes = [];
    private readonly string? hostToken;
    private bool directoryUnavailable;
    private bool disposed;

    private EmbeddedCabinetHostReader(string path, ICabFileAccess files, IDisposable? access, Stream host,
        CompoundFileReader? compound, LocalizedText format, bool cut)
    {
        this.path = path;
        this.files = files;
        this.access = access;
        this.host = host;
        this.compound = compound;
        Format = format;
        Cut = cut;
        ArchiveLength = host.Length;
        hostToken = host is FileStream disk ? SourceChangeToken.FromHandle(disk.SafeFileHandle) : null;
    }

    internal static EmbeddedCabinetHostReader Open(string path, Action<string, SafeFileHandle>? verifyOpened,
        CancellationToken ct, bool allowCabSiblings = false)
    {
        var files = new CabDiskFiles(verifyOpened, allowCabSiblings, ct);
        return Open(path, files, ct, files);
    }

    internal static EmbeddedCabinetHostReader Open(string path, ICabFileAccess files, CancellationToken ct) =>
        Open(path, files, ct, null);

    private static EmbeddedCabinetHostReader Open(string path, ICabFileAccess files, CancellationToken ct,
        IDisposable? access)
    {
        Stream? host = null;
        CompoundFileReader? compound = null;
        EmbeddedCabinetHostReader? reader = null;
        try
        {
            ct.ThrowIfCancellationRequested();
            host = files.OpenRead(path, followFinalLink: true);
            var source = new PositionedCabSource(host);
            var budget = new HostBudget(source.Length);
            Span<byte> signature = stackalloc byte[8];
            if (source.Length != 0)
            {
                int count = (int)Math.Min(signature.Length, source.Length);
                if (!budget.TryRead(count)) throw Fault.New<IOException>(CabMsg.HostReadBudgetExhaustedText);
                source.ReadExactly(0, signature[..count]);
            }
            bool pe = source.Length >= 2 && signature[..2].SequenceEqual("MZ"u8);
            ReadOnlySpan<byte> cfbSignature = [0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1];
            bool msi = source.Length >= 8 && signature.SequenceEqual(cfbSignature);
            if (!pe && !msi) throw NoCabinet(path);
            if (pe)
            {
                var found = PeCabinetLocator.Find(source, budget, ct);
                reader = new(path, files, access, host, null, CabMsg.CabinetsInProgramText, found.Cut); // CAB-H-13
                foreach (var cabinet in found.Cabinets)
                {
                    long offset = cabinet.Offset, length = cabinet.Length;
                    reader.cabinets.Add(new(cabinet.Name, cabinet.Details, length,
                        () => new RangeStream(source, offset, length)));
                }
            }
            else
            {
                try { compound = CompoundFileReader.Open(source, budget, ct); }
                catch (NotAnInstallerPackageException)
                {
                    throw Fault.New<InvalidDataException>(CabMsg.CompoundFileWithoutPackageText(CabTexts.ShortName(Path.GetFileName(path)))); // CAB-H-02
                }
                catch (InvalidDataException) { }
                catch (IOException) when (budget.Exhausted) { }
                reader = new(path, files, access, host, compound, CabMsg.CabinetsInPackageText, budget.Exhausted); // CAB-H-14
                reader.notes.Add(CabMsg.InternalKeyNamesText); // CAB-H-03
                if (compound is not null) reader.FindMsiCabinets(compound, budget, ct);
            }
            if (ProcessAuthority.IsElevatedOrRoot)
                reader.notes.Add(CabMsg.ElevatedDoesNotOpenInPlaceText(ProcessAuthority.Account)); // CAB-H-07
            reader.VolumePaths = [path, .. reader.externalPaths];
            reader.VolumeStreams = new[] { host }.Concat(reader.external).OfType<FileStream>().ToArray();
            if (files is CabDiskFiles disk) disk.ReleaseNames();
            return reader;
        }
        catch
        {
            if (reader is not null) reader.Dispose();
            else
            {
                compound?.Dispose();
                host?.Dispose();
                access?.Dispose();
            }
            throw;
        }
    }

    private readonly List<string> externalPaths = [];
    public LocalizedText Format { get; }
    public bool SharesCursor => false;
    public IReadOnlyList<LocalizedText> Notes => notes;
    public IReadOnlyList<FileStream> VolumeStreams { get; private set; } = [];
    public IReadOnlyList<string> VolumePaths { get; private set; } = [];
    public long ArchiveLength { get; }
    internal int CabinetCount => cabinets.Count;
    internal bool Cut { get; private set; }
    internal static LocalizedText ReadOnlyText => CabMsg.HostReadOnlyText; // CAB-H-08

    private void FindMsiCabinets(CompoundFileReader file, HostBudget budget,
        CancellationToken ct)
    {
        var starts = new HashSet<(bool Mini, uint Sector)>();
        foreach (var entry in file.RootStreams.OrderBy(item => item.RawName, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            string decoded = MsiCabinetIndex.DecodeStreamName(entry.RawName, out bool isTable);
            if (isTable || entry.Size < CabFormat.HeaderBytes ||
                !starts.Add((entry.Size < 4096, entry.StartSector))) continue;
            try
            {
                // Only a stream whose first 26 bytes look like a cabinet gets a chain; the limit of 64 cabinets
                // cuts the list only when such a further candidate exists (E-02, E-06).
                if (!file.StartsLikeCabinet(entry, ct)) continue;
                if (CabinetCount == HostBudget.MaxCabinets) { Cut = true; break; }
                CompoundStreamDescriptor descriptor = file.RetainStream(entry, ct);
                bool kept = false;
                try
                {
                    using (Stream stream = file.OpenStream(descriptor, budgetedReads: true))
                        if (!TryValidate(new CabStreamSource(stream), budget, ct)) continue;
                    string name = UniqueName(decoded);
                    long size = entry.Size;
                    cabinets.Add(new(name, CabMsg.PackageStreamText(size), size, // CAB-H-12
                        () => file.OpenStream(descriptor)));
                    kept = true;
                }
                finally { if (!kept) file.Release(descriptor); }
            }
            catch (IOException) when (budget.Exhausted) { Cut = true; break; }
            catch (InvalidDataException) { }
            catch (EndOfStreamException) { }
        }

        IReadOnlyList<string>? names;
        try { names = MsiCabinetIndex.ExternalCabinets(file, ct); }
        catch (IOException) when (budget.Exhausted) { Cut = true; return; }
        if (names is null)
        {
            // A spent budget is the cut (CAB-H-04: the list may be incomplete), not tables that could not be read.
            if (budget.Exhausted) Cut = true;
            else notes.Add(CabMsg.PackageTablesNotReadText); // CAB-H-05
            return;
        }
        if (names.Count > MaxExternalNames) Cut = true;
        FindExternal(names.Take(MaxExternalNames), budget, ct);
    }

    private void FindExternal(IEnumerable<string> requested, HostBudget budget,
        CancellationToken ct)
    {
        string directory = Path.GetDirectoryName(path) ?? string.Empty;
        string packageName = Path.GetFileName(path);
        var namesToTry = requested.ToArray();
        if (namesToTry.Length == 0) return;
        CabNameIndex? index = null;
        try { index = new CabNameIndex(files.ListNames(directory), ct); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { directoryUnavailable = true; }
        if (index is not null)
        {
            string? selectedIdentity = host is FileStream selected
                ? CabDirectory.ObserveOpened(packageName, selected.SafeFileHandle).Identity
                : files.ObserveLeaf(packageName).Identity;
            if (selectedIdentity is not null) acceptedIdentities.Add(selectedIdentity);
        }
        foreach (string requestedName in namesToTry)
        {
            ct.ThrowIfCancellationRequested();
            if (CabinetCount == HostBudget.MaxCabinets) { Cut = true; break; }
            if (!CabNames.IsNeighbourName(requestedName) ||
                string.Equals(requestedName, packageName, StringComparison.OrdinalIgnoreCase))
            { Failed(requestedName, CabMsg.CabinetNameNotFollowedText); continue; }
            if (index is null)
            { Failed(requestedName, CabMsg.DirectoryNotCheckedText); continue; }
            CabLookup lookup = index.Find(requestedName);
            if (lookup.Ambiguous)
            { Failed(requestedName, CabMsg.SeveralFilesMatchItsNameText); lookups[requestedName] = lookup; continue; }
            if (lookup.ExactName is not { } leaf)
            { Failed(requestedName, CabMsg.CabinetBesideNotFoundText); lookups[requestedName] = lookup; continue; }
            CabLeafState state;
            try { state = files.ObserveLeaf(leaf); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { state = new(leaf, false, null, 0, null); }
            lookup = lookup with { State = state };
            lookups[requestedName] = lookup;
            if (!state.IsRegular || state.Identity is null || state.ChangeToken is null)
            { Failed(requestedName, CabMsg.CabinetBesideNotOpenedText); continue; }
            if (acceptedIdentities.Contains(state.Identity))
            { Failed(requestedName, CabMsg.CabinetNameNotFollowedText); continue; }
            string sibling = Path.Combine(directory, leaf);
            Stream? stream = null;
            try
            {
                stream = files.OpenRead(sibling, followFinalLink: false);
                var source = new PositionedCabSource(stream);
                var counted = new BudgetedSource(source, budget);
                if (!TryValidate(counted, budget, ct))
                { Failed(requestedName, CabMsg.FileBesideIsNoCabinetText); continue; }
                string name = UniqueName(leaf);
                long length = source.Length;
                cabinets.Add(new(name, CabMsg.FileBesidePackageText, length, () => new RangeStream(source, 0, length))); // CAB-H-12x
                external.Add(stream);
                externalPaths.Add(sibling);
                acceptedIdentities.Add(state.Identity);
                stream = null;
            }
            catch (IOException) when (budget.Exhausted) { Cut = true; break; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { Failed(requestedName, CabMsg.CabinetBesideNotOpenedText); }
            finally { stream?.Dispose(); }
        }
    }

    private static bool TryValidate(ICabSource source, HostBudget budget, CancellationToken ct)
    {
        if (source.Length < CabFormat.HeaderBytes) return false;
        Span<byte> prefix = stackalloc byte[26];
        source.ReadExactly(0, prefix);
        if (!CabHeader.LooksLikeCabinet(prefix)) return false;
        if (!budget.TryCandidate()) throw Fault.New<IOException>(CabMsg.HostCandidateBudgetExhaustedText);
        try
        {
            CabHeader header = CabHeader.Read(source, 0, source.Length, ct);
            long declared = header.CbCabinet;
            return declared <= source.Length && header.FileTableDamage is null &&
                header.Files.Count == header.DeclaredFileCount && header.FileTableEnd <= declared &&
                !CabRules.DamagedRuns(header, declared).Any(value => value) &&
                header.Folders.All(folder => folder.CCFData == 0 ? folder.CoffCabStart <= declared :
                    folder.CoffCabStart < declared);
        }
        catch (InvalidDataException) { return false; }
        catch (EndOfStreamException) { return false; }
    }

    private string UniqueName(string raw)
    {
        string safe = Safe(raw);
        string proposed = safe.EndsWith(".cab", StringComparison.OrdinalIgnoreCase) ? safe : safe + ".cab"; // l10n: technical (a file name)
        string result = proposed;
        for (int suffix = 2; cabinets.Any(item => string.Equals(item.Name, result, StringComparison.OrdinalIgnoreCase)); suffix++)
            result = proposed[..^4] + $" ({suffix}).cab"; // l10n: technical (a file name)
        return result;
    }

    private static string Safe(string text)
    {
        var chars = text.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
            if (chars[i] is not (>= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '-'))
                chars[i] = '_';
        return new string(chars);
    }

    private void Failed(string name, LocalizedText reason) =>
        notes.Add(CabMsg.NamedCabinetNotOpenedText(CabTexts.ShortName(name), reason)); // CAB-H-06

    private static InvalidDataException NoCabinet(string path) =>
        Fault.New<InvalidDataException>(CabTexts.NoCabinetInside(Path.GetFileName(path)));

    public IEnumerable<MemberInfo> List(Action<LocalizedText> warn, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (Cut) warn(CabMsg.MoreCabinetsThanExaminedText); // CAB-H-04
        if (cabinets.Count == 0 && !Cut) throw NoCabinet(path);
        for (int i = 0; i < cabinets.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var cabinet = cabinets[i];
            yield return new(i, cabinet.Name, MemberKind.File, cabinet.Length, cabinet.Length, null,
                false, null, cabinet.Details);
        }
    }

    public Stream Open(int index, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ct.ThrowIfCancellationRequested();
        if ((uint)index >= (uint)cabinets.Count) throw new ArgumentOutOfRangeException(nameof(index));
        return cabinets[index].Open();
    }

    public IReadOnlyList<string> Rediscover()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (host is FileStream original && hostToken is not null &&
            !SourceChangeToken.Holds(SourceChangeToken.FromHandle(original.SafeFileHandle), hostToken))
            throw Fault.New<IOException>(CabMsg.InstallerPackageChangedWhileItBeingText);
        if (lookups.Count != 0 || directoryUnavailable)
        {
            lock (lookups)
            {
                string directory = Path.GetDirectoryName(path) ?? string.Empty;
                CabNameIndex? current = null;
                try { current = new CabNameIndex(files.ListNames(directory), CancellationToken.None); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                { if (!directoryUnavailable) throw Fault.New<IOException>(CabMsg.PackagesCabinetNeighbourhoodChangedText); }
                if (directoryUnavailable && current is not null)
                    throw Fault.New<IOException>(CabMsg.PackagesCabinetNeighbourhoodChangedText);
                if (current is not null)
                    foreach (var (requested, before) in lookups)
                    {
                        CabLookup found = current.Find(requested);
                        if (found.ExactName is { } leaf)
                        {
                            try { found = found with { State = files.ObserveLeaf(leaf) }; }
                            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                            { found = found with { State = new(leaf, false, null, 0, null) }; }
                        }
                        if (found != before) throw Fault.New<IOException>(CabMsg.PackagesCabinetNeighbourhoodChangedText);
                    }
                if (files is CabDiskFiles disk) disk.ReleaseNames();
            }
        }
        return VolumePaths;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (Stream stream in external) stream.Dispose();
        compound?.Dispose();
        host.Dispose();
        access?.Dispose();
    }

    private sealed class PositionedCabSource(Stream stream) : ICabSource
    {
        public long Length { get; } = stream.Length;
        public void ReadExactly(long offset, Span<byte> buffer)
        {
            if (offset < 0 || offset > Length || buffer.Length > Length - offset) throw new EndOfStreamException();
            if (stream is FileStream disk)
            {
                int done = 0;
                while (done < buffer.Length)
                {
                    int count = RandomAccess.Read(disk.SafeFileHandle, buffer[done..], offset + done);
                    if (count == 0) throw new EndOfStreamException();
                    done += count;
                }
            }
            else lock (stream)
            {
                stream.Position = offset;
                stream.ReadExactly(buffer);
            }
        }
    }

    private sealed class BudgetedSource(ICabSource source, HostBudget budget) : ICabSource
    {
        public long Length => source.Length;
        public void ReadExactly(long offset, Span<byte> buffer)
        {
            if (!budget.TryRead(buffer.Length)) throw Fault.New<IOException>(CabMsg.HostReadBudgetExhaustedText);
            source.ReadExactly(offset, buffer);
        }
    }

    private sealed class RangeStream(ICabSource source, long start, long length) : Stream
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
            if (position >= length) return 0;
            int count = (int)Math.Min(buffer.Length, length - position);
            source.ReadExactly(start + position, buffer[..count]);
            position += count;
            return count;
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
            if (next < 0) throw Fault.New<IOException>(CabMsg.StreamCannotSeekBeforeItsStartText);
            return position = next;
        }
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { disposed = true; base.Dispose(disposing); }
    }
}
