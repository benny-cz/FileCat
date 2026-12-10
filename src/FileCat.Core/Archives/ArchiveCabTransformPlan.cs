using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Collections.ObjectModel;
using System.Numerics;
using System.Security.Cryptography;
using FileCat.Core.Archives.Cab;

namespace FileCat.Core.Archives;

internal sealed record CabOutputFolder(ushort TypeCompress, int SourceFolder, bool Raw, long UncompressedBytes,
    long DataBytesBound, IReadOnlyList<CabOutputFile> Files);
internal sealed record CabOutputFile(int OutputMember, int SourceMember, int InputId);

internal sealed record ArchiveCabReviewFacts(int RawFolders, int ReencodedFolders, long ReencodedBytes,
    int RemovedFolders, long NewFolderBytes, ushort NewFolderType, long LzxEncodedBytes,
    bool ReencodesBlocksWithoutChecksum, int BlocksWithoutChecksum, int Blocks, TimeSpan ExtraCpu,
    int OmittedDirectories, IReadOnlyList<string> OmittedDirectorySamples, int AdjustedTimes,
    int VanishedDirectories, IReadOnlyList<string> VanishedDirectorySamples, int ReencodedNames,
    bool RemovesSignature)
{
    internal const int CpuNoticeSeconds = 60;
}

/// <summary>Pure CAB change plan. The parent and rewrite worker independently derive the same output records.</summary>
public sealed class ArchiveCabTransformPlan : ArchiveContainerTransformPlan
{
    private const long StageMinimum = 1024;
    private static readonly string EmptySha = Convert.ToHexString(SHA256.HashData([]));
    public override ArchiveAssessment? Source { get; }
    public override IReadOnlyDictionary<int, ArchiveTransformInput> Inputs { get; }
    public override IReadOnlyList<ArchiveTransformEdit> Edits { get; }
    public override IReadOnlyList<ArchiveTransformAddition> Additions { get; }
    public override ArchiveWriteManifest Expected { get; }
    internal override ArchiveCapturedInputCost CaptureCost { get; }
    internal override ArchiveCapturedInputs? CaptureOwner { get; }
    internal override IReadOnlyDictionary<int, ArchiveCapturedDirectory> Directories { get; }
    internal IReadOnlyList<CabOutputFolder> Folders { get; }
    internal CabOutputHeader Header { get; }
    internal IReadOnlyList<CabOutputFolderEntry> FolderEntries { get; }
    internal IReadOnlyList<CabOutputEntry> Entries { get; }
    internal IReadOnlyList<(int Output, string Witness)> RequiredWitnesses { get; }
    internal IReadOnlyList<int> EncodedFolders { get; }
    internal IReadOnlySet<int> OmittedDirectoryIds { get; }
    internal bool RemovesSignature { get; }
    internal TimeSpan ExtraCpu { get; }
    internal ArchiveCabReviewFacts Facts { get; }
    internal long OutputLengthBound { get; }

    private ArchiveCabTransformPlan(ArchiveAssessment? source, Dictionary<int, ArchiveTransformInput> inputs,
        ArchiveTransformEdit[] edits, ArchiveTransformAddition[] additions, ArchiveWriteManifest expected,
        ArchiveCapturedInputCost captureCost, ArchiveCapturedInputs? captureOwner,
        CabOutputFolder[] folders, CabOutputHeader header, CabOutputFolderEntry[] folderEntries,
        CabOutputEntry[] entries, (int Output, string Witness)[] requiredWitnesses, int[] encodedFolders,
        HashSet<int> omittedDirectoryIds, bool removesSignature, TimeSpan extraCpu,
        ArchiveCabReviewFacts facts, long outputLengthBound)
    {
        Source = source;
        Inputs = new ReadOnlyDictionary<int, ArchiveTransformInput>(inputs);
        Edits = Array.AsReadOnly(edits);
        Additions = Array.AsReadOnly(additions);
        Expected = expected;
        CaptureCost = captureCost;
        CaptureOwner = captureOwner;
        Directories = captureOwner?.Directories ?? NoDirectories;
        Folders = Array.AsReadOnly(folders);
        Header = header;
        FolderEntries = Array.AsReadOnly(folderEntries);
        Entries = Array.AsReadOnly(entries);
        RequiredWitnesses = Array.AsReadOnly(requiredWitnesses);
        EncodedFolders = Array.AsReadOnly(encodedFolders);
        OmittedDirectoryIds = omittedDirectoryIds.ToFrozenSet();
        RemovesSignature = removesSignature;
        ExtraCpu = extraCpu;
        Facts = facts;
        OutputLengthBound = outputLengthBound;
    }

    public static ArchiveCabTransformPlan Create(ArchiveWriteProfile profile, ArchiveAssessment? source,
        IReadOnlyList<ArchiveTransformInput> inputs, IReadOnlyList<ArchiveTransformEdit> edits,
        IReadOnlyList<ArchiveTransformAddition> additions, CancellationToken ct = default)
        => CreateCaptured(profile, source, inputs, edits, additions, default, ct);

    internal static ArchiveCabTransformPlan CreateCaptured(ArchiveWriteProfile profile, ArchiveAssessment? source,
        IReadOnlyList<ArchiveTransformInput> inputs, IReadOnlyList<ArchiveTransformEdit> edits,
        IReadOnlyList<ArchiveTransformAddition> additions, ArchiveCapturedInputCost captureCost, CancellationToken ct,
        ArchiveCapturedInputs? captureOwner = null,
        IReadOnlyList<ArchiveCapturedDirectoryMerge>? directoryMerges = null, long retainedHeapBytes = 0)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(edits);
        ArgumentNullException.ThrowIfNull(additions);
        ct.ThrowIfCancellationRequested();
        if (profile.Format != ArchiveWriteFormat.Cab || profile.Version != 2 ||
            (source is null) == (profile.Cab?.Method == ArchiveCabMethod.Preserve) ||
            inputs.Count > ArchiveWritePolicy.MaxMembers || edits.Count > ArchiveWritePolicy.MaxMembers ||
            additions.Count > ArchiveWritePolicy.MaxMembers)
            throw ArchiveManifestMember.Invalid();
        if (directoryMerges is { Count: > 0 }) throw ArchiveManifestMember.Invalid();

        var budget = new ArchiveWriteBudget(ArchiveCabBudget.MaxWorkerRetainedBytes);
        bool lzxRetainedReserved = false;
        void ReserveLzx()
        {
            if (lzxRetainedReserved) return;
            budget.AddMetadata(0, ArchiveCabBudget.MaxLzxRetainedBytes);
            lzxRetainedReserved = true;
        }
        budget.AddMetadata(0, retainedHeapBytes);
        budget.RetainCapturedInputs(captureCost);
        budget.AddMetadata(0, checked(256L * inputs.Count + 128L * edits.Count + 96L * additions.Count));
        var captured = new Dictionary<int, ArchiveTransformInput>(inputs.Count);
        long capturedBytes = 0;
        foreach (var input in inputs)
        {
            ct.ThrowIfCancellationRequested();
            if (input is null || !captured.TryAdd(input.Id, input)) throw ArchiveManifestMember.Invalid();
            ArchiveWriteBudget.Reserve(capturedBytes, input.Length, ArchiveWritePolicy.MaxLogicalBytes);
            capturedBytes += input.Length;
        }

        IReadOnlyList<ArchiveManifestMember> sourceMembers = source?.Manifest.Members ?? [];
        int sourceFolders = 0;
        bool removesSignature = false;
        if (source is not null)
        {
            if (source.Manifest.Profile != profile || source.CatalogRevision != source.SourceSha256 ||
                source.FolderWitnesses is null)
                throw ArchiveManifestMember.Invalid();
            ArchiveAssessmentWire.Validate(new(profile, source.SourceLength, source.SourceSha256));
            try { ArchiveCabFeatures.Validate(source.Manifest.Features, sourceMembers.Count); }
            catch (ArchiveWriteException) { throw ArchiveManifestMember.Invalid(); }
            sourceFolders = ArchiveCabFeatures.FolderCount(source.Manifest.Features);
            if (source.FolderWitnesses.Count != sourceFolders) throw ArchiveManifestMember.Invalid();
            var envelope = new ArchiveCatalogEnvelope(profile, sourceMembers.Count, source.Manifest.LogicalBytes,
                source.CatalogRevision, source.SourceSha256, source.Manifest.Digest,
                source.Manifest.ContentDigest, source.Manifest.MetadataDigest, source.Manifest.Features.ToArray());
            try { ArchiveAssessmentWire.ValidateCabResponse(envelope, sourceMembers, source.FolderWitnesses, source.SourceLength); }
            catch (ArchiveWriteException) { throw ArchiveManifestMember.Invalid(); }
            removesSignature = ArchiveCabFeatures.CarriesSignature(source.Manifest.Features);
        }
        else if (edits.Count != 0) throw ArchiveManifestMember.Invalid();

        // The worker's strict catalog keeps the source's tables and each file's name and metadata while it plans and
        // writes. Both processes charge that figure here, so the parent's dry run refuses what the worker would; each
        // source member then adds only what the plan keeps of its own (W-06).
        if (source is not null) budget.AddMetadata(0, ArchiveCabBudget.CatalogRetainedBytes(sourceMembers, source.Manifest.Features));
        var sourceKeys = new HashSet<ArchiveMemberKey>();
        foreach (var member in sourceMembers)
        {
            ct.ThrowIfCancellationRequested();
            sourceKeys.Add(new(source!.CatalogRevision, member.Name, member.Type, member.Occurrence));
            budget.AddNameChars(member.Name.Length);
            budget.AddMetadata(ArchiveWritePolicy.Utf8.GetByteCount(member.Name) + member.Metadata.Length + 64L, 640L);
        }
        var changes = new Dictionary<ArchiveMemberKey, ArchiveTransformEdit>();
        var frozenEdits = new ArchiveTransformEdit[edits.Count];
        var usedInputs = new HashSet<int>();
        // The wire makes a separate alias for every edit/addition reference, even when
        // several references point at the same captured file. Charge those reads too.
        long referencedInputBytes = 0;
        for (int i = 0; i < edits.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var edit = edits[i] ?? throw ArchiveManifestMember.Invalid();
            if (!sourceKeys.Contains(edit.Key) || !changes.TryAdd(edit.Key, edit))
                throw new ArchiveWriteException(ArchiveWriteReason.SourceChanged, "The exact reviewed CAB file is unavailable.");
            if (edit.InputId is { } id)
            {
                if (!captured.TryGetValue(id, out var input)) throw ArchiveManifestMember.Invalid();
                referencedInputBytes = checked(referencedInputBytes + input.Length);
                usedInputs.Add(id);
            }
            frozenEdits[i] = edit;
        }
        var frozenAdditions = new ArchiveTransformAddition[additions.Count];
        var directoryAdds = new List<ArchiveTransformAddition>();
        var newFiles = new List<DraftFile>();
        var usedDirectories = new HashSet<int>();
        int adjustedTimes = 0, reencodedNames = 0;
        for (int i = 0; i < additions.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var addition = additions[i] ?? throw ArchiveManifestMember.Invalid();
            if (addition.Type == ArchiveMemberType.Directory)
            {
                directoryAdds.Add(addition);
                if (addition.CapturedDirectory is { } directory)
                {
                    if (captureOwner is null || !ReferenceEquals(directory.Owner, captureOwner) ||
                        !captureOwner.Directories.TryGetValue(directory.Id, out var expectedDirectory) ||
                        !ReferenceEquals(directory, expectedDirectory) || !usedDirectories.Add(directory.Id))
                        throw ArchiveManifestMember.Invalid();
                }
            }
            else
            {
                if (!captured.TryGetValue(addition.InputId!.Value, out var input))
                    throw ArchiveManifestMember.Invalid();
                usedInputs.Add(input.Id);
                referencedInputBytes = checked(referencedInputBytes + input.Length);
                _ = CabNames.TryEncode(addition.Name, out byte[] name, out bool utf8);
                budget.AddNameChars(addition.Name.Length);
                budget.AddMetadata(name.Length + 9 + 64L,
                    checked(2L * addition.Name.Length + name.Length + 9L + 640L));
                var (time, date, adjusted) = DosTime(input);
                if (adjusted) adjustedTimes++;
                ushort attrs = (ushort)((input.DosAttributes ?? CabFormat.Archive) & 0x27);
                if (utf8) attrs |= CabFormat.Utf8Name;
                newFiles.Add(new(addition.Name, input.Length, input.Sha256, attrs, date, time, name, -1, input.Id, null));
            }
            frozenAdditions[i] = addition;
        }
        if (usedInputs.Count != captured.Count || usedDirectories.Count != (captureOwner?.Directories.Count ?? 0))
            throw ArchiveManifestMember.Invalid();

        var output = new List<DraftFolder>(sourceFolders + 1);
        var orphaned = new List<DraftFile>();
        int firstSourceFile = 0, removedFolders = 0, reencodedFolders = 0, rawFolders = 0;
        long reencodedBytes = 0, lzxBytes = 0;
        bool reencodesWithoutChecksum = false;
        ReadOnlySpan<byte> sourceFeatures = source is null ? [] : source.Manifest.Features;
        for (int folderIndex = 0; folderIndex < sourceFolders; folderIndex++)
        {
            ct.ThrowIfCancellationRequested();
            ReadOnlySpan<byte> row = sourceFeatures.Slice(46 + 10 * folderIndex, 10);
            ushort method = BinaryPrimitives.ReadUInt16LittleEndian(row);
            int count = BinaryPrimitives.ReadUInt16LittleEndian(row[8..]);
            var survivors = new List<DraftFile>(count);
            bool unchanged = true;
            bool contentRemains = false;
            for (int j = 0; j < count; j++)
            {
                int sourceIndex = firstSourceFile + j;
                var old = sourceMembers[sourceIndex];
                changes.TryGetValue(new(source!.CatalogRevision, old.Name, old.Type, old.Occurrence), out var edit);
                if (edit?.Kind == ArchiveChangeKind.Delete)
                {
                    if (old.Length != 0) unchanged = false;
                    continue;
                }
                ArchiveTransformInput? replacement = edit?.InputId is { } id ? captured[id] : null;
                if (replacement is not null && (old.Length != 0 || replacement.Length != 0))
                    unchanged = false;
                if ((replacement?.Length ?? old.Length) != 0) contentRemains = true;
                var oldMetadata = ArchiveCabMetadata.Decode(old.Metadata, old.Name);
                string name = edit?.NewName ?? old.Name;
                byte[] nameBytes = oldMetadata.NameBytes;
                ushort attrs = oldMetadata.Attribs, date = oldMetadata.Date, time = oldMetadata.Time;
                if (edit?.Kind == ArchiveChangeKind.Rename)
                {
                    _ = CabNames.TryRename(oldMetadata.NameBytes, (attrs & CabFormat.Utf8Name) != 0,
                        name, out nameBytes, out bool utf8, out bool reencoded);
                    attrs = (ushort)((attrs & ~CabFormat.Utf8Name) | (utf8 ? CabFormat.Utf8Name : 0));
                    if (reencoded) reencodedNames++;
                }
                if (replacement is not null)
                {
                    var clock = DosTime(replacement);
                    time = clock.Time; date = clock.Date;
                    if (clock.Adjusted) adjustedTimes++;
                    attrs = (ushort)((attrs & (CabFormat.Execute | CabFormat.Utf8Name)) |
                        ((replacement.DosAttributes ?? ((oldMetadata.Attribs & 0x07) | CabFormat.Archive)) & 0x27));
                }
                survivors.Add(new(name, replacement?.Length ?? old.Length, replacement?.Sha256 ?? old.Sha256,
                    attrs, date, time, nameBytes, replacement is null ? sourceIndex : -1, replacement?.Id ?? 0,
                    old.Name));
            }
            firstSourceFile += count;
            bool emptied = !unchanged && !contentRemains;
            bool touched = !unchanged && contentRemains;
            // A source with a Quantum CAB folder is refused by its features (CAB-RO-18) before any plan.
            if (CabFormat.Method(method) == 2) throw ArchiveManifestMember.Invalid();
            if (emptied)
            {
                orphaned.AddRange(survivors.Where(file => file.Length == 0));
                removedFolders++;
                continue;
            }
            if (touched && CabFormat.Method(method) == 3) ReserveLzx();
            var retained = new DraftFolder(method, folderIndex, unchanged, survivors);
            output.Add(retained);
            if (unchanged) rawFolders++;
            else
            {
                reencodedFolders++;
                reencodedBytes = checked(reencodedBytes + retained.UncompressedBytes);
                if (CabFormat.Method(method) == 3) lzxBytes = checked(lzxBytes + retained.UncompressedBytes);
                if (source!.FolderWitnesses![folderIndex].BlocksWithoutChecksum > 0) reencodesWithoutChecksum = true;
            }
        }
        if (firstSourceFile != sourceMembers.Count) throw ArchiveManifestMember.Invalid();

        newFiles.Sort(static (a, b) => a.NameBytes.AsSpan().SequenceCompareTo(b.NameBytes));
        long newFolderBytes = -1;
        ushort newFolderType = 0;
        if (newFiles.Any(file => file.Length != 0))
        {
            newFolderBytes = 0;
            foreach (var file in newFiles) newFolderBytes = checked(newFolderBytes + file.Length);
            newFolderType = source is null ? profile.Cab!.Method switch
            {
                ArchiveCabMethod.Stored => (ushort)0,
                ArchiveCabMethod.Mszip => (ushort)1,
                ArchiveCabMethod.Lzx => (ushort)(3 | (BitOperations.Log2((uint)profile.DictionaryBytes) << 8)),
                _ => throw ArchiveManifestMember.Invalid(),
            } : LastMethod(sourceFeatures, sourceFolders);
            if (CabFormat.Method(newFolderType) == 3) ReserveLzx();
            output.Add(new(newFolderType, -1, false, newFiles));
            if (CabFormat.Method(newFolderType) == 3) lzxBytes = checked(lzxBytes + newFolderBytes);
        }
        else orphaned.AddRange(newFiles);
        if (orphaned.Count != 0)
        {
            if (output.Count == 0) output.Add(new(0, -1, false, []));
            output[^1].Files.AddRange(orphaned);
        }
        if (source is not null && (sourceFeatures[10] != 0 || sourceFeatures[11] != 0) &&
            (reencodedFolders != 0 || removedFolders != 0 || output.Any(folder => folder.SourceFolder < 0)))
            throw Refusal("CAB-OP-06", CabTexts.ForeignReserves, ArchiveWriteReason.UnsupportedFeature);

        // The remaining gates are ordered after the two feature refusals.
        int outputFiles = output.Sum(folder => folder.Files.Count);
        long resultDataBytes = output.Sum(folder => folder.UncompressedBytes);
        if (outputFiles > CabFormat.MaxFiles)
            throw Refusal("CAB-OP-01", CabTexts.TooManyFiles(outputFiles));
        DraftFile? longName = output.SelectMany(folder => folder.Files)
            .FirstOrDefault(file => file.NameBytes.Length > CabFormat.MaxNameBytes);
        if (longName is not null)
            throw Refusal("CAB-OP-02", CabTexts.NameTooLong(longName.Name, longName.NameBytes.Length));
        foreach (var file in output.SelectMany(folder => folder.Files))
            if (file.Length > CabFormat.MaxFolderBytes)
                throw Refusal("CAB-OP-03", CabTexts.FileTooLarge(file.Name));
        foreach (var folder in output.Where(folder => folder.SourceFolder >= 0 && !folder.Raw))
            if (folder.UncompressedBytes > CabFormat.MaxFolderBytes)
                throw Refusal("CAB-OP-11", CabTexts.FolderTooLarge(folder.Files.First(file => file.InputId != 0).Name));
        if (output.Count > CabFormat.MaxWritableFolders)
            throw Refusal("CAB-OP-05", CabTexts.TooManyNewFolders);
        if (newFolderBytes > CabFormat.MaxFolderBytes)
            throw Refusal("CAB-OP-04", CabTexts.WorstCaseTooLarge(resultDataBytes));

        // Build member, file and folder records in output order.
        var planned = new List<(ArchiveManifestMember Member, string? OriginalName)>(outputFiles);
        var entries = new List<CabOutputEntry>(outputFiles);
        var folderEntries = new List<CabOutputFolderEntry>(output.Count);
        var finalFolders = new List<CabOutputFolder>(output.Count);
        var required = new List<(int Output, string Witness)>();
        var encoded = new List<int>();
        var featureFolders = new List<(ushort TypeCompress, ushort CCFData, uint Size, ushort Files)>();
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        long physicalBound = CabFormat.HeaderBytes;
        ushort flags = source is null || removesSignature ? (ushort)0 : BinaryPrimitives.ReadUInt16LittleEndian(sourceFeatures[2..]);
        ushort cbHeader = flags == 0 ? (ushort)0 : BinaryPrimitives.ReadUInt16LittleEndian(sourceFeatures[8..]);
        byte cbFolder = flags == 0 ? (byte)0 : sourceFeatures[10];
        byte cbData = flags == 0 ? (byte)0 : sourceFeatures[11];
        string reserveDigest = flags == 0 ? EmptySha : Convert.ToHexString(sourceFeatures.Slice(12, 32));
        if (flags != 0) physicalBound = checked(physicalBound + 4 + cbHeader);
        physicalBound = checked(physicalBound + output.Count * (long)(CabFormat.FolderEntryBytes + cbFolder));
        foreach (var folder in output)
        {
            ct.ThrowIfCancellationRequested();
            int index = finalFolders.Count;
            long offset = 0;
            var outputRefs = new List<CabOutputFile>(folder.Files.Count);
            foreach (var file in folder.Files)
            {
                ArchiveWritePolicy.ValidateName(file.Name);
                int occurrence = occurrences.GetValueOrDefault(file.Name);
                occurrences[file.Name] = occurrence + 1;
                byte[] metadata = ArchiveCabMetadata.Encode(file.Attribs, file.Date, file.Time, file.NameBytes);
                var member = new ArchiveManifestMember(file.Name, ArchiveMemberType.File, occurrence, file.Length, file.Sha256, metadata);
                planned.Add((member, file.OriginalName));
                outputRefs.Add(new(planned.Count - 1, file.SourceMember, file.InputId));
                entries.Add(new((uint)file.Length, (uint)offset, (ushort)index, file.Date, file.Time, file.Attribs, file.NameBytes));
                offset = checked(offset + file.Length);
                physicalBound = checked(physicalBound + CabFormat.FileEntryBytes + file.NameBytes.Length + 1L);
            }
            int blocks = checked((int)((offset + CabFormat.FrameBytes - 1) / CabFormat.FrameBytes));
            long dataBound = folder.Raw ? source!.FolderWitnesses![folder.SourceFolder].RunBytes :
                checked((long)blocks * (CabFormat.DataHeaderBytes + WrittenBlockMaximum(folder.TypeCompress)));
            physicalBound = checked(physicalBound + dataBound);
            folderEntries.Add(new(folder.TypeCompress, cbFolder != 0 ? folder.SourceFolder : -1, blocks));
            featureFolders.Add((folder.TypeCompress, (ushort)blocks, (uint)offset, (ushort)folder.Files.Count));
            finalFolders.Add(new(folder.TypeCompress, folder.SourceFolder, folder.Raw, offset, dataBound,
                Array.AsReadOnly(outputRefs.ToArray())));
            if (folder.Raw) required.Add((index, source!.FolderWitnesses![folder.SourceFolder].Sha256));
            else encoded.Add(index);
        }
        if (physicalBound > CabFormat.MaxCabinetBytes)
            throw Refusal("CAB-OP-04", CabTexts.WorstCaseTooLarge(resultDataBytes));
        ArchiveNamespaceReview.Validate(sourceMembers, planned, budget, ct);

        var members = planned.Select(item => item.Member).ToArray();
        ushort setId = source is null ? (ushort)0 : BinaryPrimitives.ReadUInt16LittleEndian(sourceFeatures[4..]);
        ushort cabinetIndex = source is null ? (ushort)0 : BinaryPrimitives.ReadUInt16LittleEndian(sourceFeatures[6..]);
        if (source is null)
        {
            var preliminary = new ArchiveWriteManifest(profile, members, []);
            setId = BinaryPrimitives.ReadUInt16LittleEndian(SHA256.HashData(Convert.FromHexString(preliminary.ContentDigest)));
        }
        var header = new CabOutputHeader(flags, setId, cabinetIndex, cbHeader, cbFolder, cbData, reserveDigest);
        byte[] features = ArchiveCabFeatures.EncodeWithReserveDigest(false, flags, setId, cabinetIndex,
            cbHeader, cbFolder, cbData, Convert.FromHexString(reserveDigest), featureFolders);
        var expected = new ArchiveWriteManifest(profile, members, features);
        long bound = Math.Max(StageMinimum, physicalBound);
        var extraCpu = TimeSpan.FromSeconds(lzxBytes * (profile.CompressionLevel == 3 ? 4d : 1d) / (1 << 20));
        double allowance = 30 + 2d * ((source?.SourceLength ?? 0) + referencedInputBytes) / (1 << 20) +
            extraCpu.TotalSeconds + 0.005 * (members.Length + edits.Count);
        if (extraCpu > TimeSpan.Zero && allowance > 7200)
            throw Refusal(source is null ? "CAB-OP-10a" : "CAB-OP-10b",
                source is null ? CabTexts.PackingTooSlow(lzxBytes) : CabTexts.ChangeTooSlow(lzxBytes),
                ArchiveWriteReason.BudgetExceeded);

        string[] orderedNames = members.Select(member => member.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        var omitted = new HashSet<int>();
        var omittedNames = new List<string>();
        foreach (var addition in directoryAdds)
        {
            string prefix = addition.Name.TrimEnd('/') + "/";
            int at = Array.BinarySearch(orderedNames, prefix, StringComparer.Ordinal);
            if (at < 0) at = ~at;
            if (at >= orderedNames.Length || !orderedNames[at].StartsWith(prefix, StringComparison.Ordinal))
            {
                omittedNames.Add(addition.Name);
                if (addition.CapturedDirectory is { } directory) omitted.Add(directory.Id);
            }
        }
        omittedNames.Sort(StringComparer.Ordinal);
        int withoutChecksum = source?.FolderWitnesses?.Sum(w => w.BlocksWithoutChecksum) ?? 0;
        int sourceBlocks = 0;
        for (int i = 0; i < sourceFolders; i++)
            sourceBlocks += BinaryPrimitives.ReadUInt16LittleEndian(sourceFeatures.Slice(48 + 10 * i));
        var facts = new ArchiveCabReviewFacts(rawFolders, reencodedFolders, reencodedBytes, removedFolders,
            newFolderBytes, newFolderType, lzxBytes, reencodesWithoutChecksum, withoutChecksum, sourceBlocks, extraCpu,
            omittedNames.Count, omittedNames.Take(ArchiveCapturedSelection.MaximumExclusionSamples).ToArray(),
            adjustedTimes, 0, [], reencodedNames, removesSignature);
        return new(source, captured, frozenEdits, frozenAdditions, expected, captureCost, captureOwner,
            finalFolders.ToArray(), header, folderEntries.ToArray(), entries.ToArray(), required.ToArray(), encoded.ToArray(),
            omitted, removesSignature, extraCpu, facts, bound);
    }

    internal static long OutputBound(ArchiveCabTransformPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan.OutputLengthBound;
    }

    internal static (int Count, IReadOnlyList<string> Samples) VanishedDirectories(
        IReadOnlyList<string> sourceFileNames, IReadOnlyList<string> outputFileNames,
        IReadOnlyList<string> namedFolders, int maxSamples)
    {
        ArgumentNullException.ThrowIfNull(sourceFileNames);
        ArgumentNullException.ThrowIfNull(outputFileNames);
        ArgumentNullException.ThrowIfNull(namedFolders);
        if (maxSamples < 0 || maxSamples > ArchiveWritePolicy.MaxMembers) throw new ArgumentOutOfRangeException(nameof(maxSamples));
        var named = namedFolders.Select(name => name.TrimEnd('/')).ToHashSet(StringComparer.Ordinal);
        using var source = Directories(sourceFileNames).GetEnumerator();
        using var output = Directories(outputFileNames).GetEnumerator();
        bool hasOutput = output.MoveNext();
        int count = 0;
        var samples = new List<string>(Math.Min(maxSamples, ArchiveCapturedSelection.MaximumExclusionSamples));
        while (source.MoveNext())
        {
            string directory = source.Current;
            while (hasOutput && StringComparer.Ordinal.Compare(output.Current, directory) < 0)
                hasOutput = output.MoveNext();
            if (hasOutput && output.Current == directory || IsNamed(directory)) continue;
            count = checked(count + 1);
            if (samples.Count < maxSamples) samples.Add(directory);
        }
        return (count, Array.AsReadOnly(samples.ToArray()));

        bool IsNamed(string directory)
        {
            if (named.Contains(directory)) return true;
            for (int slash = directory.IndexOf('/'); slash >= 0; slash = directory.IndexOf('/', slash + 1))
                if (named.Contains(directory[..slash])) return true;
            return false;
        }

        static IEnumerable<string> Directories(IReadOnlyList<string> names)
        {
            string? previous = null;
            foreach (string name in names.Order(StringComparer.Ordinal))
            {
                int shared = 0;
                if (previous is not null)
                    while (shared < name.Length && shared < previous.Length && name[shared] == previous[shared]) shared++;
                for (int slash = name.IndexOf('/'); slash >= 0; slash = name.IndexOf('/', slash + 1))
                    if (slash >= shared || previous is null || previous.Length <= slash || previous[slash] != '/')
                        yield return name[..slash];
                previous = name;
            }
        }
    }

    private static ushort LastMethod(ReadOnlySpan<byte> features, int folders)
    {
        for (int i = folders - 1; i >= 0; i--)
        {
            ReadOnlySpan<byte> row = features.Slice(46 + 10 * i, 10);
            ushort method = BinaryPrimitives.ReadUInt16LittleEndian(row);
            if (BinaryPrimitives.ReadUInt16LittleEndian(row[2..]) != 0 && CabFormat.Method(method) is 0 or 1 or 3)
                return method;
        }
        return 0x1503;
    }

    private static int WrittenBlockMaximum(ushort method) => CabFormat.Method(method) switch
    {
        0 => CabFormat.MaxStoredBlock,
        1 => CabMszipBlockMaximum,
        3 => 36864,
        _ => throw ArchiveManifestMember.Invalid(),
    };
    private const int CabMszipBlockMaximum = CabFormat.FrameBytes + 7;

    private static (ushort Time, ushort Date, bool Adjusted) DosTime(ArchiveTransformInput input)
    {
        long localSeconds = checked(input.ModifiedTimestamp.Seconds + input.LocalOffsetMinutes * 60L);
        var (time, date) = ArchiveZipMetadata.DosDateTime(localSeconds);
        return (time, date, localSeconds < 315532800L || localSeconds >= 4354819200L);
    }

    private static ArchiveWriteException Refusal(string id, string text,
        ArchiveWriteReason reason = ArchiveWriteReason.InvalidRequest)
    {
        var error = new ArchiveWriteException(reason, text);
        error.Data[ArchiveWriteMessages.UserMessageKey] = text;
        error.Data[CabTexts.RefusalIdKey] = id;
        return error;
    }

    private sealed record DraftFile(string Name, long Length, string Sha256, ushort Attribs, ushort Date,
        ushort Time, byte[] NameBytes, int SourceMember, int InputId, string? OriginalName);

    private sealed class DraftFolder(ushort method, int sourceFolder, bool raw, List<DraftFile> files)
    {
        internal ushort TypeCompress { get; } = method;
        internal int SourceFolder { get; } = sourceFolder;
        internal bool Raw { get; } = raw;
        internal List<DraftFile> Files { get; } = files;
        internal long UncompressedBytes => Files.Sum(file => file.Length);
    }
}
