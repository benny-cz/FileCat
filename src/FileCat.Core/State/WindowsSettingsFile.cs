using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.State;

/// <summary>Coordinates ordinary Windows settings writers and owns the checked appearance replacement.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsSettingsFile(string path)
{
    [Technical]
    private const string BackupPattern = ".appearance-*.bak";
    private static readonly JsonDocumentOptions ReadOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        AllowDuplicateProperties = false,
    };
    [Technical]
    private readonly string _mutexName = @"Global\FileCat-Settings-" +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));
    private string? _revision;
    private JsonObject? _lastLocal;
    private StateLoadStatus _loadStatus;

    public AppSettings Load(out StateLoadStatus status)
    {
        var settings = JsonFileStore.Load(path, StateJsonContext.Default.AppSettings, AppSettings.CurrentSchema,
            () => new AppSettings(), out status, out var primary);
        _revision = Revision(primary);
        _lastLocal = SerializeSettings(settings);
        _loadStatus = status;
        return settings;
    }

    public AppSettings ReadSaved()
    {
        RequireNormal();
        return ReadSnapshot(path).Settings;
    }

    public void Save(AppSettings settings)
    {
        RequireNormal();
        if (_lastLocal is null) throw Fault.New<InvalidOperationException>(StateMsg.LoadSettingsBeforeSavingThemText);
        if (_loadStatus is StateLoadStatus.NewerSchemaReadOnly or StateLoadStatus.OversizedReadOnly or StateLoadStatus.UnavailableReadOnly)
            throw Fault.New<IOException>(StateMsg.NormalSettingsReadOnlyText);
        JsonObject mine = SerializeSettings(settings);
        var changed = StateJsonMerge.Changes(_lastLocal, mine);
        WithWriterLock(() =>
        {
            var current = ReadPrimary();
            JsonObject next = mine;
            if (_loadStatus == StateLoadStatus.Loaded && current is not null)
            {
                var saved = ParseSnapshot(current);
                // A stale timer save does not claim another window's revision. Appearance review keeps
                // its stricter full-file revision check, while ordinary edits merge disjoint fields.
                if (changed.Count == 0) { CheckRevision(current, _revision); return; }
                JsonObject modeled = SerializeSettings(saved.Settings);
                JsonObject before = (JsonObject)saved.Json.DeepClone();
                foreach (string[] key in changed)
                {
                    JsonNode? theirs = StateJsonMerge.At(modeled, key);
                    JsonNode? ours = StateJsonMerge.At(mine, key);
                    if (!JsonNode.DeepEquals(theirs, StateJsonMerge.At(_lastLocal!, key)) &&
                        !JsonNode.DeepEquals(theirs, ours))
                        throw Fault.New<IOException>(StateMsg.SavedSettingsChangedInAnotherSessionText(StateFileKind.Settings, string.Join('.', key)));
                    StateJsonMerge.Set(saved.Json, key, ours);
                }
                next = saved.Json;
                if (JsonNode.DeepEquals(before, next))
                {
                    _revision = saved.Revision;
                    _lastLocal = mine;
                    return;
                }
            }
            else CheckRevision(current, _revision);
            byte[] bytes = Serialize(next);
            string? expectedRevision = Revision(current);
            JsonFileStore.SaveSettingsBytes(path, bytes, () => Revision(ReadPrimary()) == expectedRevision,
                preserveExistingBackup: _loadStatus == StateLoadStatus.RecoveredFromBackup);
            _revision = Revision(bytes);
            _lastLocal = mine;
            _loadStatus = StateLoadStatus.Loaded;
        });
    }

    public sealed class Review
    {
        internal Review(WindowsSettingsFile owner, string revision, byte[] candidate, AppSettings before, AppSettings after)
        {
            Owner = owner;
            Revision = revision;
            Candidate = candidate;
            Before = before;
            After = after;
            Changes = AppearanceTransferV2.DescribeChanges(before, after);
        }

        internal WindowsSettingsFile Owner { get; }
        internal string Revision { get; }
        internal byte[] Candidate { get; }
        internal AppSettings Before { get; }
        internal AppSettings After { get; }
        public IReadOnlyList<LocalizedText> Changes { get; }
    }

    public Review ReviewReplacement(AppearanceTransfer transfer) => MakeReview(transfer.Patch);

    public Review ReviewUndo()
    {
        RequireNormal();
        string? backup = Directory.EnumerateFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + BackupPattern)
            .OrderByDescending(Path.GetFileName, StringComparer.Ordinal).FirstOrDefault();
        if (backup is null) throw Fault.New<IOException>(StateMsg.ThisProfileHasNoAppearanceReplacementText);
        var previous = ReadSnapshot(backup);
        return MakeReview(json => AppearanceTransferV2.RestoreFields(json, previous.Json));
    }

    private Review MakeReview(Action<JsonObject> patch)
    {
        RequireNormal();
        var current = ReadSnapshot(path);
        if (current.Revision != _revision)
            throw Fault.New<IOException>(StateMsg.SavedSettingsChangedReopenFileCatToText);
        patch(current.Json);
        byte[] candidate = Serialize(current.Json);
        return new Review(this, current.Revision, candidate, current.Settings, ParseSnapshot(candidate).Settings);
    }

    public string ReplaceAppearance(Review review, AppSettings live)
    {
        RequireNormal();
        if (review.Owner != this) throw Fault.New<IOException>(StateMsg.ThisReviewDifferentProfileWindowText);
        if (review.Changes.Count == 0) throw Fault.New<IOException>(StateMsg.ThereNoAppearanceChangesToSaveText);
        string? retainedBackup = null;
        WithWriterLock(() =>
        {
            byte[]? original = ReadPrimary();
            CheckRevision(original, review.Revision);
            CheckRevision(original, _revision);
            if (original is null) throw Fault.New<IOException>(StateMsg.SavedSettingsFileMissingText);
            var target = new FileInfo(path);
            if ((target.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Encrypted | FileAttributes.ReadOnly)) != 0)
                throw Fault.New<IOException>(StateMsg.ThisSettingsFileCannotSafelyBackedText);
            var access = target.GetAccessControl(AccessControlSections.Access);
            access.SetAccessRuleProtection(isProtected: true, preserveInheritance: true);

            string backup = PathUtil.Beside(path, FormattableString.Invariant($".appearance-{DateTime.UtcNow:yyyyMMddHHmmssfffffff}-{Guid.NewGuid():N}.bak"));
            string stage = PathUtil.Beside(path, $".appearance-{Guid.NewGuid():N}.tmp");
            string recovery = PathUtil.Beside(backup, ".recovery");
            string backupStage = PathUtil.Beside(recovery, ".tmp");
            bool ownsStage = false;
            bool ownsBackupStage = false;
            try
            {
                WriteNew(backupStage, original, access);
                ownsBackupStage = true;
                CheckRevision(ReadBytes(backupStage), review.Revision);
                File.Move(backupStage, recovery);
                ownsBackupStage = false;
                retainedBackup = recovery;
                WriteNew(stage, review.Candidate, access);
                ownsStage = true;
                CheckRevision(ReadPrimary(), review.Revision);
                // Keep the verified backup even if Windows reports a partial replacement failure.
                // An ordinary FileCat save cannot enter this section concurrently.
                File.Replace(stage, path, backup);
                ownsStage = false;
                retainedBackup = backup;
                TryDelete(recovery);
            }
            catch (Exception ex) when (retainedBackup is not null && ex is IOException or UnauthorizedAccessException)
            {
                throw Fault.New<IOException>(StateMsg.AppearanceReplacementDidNotCompleteOriginalText(PathValue.Local(retainedBackup), ErrorText.ForPeople(ex)), ex);
            }
            finally
            {
                if (ownsStage) TryDelete(stage);
                if (ownsBackupStage) TryDelete(backupStage);
            }

            _revision = Revision(review.Candidate);
            _loadStatus = StateLoadStatus.Loaded;
            AppearanceTransferV2.ApplyChanges(live, review.Before, review.After);
            _lastLocal = SerializeSettings(live);
        });
        return retainedBackup!;
    }

    private static void WriteNew(string file, byte[] bytes, FileSecurity access)
    {
        using var output = new FileInfo(file).Create(FileMode.CreateNew, FileSystemRights.Write,
            FileShare.None, 4096, FileOptions.WriteThrough, access);
        try
        {
            output.Write(bytes);
            output.Flush(flushToDisk: true);
        }
        catch
        {
            output.Dispose();
            TryDelete(file);
            throw;
        }
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void RequireNormal()
    {
        if (WindowsTokenAuthority.IsHighIntegrity)
            throw Fault.New<IOException>(StateMsg.OpenFileCatNormallyToAccessSavedText);
    }

    private void WithWriterLock(Action action)
    {
        using var mutex = new Mutex(false, _mutexName);
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(2))) throw Fault.New<IOException>(StateMsg.AnotherWindowSavingThisProfileTryText);
        }
        catch (AbandonedMutexException) { }
        try { action(); }
        finally { mutex.ReleaseMutex(); }
    }

    private byte[]? ReadPrimary()
    {
        try { return ReadBytes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static byte[] ReadBytes(string file)
    {
        using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length > JsonFileStore.MaxStateBytes) throw Fault.New<IOException>(StateMsg.SavedSettingsExceedSafeSizeLimitText(StateFileKind.Settings));
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw Fault.New<IOException>(StateMsg.SavedSettingsChangedWhileBeingReadText);
        return bytes;
    }

    private static (JsonObject Json, AppSettings Settings, string Revision) ReadSnapshot(string file) =>
        ParseSnapshot(ReadBytes(file));

    private static (JsonObject Json, AppSettings Settings, string Revision) ParseSnapshot(byte[] bytes)
    {
        try
        {
            ReadOnlySpan<byte> jsonBytes = bytes;
            if (jsonBytes.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) jsonBytes = jsonBytes[3..];
            var json = JsonNode.Parse(jsonBytes, documentOptions: ReadOptions) as JsonObject
                ?? throw Fault.New<IOException>(StateMsg.SavedSettingsNotJsonObjectText(StateFileKind.Settings));
            var settings = json.Deserialize(StateJsonContext.Default.AppSettings)
                ?? throw Fault.New<IOException>(StateMsg.SavedSettingsEmptyText(StateFileKind.Settings));
            if (settings.SchemaVersion > AppSettings.CurrentSchema)
                throw Fault.New<IOException>(StateMsg.SavedSettingsWrittenByNewerFileCatText(StateFileKind.Settings));
            return (json, settings, Revision(bytes)!);
        }
        catch (JsonException ex) { throw Fault.New<IOException>(StateMsg.SavedSettingsCouldNotReadText, ex); }
    }

    private static JsonObject SerializeSettings(AppSettings settings) =>
        JsonSerializer.SerializeToNode(settings, StateJsonContext.Default.AppSettings)!.AsObject();

    private static byte[] Serialize(JsonObject json)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        if (bytes.Length > JsonFileStore.MaxStateBytes) throw Fault.New<IOException>(StateMsg.SettingsExceedSafeSizeLimitText);
        return bytes;
    }

    private static string? Revision(byte[]? bytes) => bytes is null ? null : Convert.ToHexString(SHA256.HashData(bytes));

    private static void CheckRevision(byte[]? current, string? expected)
    {
        if (Revision(current) != expected)
            throw Fault.New<IOException>(StateMsg.SavedSettingsChangedReopenFileCatBeforeText);
    }
}
