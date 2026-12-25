using System.Buffers.Binary;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using FileCat.Core.FileSystem;
using FileCat.Core.Inspect;
using FileCat.Core.Localization;
using FileCat.Core.Records;
using FileCat.Platform.Windows.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Platform.Windows;

public sealed unsafe partial class WindowsFileRecords
{
    // Both tiers read with Cloud Files placeholders exposed on this thread, so another provider's placeholder is described
    // as one (FILECAT_CLOUD_PLACEHOLDER_EXPOSURE_PLAN.md); the reads themselves are unchanged and request no data.
    public FileDetailsSnapshot ReadSummary(string path, CancellationToken ct) => ReadMetadata(path, ct).Summary;

    /// <summary>Read the entry and its native times through one metadata-only, no-follow handle.</summary>
    public FileDetailsReport ReadMetadata(string path, CancellationToken ct) =>
        PlaceholderView.Exposed(() => ReadDetails(path, fullReport: false, ct));

    public FileDetailsReport ReadFull(string path, FileDetailsPolicy policy, CancellationToken ct)
    {
        if (policy != FileDetailsPolicy.MetadataOnly) throw Fault.New<NotSupportedException>(WindowsMsg.DetailsMetadataOnlyText);
        return PlaceholderView.Exposed(() => ReadDetails(path, fullReport: true, ct));
    }

    private static FileDetailsReport ReadDetails(string path, bool fullReport, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ct.ThrowIfCancellationRequested();
        string full = Path.GetFullPath(path);
        using var item = CreateFile(WindowsFileOperations.Long(full), FileReadAttributes | Synchronize, ShareAll, 0,
            OpenExisting, BackupSemantics | OpenReparsePoint, 0);
        if (item.IsInvalid)
        {
            int error = Marshal.GetLastPInvokeError();
            var problem = WindowsMsg.MetadataNotOpenedText(SystemText(error));
            throw error switch
            {
                2 or 3 or 53 or 67 => Fault.Attach(new FileNotFoundException(problem.ToString(), full), problem),
                5 or 65 => Fault.New<UnauthorizedAccessException>(problem),
                _ => Fault.New<IOException>(problem),
            };
        }
        ct.ThrowIfCancellationRequested();
        bool Query(int infoClass, Span<byte> bytes)
        {
            ct.ThrowIfCancellationRequested();
            bytes.Clear();
            bool success = Info(item, infoClass, bytes);
            ct.ThrowIfCancellationRequested();
            return success;
        }

        Span<byte> basic = stackalloc byte[40], standard = stackalloc byte[24], id = stackalloc byte[24], tag = stackalloc byte[8];
        bool hasBasic = Query(0, basic), hasStandard = Query(1, standard), hasId = Query(18, id);
        uint attributes = hasBasic ? BinaryPrimitives.ReadUInt32LittleEndian(basic[32..]) : 0;
        bool reparse = hasBasic && (attributes & (uint)FileAttributes.ReparsePoint) != 0;
        bool hasTag = reparse && Query(9, tag);
        uint reparseTag = hasTag ? BinaryPrimitives.ReadUInt32LittleEndian(tag[4..]) : 0;
        bool folder = hasStandard ? standard[21] != 0 : hasBasic && (attributes & (uint)FileAttributes.Directory) != 0;
        var kind = hasStandard || hasBasic ? folder ? FileObjectKind.Directory : FileObjectKind.File : FileObjectKind.Unknown;
        if (reparseTag == ReparseLinks.SymbolicLinkTag) kind = FileObjectKind.SymbolicLink;

        ct.ThrowIfCancellationRequested();
        char* label = stackalloc char[261], fs = stackalloc char[261];
        bool hasVolume = GetVolumeInformationByHandle(item, label, 261, out uint serial, out _, out uint caps, fs, 261);
        ct.ThrowIfCancellationRequested();
        string format = hasVolume ? new string(fs) : "";
        var scope = folder && !reparse ? FactScope.DirectoryPolicy : FactScope.Entry;
        LocalizedText BasicSource = WindowsMsg.CallOnHeldObjectText("FileBasicInfo"), StandardSource = WindowsMsg.CallOnHeldMainStreamText("FileStandardInfo");
        ObservedFact<T> Known<T>(T value, FactScope s, LocalizedText source) => ObservedFact<T>.Known(value, s, source);
        ObservedFact<T> Failed<T>(FactScope s, LocalizedText source) => ObservedFact<T>.Unavailable(FactState.Failed, s, source, WindowsMsg.MetadataFieldNotReturnedText);
        ObservedFact<bool> State(uint bit, uint capability, FactScope s) => !hasBasic || !hasVolume
            ? Failed<bool>(s, BasicSource)
            : (caps & capability) == 0 ? ObservedFact<bool>.Unavailable(FactState.Unsupported, s, BasicSource, WindowsMsg.VolumeLacksCapabilityText)
            : Known((attributes & bit) != 0, s, BasicSource);

        var snapshot = new FileDetailsSnapshot(full, DateTimeOffset.UtcNow, Guid.NewGuid())
        {
            Kind = kind,
            Identity = hasId ? Known(new DetailsIdentity(BinaryPrimitives.ReadUInt64LittleEndian(id).ToString("X16"),
                BinaryPrimitives.ReadUInt128LittleEndian(id[8..]).ToString("X32")) { WindowsFileId = true }, FactScope.Entry, ReportValues.Code("FileIdInfo")) : Failed<DetailsIdentity>(FactScope.Entry, ReportValues.Code("FileIdInfo")),
            FileSystem = hasVolume ? Known(format, FactScope.Volume, ReportValues.Code("GetVolumeInformationByHandleW")) : Failed<string>(FactScope.Volume, ReportValues.Code("GetVolumeInformationByHandleW")),
            NativeAttributes = hasBasic ? Known((ulong)attributes, FactScope.Entry, BasicSource) : Failed<ulong>(FactScope.Entry, BasicSource),
            LogicalSize = hasStandard && !folder ? Known(BinaryPrimitives.ReadInt64LittleEndian(standard[8..]), FactScope.MainData, StandardSource) : FileDetailsSnapshot.Unknown<long>(FactScope.MainData, WindowsMsg.FolderContentsNotCountedText),
            Allocated = hasStandard ? Known(BinaryPrimitives.ReadInt64LittleEndian(standard), folder ? FactScope.Entry : FactScope.MainData, StandardSource) : Failed<long>(FactScope.MainData, StandardSource),
            LinkCount = hasStandard ? Known(BinaryPrimitives.ReadUInt32LittleEndian(standard[16..]), FactScope.Entry, StandardSource) : Failed<uint>(FactScope.Entry, StandardSource),
            ReparsePoint = reparse,
            ReparseTag = reparse ? hasTag ? Known(reparseTag, FactScope.Entry, ReportValues.Code("FileAttributeTagInfo"))
                : ObservedFact<uint>.Unavailable(FactState.Failed, FactScope.Entry, ReportValues.Code("FileAttributeTagInfo"), WindowsMsg.ReparseTypeUnavailableText)
                : ObservedFact<uint>.Unavailable(hasBasic ? FactState.NotApplicable : FactState.Failed, FactScope.Entry, BasicSource, WindowsMsg.NoReparseTagText),
            Compression = reparse ? FileDetailsSnapshot.Unknown<bool>(FactScope.MainData, WindowsMsg.ReparseBackingSeparateText) : State(0x800, 0x10, folder ? scope : FactScope.MainData),
            FileEncryption = State(0x4000, 0x20000, scope),
            CompressionLabel = format == "NTFS" ? WindowsMsg.CompressionOfNtfsVolumeText : WindowsMsg.CompressionOfFileSystemText,
            EncryptionLabel = ReportValues.Code("EFS"),
            Restrictions = hasBasic ? Known(RecordText.Attributes(attributes), FactScope.Entry, BasicSource) : Failed<LocalizedText>(FactScope.Entry, BasicSource),
            Cloud = hasBasic && (ReparsePresentation.IsCloudTag(reparseTag) || (attributes & 0x580000) != 0)
                ? Known(CloudFiles.Observe((FileAttributes)attributes, inSyncRoot: false, reparseTag, enumerationAttributes: false), FactScope.Entry, BasicSource)
                : FileDetailsSnapshot.Unknown<CloudObservation>(FactScope.Entry),
            Sparse = hasBasic ? Known((attributes & 0x200) != 0, FactScope.Entry, Fmt.Parts(BasicSource, WindowsMsg.SparseIndicationOnlyText)) : Failed<bool>(FactScope.Entry, BasicSource),
            Notes = [WindowsMsg.QueriesShareOneHandleText,
                hasVolume ? WindowsMsg.ObservedVolumeSerialText(serial.ToString("X8", CultureInfo.InvariantCulture)) : WindowsMsg.VolumeMetadataUnavailableText]
        };

        // Only supported stored filesystem names are requested. No target check, content read, raw device or legacy reader.
        if (reparseTag is ReparseLinks.SymbolicLinkTag or ReparseLinks.MountPointTag)
        {
            byte[] output = new byte[16 * 1024];
            ct.ThrowIfCancellationRequested();
            int error = Ioctl(item, FsctlGetReparsePoint, [], output, out int returned);
            ct.ThrowIfCancellationRequested();
            StoredLinkTarget? target = null;
            if (error == 0 && returned is >= 8 and <= 16 * 1024 && BinaryPrimitives.ReadUInt32LittleEndian(output) == reparseTag)
            {
                int size = BinaryPrimitives.ReadUInt16LittleEndian(output.AsSpan(4));
                if (size <= returned - 8) target = ReparsePresentation.ParseLink(reparseTag, output.AsSpan(8, size));
            }
            snapshot = snapshot with { Target = target is not null ? Known(target, FactScope.Entry, ReportValues.Code("FSCTL_GET_REPARSE_POINT"))
                : ObservedFact<StoredLinkTarget>.Unavailable(FactState.Failed, FactScope.Entry, ReportValues.Code("FSCTL_GET_REPARSE_POINT"), WindowsMsg.StoredLinkUnavailableText) };
        }
        var fields = new List<InspectionField>();
        if (hasBasic)
        {
            fields.Add((WindowsMsg.FieldNativeAttributesText, RecordText.Attributes(attributes)));
            (string Key, LocalizedText Name)[] times = [(FileDetailsReport.Keys.Created, WindowsMsg.FieldCreatedText), (FileDetailsReport.Keys.Accessed, WindowsMsg.FieldAccessedText),
                (FileDetailsReport.Keys.Modified, WindowsMsg.FieldModifiedText), (FileDetailsReport.Keys.Changed, WindowsMsg.FieldChangedText)];
            for (int i = 0; i < 4; i++)
                fields.Add(new(times[i].Name, RecordText.Time(BinaryPrimitives.ReadInt64LittleEndian(basic[(8 * i)..]))) { Key = times[i].Key });
        }
        if (reparse) fields.Add((WindowsMsg.FieldReparseTagText, hasTag ? RecordText.ReparseTag(reparseTag) : WindowsMsg.ValueUnavailableText));
        ct.ThrowIfCancellationRequested();
        var metadata = new InspectionSection(WindowsMsg.SectionNativeMetadataText, fields.ToArray());
        bool wofTag = reparseTag == 0x80000017;
        if (!fullReport || !hasBasic || !hasStandard || (reparse && !wofTag) || format != "NTFS" ||
            (attributes & (0x1000u | 0x580000u)) != 0 || !StoragePaths.IsOrdinaryLocalPath(full) || !WindowsFileOperations.IsReplaceVolume(full))
            return FileDetailsReport.Metadata(snapshot, metadata);
        // A fixed drive letter can reach another provider through a parent. Qualify the volume of the held object.
        try { _ = WindowsStorageTransforms.ActualVolumeBinding(item, rootOnly: false, ct); }
        catch (StorageInspectionException) { return FileDetailsReport.Metadata(snapshot, metadata); }
        if (folder) return FileDetailsReport.Metadata(snapshot, metadata, DirectoryNamespaceSection(item, ct));

        var backing = WindowsStorageBacking.Query(item, ct);
        if (backing.External == true || wofTag)
        {
            var description = backing.Description ?? (backing.Provider is uint provider
                ? WindowsMsg.BackingOfProviderText(provider) : WindowsMsg.BackingUnknownText);
            return FileDetailsReport.Metadata(snapshot, metadata, new InspectionSection(WindowsMsg.SectionOverlayFilterText, [
                (WindowsMsg.FieldBackingText, description),
                (WindowsMsg.FieldObservationText, backing.External == true ? WindowsMsg.CallOnHeldObjectText("FSCTL_GET_EXTERNAL_BACKING") : WindowsMsg.AttributeTagOfText("FileAttributeTagInfo", "WOF")),
                (WindowsMsg.FieldScopeText, WindowsMsg.ScopeExternalBackingText),
            ]));
        }

        var sections = new List<InspectionSection> { metadata, RetrievalSection(item, ct) };
        var warnings = new List<LocalizedText> { WindowsMsg.MetadataReportOmitsText };
        bool collectRanges = hasId && (attributes & (uint)(FileAttributes.SparseFile | FileAttributes.Compressed)) != 0;
        if (collectRanges) sections.Add(AllocatedRangesSection(item, id, BinaryPrimitives.ReadInt64LittleEndian(standard[8..]), ct));
        else warnings.Add(WindowsMsg.AllocatedRangesWhereText);
        if (snapshot.LinkCount.Value > 1) sections.Add(HardLinkSection(item, ct));
        return new(snapshot, new(WindowsMsg.FullRecordMetadataOnlyText, sections.ToArray(), warnings.ToArray()), ReportContentKind.MetadataOnly);
    }

    private static InspectionSection DirectoryNamespaceSection(SafeFileHandle directory, CancellationToken ct)
    {
        var source = WindowsMsg.CallOnHeldFolderText("FileCaseSensitiveInfo");
        ct.ThrowIfCancellationRequested();
        int error = WindowsCaseSensitivity.ReadDirectoryFlag(directory, out bool caseSensitive);
        ct.ThrowIfCancellationRequested();
        var state = error switch
        {
            0 => FactState.Known,
            1 or 50 or 87 => FactState.Unsupported,
            5 => FactState.Denied,
            _ => FactState.Failed,
        };
        var flag = state == FactState.Known
            ? ObservedFact<bool>.Known(caseSensitive, FactScope.DirectoryPolicy, source)
            : ObservedFact<bool>.Unavailable(state, FactScope.DirectoryPolicy, source, SystemText(error));
        return new(WindowsMsg.SectionFolderNamespaceText, [(WindowsMsg.FieldCaseSensitiveFlagText, flag.Describe(enabled => enabled ? WindowsMsg.FlagSetText : WindowsMsg.FlagClearText)),
            (WindowsMsg.FieldScopeText, WindowsMsg.ScopeNameLookupText), (WindowsMsg.FieldObservationText, flag.Source)]);
    }
}
