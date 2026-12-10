using FileCat.Core.Archives.Cab;
using FileCat.Core.Content;
using FileCat.Core.FileSystem;
using FileCat.Core.State;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Archives.Cab;

internal sealed class EmbeddedCabinetHostReader : IMemberReader, IVolumeStreams, IVolumeRediscovery,
    IListingNotes, IArchiveLength
{
    internal const int MaxExternalNames = 64;
    private const string CutWarning = "This file holds more cabinets, or more places that look like cabinets, than FileCat examines. The list may be incomplete.";
    private const string InternalKeysNote = "The files inside these cabinets are named by the installer's internal keys, not by the names they get when installed.";
    private const string UnreadableTablesNote = "This package's tables could not be read, so cabinets stored beside it are not listed.";
    private const string HostReadOnly = "Cabinets inside a program or installer package are read-only: FileCat never changes those files.";
    private const string ExternalDetails = "File beside the package, named by its Media table";

    private sealed record Cabinet(string Name, string Details, long Length, Func<Stream> Open);
    private readonly string path;
    private readonly ICabFileAccess files;
    private readonly IDisposable? access;
    private readonly Stream host;
    private readonly CompoundFileReader? compound;
    private readonly List<Stream> external = [];
    private readonly List<Cabinet> cabinets = [];
    private readonly Dictionary<string, CabLookup> lookups = new(StringComparer.Ordinal);
    private readonly HashSet<string> acceptedIdentities = new(StringComparer.Ordinal);
    private readonly List<string> notes = [];
    private readonly string? hostToken;
    private bool directoryUnavailable;
    private bool disposed;

    private EmbeddedCabinetHostReader(string path, ICabFileAccess files, IDisposable? access, Stream host,
        CompoundFileReader? compound, string format, bool cut)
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
                if (!budget.TryRead(count)) throw new IOException("The host read budget is exhausted.");
                source.ReadExactly(0, signature[..count]);
            }
            bool pe = source.Length >= 2 && signature[..2].SequenceEqual("MZ"u8);
            ReadOnlySpan<byte> cfbSignature = [0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1];
            bool msi = source.Length >= 8 && signature.SequenceEqual(cfbSignature);
            if (!pe && !msi) throw NoCabinet(path);
            if (pe)
            {
                var found = PeCabinetLocator.Find(source, budget, ct);
                reader = new(path, files, access, host, null, "Cabinets in a program file", found.Cut);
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
                    throw new InvalidDataException($"“{CabTexts.ShortName(Path.GetFileName(path))}” is a compound file, but not a Windows Installer package (.msi). FileCat looks for cabinets only in Windows programs and .msi packages.");
                }
                catch (InvalidDataException) { }
                catch (IOException) when (budget.Exhausted) { }
                reader = new(path, files, access, host, compound, "Cabinets in an installer package", budget.Exhausted);
                reader.notes.Add(InternalKeysNote);
                if (compound is not null) reader.FindMsiCabinets(compound, budget, ct);
            }
            if (ProcessAuthority.IsElevatedOrRoot)
                reader.notes.Add($"FileCat runs {ProcessAuthority.RunningAs} and cannot open these cabinets in place. Copy one to a folder with F5 and open the copy.");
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
    public string Format { get; }
    public bool SharesCursor => false;
    public IReadOnlyList<string> Notes => notes;
    public IReadOnlyList<FileStream> VolumeStreams { get; private set; } = [];
    public IReadOnlyList<string> VolumePaths { get; private set; } = [];
    public long ArchiveLength { get; }
    internal int CabinetCount => cabinets.Count;
    internal bool Cut { get; private set; }
    internal static string ReadOnlyText => HostReadOnly;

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
                    cabinets.Add(new(name, $"Stream of the package, {CabTexts.Size(size)}", size, // CAB-H-12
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
            else notes.Add(UnreadableTablesNote);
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
            { Failed(requestedName, "its name is not one FileCat follows"); continue; }
            if (index is null)
            { Failed(requestedName, "the directory of the named cabinet could not be checked"); continue; }
            CabLookup lookup = index.Find(requestedName);
            if (lookup.Ambiguous)
            { Failed(requestedName, "more than one file matches its name"); lookups[requestedName] = lookup; continue; }
            if (lookup.ExactName is not { } leaf)
            { Failed(requestedName, "it was not found"); lookups[requestedName] = lookup; continue; }
            CabLeafState state;
            try { state = files.ObserveLeaf(leaf); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { state = new(leaf, false, null, 0, null); }
            lookup = lookup with { State = state };
            lookups[requestedName] = lookup;
            if (!state.IsRegular || state.Identity is null || state.ChangeToken is null)
            { Failed(requestedName, "it could not be opened as a regular file"); continue; }
            if (acceptedIdentities.Contains(state.Identity))
            { Failed(requestedName, "its name is not one FileCat follows"); continue; }
            string sibling = Path.Combine(directory, leaf);
            Stream? stream = null;
            try
            {
                stream = files.OpenRead(sibling, followFinalLink: false);
                var source = new PositionedCabSource(stream);
                var counted = new BudgetedSource(source, budget);
                if (!TryValidate(counted, budget, ct))
                { Failed(requestedName, "it is not a cabinet"); continue; }
                string name = UniqueName(leaf);
                long length = source.Length;
                cabinets.Add(new(name, ExternalDetails, length, () => new RangeStream(source, 0, length)));
                external.Add(stream);
                externalPaths.Add(sibling);
                acceptedIdentities.Add(state.Identity);
                stream = null;
            }
            catch (IOException) when (budget.Exhausted) { Cut = true; break; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { Failed(requestedName, "it could not be opened as a regular file"); }
            finally { stream?.Dispose(); }
        }
    }

    private static bool TryValidate(ICabSource source, HostBudget budget, CancellationToken ct)
    {
        if (source.Length < CabFormat.HeaderBytes) return false;
        Span<byte> prefix = stackalloc byte[26];
        source.ReadExactly(0, prefix);
        if (!CabHeader.LooksLikeCabinet(prefix)) return false;
        if (!budget.TryCandidate()) throw new IOException("The host candidate budget is exhausted.");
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
        string proposed = safe.EndsWith(".cab", StringComparison.OrdinalIgnoreCase) ? safe : safe + ".cab";
        string result = proposed;
        for (int suffix = 2; cabinets.Any(item => string.Equals(item.Name, result, StringComparison.OrdinalIgnoreCase)); suffix++)
            result = proposed[..^4] + $" ({suffix}).cab";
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

    private void Failed(string name, string reason) =>
        notes.Add($"The package names the cabinet “{CabTexts.ShortName(name)}” beside it, but it cannot be opened: {reason}."); // CAB-H-06

    private static InvalidDataException NoCabinet(string path) =>
        new(CabTexts.NoCabinetInside(Path.GetFileName(path)));

    public IEnumerable<MemberInfo> List(Action<string> warn, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (Cut) warn(CutWarning);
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
            throw new IOException("The installer package changed while it was being read.");
        if (lookups.Count != 0 || directoryUnavailable)
        {
            lock (lookups)
            {
                string directory = Path.GetDirectoryName(path) ?? string.Empty;
                CabNameIndex? current = null;
                try { current = new CabNameIndex(files.ListNames(directory), CancellationToken.None); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                { if (!directoryUnavailable) throw new IOException("The package's cabinet neighbourhood changed."); }
                if (directoryUnavailable && current is not null)
                    throw new IOException("The package's cabinet neighbourhood changed.");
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
                        if (found != before) throw new IOException("The package's cabinet neighbourhood changed.");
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
            if (!budget.TryRead(buffer.Length)) throw new IOException("The host read budget is exhausted.");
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
            if (next < 0) throw new IOException("A stream cannot seek before its start.");
            return position = next;
        }
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { disposed = true; base.Dispose(disposing); }
    }
}
