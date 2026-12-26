using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.State;

public enum StateLoadStatus
{
    /// <summary>Loaded the primary file.</summary>
    Loaded,
    /// <summary>No file yet; defaults are used.</summary>
    Missing,
    /// <summary>The primary file was unreadable; the last-known-good copy was used.</summary>
    RecoveredFromBackup,
    /// <summary>Both copies were unreadable; defaults are used and the corrupt file was preserved.</summary>
    CorruptUsingDefaults,
    /// <summary>Written by a newer FileCat; loaded read-only so it is never overwritten (plan §19.1).</summary>
    NewerSchemaReadOnly,
    /// <summary>Too large to read safely; defaults or a backup are used without replacing the original.</summary>
    OversizedReadOnly,
    /// <summary>Unreadable or non-regular input; defaults or a backup are used without replacing the original.</summary>
    UnavailableReadOnly,
}

public interface IVersionedState
{
    int SchemaVersion { get; set; }
}

/// <summary>
/// Versioned JSON persistence with atomic replacement and a last-known-good copy. A corrupt file is
/// kept aside instead of being overwritten, and a newer schema opens read-only.
/// </summary>
public static class JsonFileStore
{
    internal const int MaxStateBytes = 8 * 1024 * 1024;

    public static T Load<T>(string path, JsonTypeInfo<T> typeInfo, int currentSchema, Func<T> defaults, out StateLoadStatus status)
        where T : class, IVersionedState =>
        Load(path, typeInfo, currentSchema, defaults, out status, out _);

    /// <summary>Load state and retain the exact primary revision observed for a later conditional save.</summary>
    public static T LoadWithRevision<T>(string path, JsonTypeInfo<T> typeInfo, int currentSchema, Func<T> defaults,
        out StateLoadStatus status, out string? revision) where T : class, IVersionedState
    {
        T value = Load(path, typeInfo, currentSchema, defaults, out status, out byte[]? primary);
        revision = primary is null ? null : Convert.ToHexString(SHA256.HashData(primary));
        return value;
    }

    /// <summary>Read a bounded, ordinary primary file for a conditional save; absent state has a null revision.</summary>
    public static string? ReadPrimaryRevision(string path)
    {
        if (!File.Exists(path)) return null;
        if (OperatingSystem.IsWindows() &&
            (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw Fault.New<IOException>(StateMsg.SavedStateNotOrdinaryFileText);
        using var stream = OperatingSystem.IsWindows()
            ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
            : new FileStream(UnixFiles.OpenRegularFileForRead(path), FileAccess.Read);
        if (stream.Length > MaxStateBytes) throw Fault.New<IOException>(StateMsg.SavedStateExceedsSafeSizeLimitText);
        byte[] bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw Fault.New<IOException>(StateMsg.SavedStateChangedDuringItsReadText);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    /// <summary>The bytes of an ordinary file, never of a link or a device; null when there is none.</summary>
    internal static byte[]? ReadPrimary(string path, int maxBytes = MaxStateBytes)
    {
        if (OperatingSystem.IsWindows())
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(path); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw Fault.New<IOException>(StateMsg.SavedStateNotOrdinaryFileText);
        }
        else
        {
            var facts = UnixFiles.Stat(path);
            if (facts is null) return null;
            if (facts is not { IsRegular: true, IsLink: false })
                throw Fault.New<IOException>(StateMsg.SavedStateNotOrdinaryFileText);
        }
        using var stream = OperatingSystem.IsWindows()
            ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
            : new FileStream(UnixFiles.OpenRegularFileForRead(path), FileAccess.Read);
        if (stream.Length > maxBytes)
            throw Fault.New<IOException>(StateMsg.SavedStateExceedsSafeSizeLimitText);
        byte[] bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw Fault.New<IOException>(StateMsg.SavedStateChangedDuringItsReadText);
        return bytes;
    }

    internal static T Load<T>(string path, JsonTypeInfo<T> typeInfo, int currentSchema, Func<T> defaults,
        out StateLoadStatus status, out byte[]? primary)
        where T : class, IVersionedState
    {
        primary = null;
        // An administrator window, or root (I655), takes nothing from state the ordinary account can change.
        if (ProcessAuthority.IsElevatedOrRoot)
        {
            status = StateLoadStatus.UnavailableReadOnly;
            return defaults();
        }
        if (!File.Exists(path) && !File.Exists(PathUtil.Beside(path, ".bak")))
        {
            status = StateLoadStatus.Missing;
            return defaults();
        }
        if (TryRead(path, typeInfo, out var value, out bool primaryOversized, out bool primaryUnavailable, out primary))
        {
            status = value!.SchemaVersion > currentSchema ? StateLoadStatus.NewerSchemaReadOnly : StateLoadStatus.Loaded;
            return value;
        }
        bool backupLoaded = TryRead(PathUtil.Beside(path, ".bak"), typeInfo, out var backup, out bool backupOversized, out bool backupUnavailable, out _);
        if (primaryUnavailable || backupUnavailable || primaryOversized || backupOversized)
        {
            // A state we cannot safely read may be valid or from a newer release. Never overwrite it automatically.
            status = primaryUnavailable || backupUnavailable ? StateLoadStatus.UnavailableReadOnly : StateLoadStatus.OversizedReadOnly;
            return backupLoaded ? backup! : defaults();
        }
        if (backupLoaded)
        {
            PreserveCorrupt(path);
            status = backup!.SchemaVersion > currentSchema ? StateLoadStatus.NewerSchemaReadOnly : StateLoadStatus.RecoveredFromBackup;
            return backup;
        }
        PreserveCorrupt(path);
        status = StateLoadStatus.CorruptUsingDefaults;
        return defaults();
    }

    private static bool TryRead<T>(string path, JsonTypeInfo<T> typeInfo, out T? value, out bool oversized,
        out bool unavailable, out byte[]? bytes) where T : class
    {
        bytes = null;
        value = null;
        oversized = false;
        unavailable = false;
        try
        {
            if (!File.Exists(path)) return false;
            using var fs = OperatingSystem.IsWindows()
                ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
                : new FileStream(UnixFiles.OpenRegularFileForRead(path), FileAccess.Read);
            if (fs.Length > MaxStateBytes) { oversized = true; return false; }
            byte[] read = new byte[checked((int)fs.Length)];
            fs.ReadExactly(read);
            if (fs.ReadByte() != -1) { oversized = true; return false; }
            bytes = read;
            using var bounded = new MemoryStream(bytes, writable: false);
            value = JsonSerializer.Deserialize(bounded, typeInfo);
            return value is not null;
        }
        catch (JsonException) { return false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            unavailable = true;
            return false;
        }
    }

    private static void PreserveCorrupt(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            using var source = OperatingSystem.IsWindows()
                ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
                : new FileStream(UnixFiles.OpenRegularFileForRead(path), FileAccess.Read);
            if (source.Length > MaxStateBytes) return;
            byte[] bytes = new byte[checked((int)source.Length)];
            source.ReadExactly(bytes);
            if (source.ReadByte() != -1) return;
            using var copy = new FileStream($"{path}.corrupt-{DateTime.UtcNow:yyyyMMddHHmmss}", FileMode.CreateNew, FileAccess.Write);
            copy.Write(bytes);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Writes to a temporary sibling, flushes, then replaces the target keeping the previous version as .bak.</summary>
    public static void Save<T>(string path, T value, JsonTypeInfo<T> typeInfo, Func<bool>? mayReplace = null) =>
        SaveCore(path, fs => JsonSerializer.Serialize(fs, value, typeInfo), createNew: false, mayReplace);

    /// <summary>Publishes a new state file atomically; a newly occupied name is never replaced.</summary>
    public static void SaveNew<T>(string path, T value, JsonTypeInfo<T> typeInfo) =>
        SaveCore(path, fs => JsonSerializer.Serialize(fs, value, typeInfo), createNew: true, mayReplace: null);

    /// <summary>
    /// Publishes settings text that was changed in place, as <see cref="Save"/> does, unless <paramref name="mayReplace"/>
    /// finds that the file is no longer the one the change was made to.
    /// </summary>
    public static void SaveSettingsBytes(string path, byte[] bytes, Func<bool> mayReplace,
        bool preserveExistingBackup = false) =>
        SaveCore(path, fs => fs.Write(bytes), createNew: false, mayReplace, preserveExistingBackup);

    private static void SaveCore(string path, Action<FileStream> write, bool createNew, Func<bool>? mayReplace,
        bool preserveExistingBackup = false)
    {
        if (ProcessAuthority.IsElevatedOrRoot)
            throw Fault.New<IOException>(StateMsg.FileCatDoesNotSaveUserProfileText(ProcessAuthority.Account));
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        if (!OperatingSystem.IsWindows())
        {
            // A same-user replacement must not turn the save/backup path into a blocking FIFO or device.
            foreach (string existing in new[] { path, PathUtil.Beside(path, ".bak") })
                if (UnixFiles.Stat(existing) is { IsRegular: false })
                    throw Fault.New<IOException>(StateMsg.StateBackupPathNotRegularFileText);
        }
        // A new name may have concurrent creators. Unix also needs an exclusive sibling to avoid crash-left FIFOs.
        bool exclusive = createNew || !OperatingSystem.IsWindows();
        var tmp = exclusive ? PathUtil.Beside(path, ".tmp-" + Guid.NewGuid().ToString("N")) : PathUtil.Beside(path, ".tmp");
        try
        {
            var options = new FileStreamOptions
            {
                Mode = exclusive ? FileMode.CreateNew : FileMode.Create,
                Access = FileAccess.Write, Share = FileShare.None,
                BufferSize = 4096, Options = FileOptions.WriteThrough,
            };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            long writtenBytes;
            using (var fs = new FileStream(tmp, options))
            {
                write(fs);
                writtenBytes = fs.Length;
                if (writtenBytes <= MaxStateBytes) fs.Flush(flushToDisk: true);
            }
            if (writtenBytes > MaxStateBytes)
                throw Fault.New<IOException>(StateMsg.StateExceedsLimitText(MaxStateBytes));
            if (createNew)
            {
                File.Move(tmp, path, overwrite: false);
                return;
            }
            if (mayReplace is not null && !mayReplace())
                throw Fault.New<IOException>(StateMsg.SavedStateChangedBeforeItCouldText);
            // A recovered primary is corrupt. Keep the last known good backup rather than
            // rotating that corrupt primary over it during the first repaired save.
            if (preserveExistingBackup)
            {
                File.Move(tmp, path, overwrite: true);
                return;
            }
            if (File.Exists(path))
            {
                try
                {
                    File.Replace(tmp, path, PathUtil.Beside(path, ".bak"), ignoreMetadataErrors: true);
                    return;
                }
                catch (PlatformNotSupportedException) { }
                catch (IOException) { }
                if (OperatingSystem.IsWindows()) File.Copy(path, PathUtil.Beside(path, ".bak"), overwrite: true);
                else
                {
                    // A failed Replace fallback still must not open a replaced special-file pathname.
                    using var source = new FileStream(UnixFiles.OpenRegularFileForRead(path), FileAccess.Read);
                    string backupTemp = PathUtil.Beside(path, ".bak.tmp-" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        using (var backup = new FileStream(backupTemp, options))
                        {
                            source.CopyTo(backup);
                            backup.Flush(flushToDisk: true);
                        }
                        File.Move(backupTemp, PathUtil.Beside(path, ".bak"), overwrite: true);
                    }
                    finally { if (File.Exists(backupTemp)) File.Delete(backupTemp); }
                }
            }
            File.Move(tmp, path, overwrite: true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
}
