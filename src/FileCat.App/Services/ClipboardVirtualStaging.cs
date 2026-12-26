using Avalonia.Platform.Storage;
using System.Runtime.InteropServices;
using FileCat.App.Messages;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.State;

namespace FileCat.App.Services;

/// <summary>Materializes a complete external Shell virtual-file selection for the ordinary copy job.</summary>
internal static partial class ClipboardVirtualStaging
{
    internal const int MaximumFiles = 1_000;
    internal const long MaximumBytes = 4L * 1024 * 1024 * 1024;
    [Technical]
    private const string Folder = "clipboard";
    private sealed record Entry(WindowsClipboardFileDrop.VirtualDescriptor Descriptor,
        string RelativePath, IStorageFile? File);

    internal sealed class Prepared(string directory, IReadOnlyList<string> paths, JobManager? jobs) : IDisposable
    {
        private bool _handedOff;
        private bool _disposed;
        internal IReadOnlyList<string> Paths { get; } = paths;
        internal bool CleanupDeferred { get; private set; }
        internal void HandOff() => _handedOff = true;
        internal void Complete() { _handedOff = false; Dispose(); }
        public void Dispose()
        {
            if (_disposed || _handedOff) return;
            _disposed = true;
            try
            {
                using var owner = jobs?.BeginDirectMutation();
                owner?.Verify();
                // Never through a link: one in the folder's place, or inside it, is removed itself.
                TemporarySweep.RemoveTree(directory);
                owner?.Verify();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
            { CleanupDeferred = true; }
        }
    }

    [LibraryImport("ole32.dll")]
    private static partial int OleInitialize(nint reserved);

    [LibraryImport("ole32.dll")]
    private static partial void OleUninitialize();

    internal static Task<Prepared> StageAsync(IReadOnlyList<IStorageItem> files,
        IReadOnlyList<WindowsClipboardFileDrop.VirtualDescriptor> descriptors, string tempRoot, JobManager? jobs = null)
    {
        if (WindowsTokenAuthority.IsHighIntegrity)
            throw Fault.New<InvalidOperationException>(ServicesMsg.VirtualFilesNotPastedElevatedText);
        if (descriptors.Count is 0 or > MaximumFiles || files.Count > descriptors.Count)
            throw Fault.New<InvalidOperationException>(ServicesMsg.VirtualSelectionIncompleteOrTooLargeText);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<Entry>(descriptors.Count);
        long declaredTotal = 0;
        int fileIndex = 0;
        foreach (var descriptor in descriptors)
        {
            var segments = descriptor.Name.Split('\\');
            if (descriptor.Name.Contains('/') || segments.Any(segment => SafeNames.Validate(segment) is not null)
                || !names.Add(descriptor.Name)
                || (segments.Length > 1 && !directories.Contains(string.Join('\\', segments[..^1]))))
                throw Fault.New<InvalidOperationException>(ServicesMsg.VirtualFilePathUnsafeText);
            IStorageFile? file = null;
            if (descriptor.IsDirectory)
            {
                directories.Add(descriptor.Name);
                // Some Shell adapters expose a directory placeholder as a virtual file; it has no
                // FileContents stream and must not consume the next real file's stream.
                if (fileIndex < files.Count && string.Equals(files[fileIndex].Name, descriptor.Name, StringComparison.Ordinal))
                    fileIndex++;
            }
            else
            {
                if (fileIndex >= files.Count || files[fileIndex] is not IStorageFile storage
                    || !string.Equals(storage.Name, descriptor.Name, StringComparison.Ordinal))
                    throw Fault.New<InvalidOperationException>(ServicesMsg.VirtualSelectionIncompleteOrOutOfOrderText);
                file = storage;
                fileIndex++;
                if (descriptor.Size is { } size)
                {
                    if (size > MaximumBytes - declaredTotal)
                        throw Fault.New<InvalidOperationException>(ServicesMsg.VirtualClipboardFilesExceedLimitText(MaximumBytes));
                    declaredTotal += size;
                }
            }
            entries.Add(new Entry(descriptor, Path.Combine(segments), file));
        }
        if (fileIndex != files.Count)
            throw Fault.New<InvalidOperationException>(ServicesMsg.VirtualSelectionIncompleteOrOutOfOrderText);

        var completion = new TaskCompletionSource<Prepared>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            int initialized = OleInitialize(0);
            try
            {
                if (initialized < 0) Marshal.ThrowExceptionForHR(initialized);
                completion.TrySetResult(StageOnSta(entries, tempRoot, jobs));
            }
            catch (Exception ex) { completion.TrySetException(ex); }
            finally { if (initialized >= 0) OleUninitialize(); }
        }) { IsBackground = true, Name = "FileCat virtual clipboard copy" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private static Prepared StageOnSta(IReadOnlyList<Entry> entries, string tempRoot, JobManager? jobs)
    {
        using var owner = jobs?.BeginDirectMutation();
        owner?.Verify();
        string parent = Path.Combine(tempRoot, Folder);
        Directory.CreateDirectory(parent);
        string directory = Path.Combine(parent, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var paths = new List<string>();
        var prepared = new Prepared(directory, paths, jobs);
        try
        {
            long total = 0;
            foreach (var entry in entries)
            {
                string target = Path.Combine(directory, entry.RelativePath);
                if (entry.Descriptor.IsDirectory)
                {
                    Directory.CreateDirectory(target);
                    if (!entry.Descriptor.Name.Contains('\\')) paths.Add(target);
                    continue;
                }
                var source = entry.File!;
                using var input = source.OpenReadAsync().GetAwaiter().GetResult();
                long fileBytes = 0;
                using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 128 * 1024, FileOptions.SequentialScan))
                {
                    byte[] buffer = new byte[128 * 1024];
                    int read;
                    while ((read = input.Read(buffer)) != 0)
                    {
                        if (read > MaximumBytes - total)
                            throw Fault.New<InvalidOperationException>(ServicesMsg.VirtualClipboardFilesExceedLimitText(MaximumBytes));
                        output.Write(buffer, 0, read);
                        total += read;
                        fileBytes += read;
                    }
                }
                if (entry.Descriptor.Size is { } expected && fileBytes != expected)
                    throw Fault.New<IOException>(ServicesMsg.VirtualFileSizeMismatchText);
                // The virtual stream does not expose its containing archive's provenance. Apply the
                // conservative Internet mark so extraction cannot silently remove a download warning.
                File.WriteAllText(target + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
                if (entry.Descriptor.ModifiedUtc is { } modified)
                    File.SetLastWriteTimeUtc(target, modified);
                if (!entry.Descriptor.Name.Contains('\\')) paths.Add(target);
            }
            owner?.Verify();
            return prepared;
        }
        catch
        {
            prepared.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Removes pasted virtual files older than <paramref name="age"/>, never through a link (I645): a link in place of a
    /// staged folder is removed itself, and nothing is swept when the temporary or the staging folder is itself a link.
    /// Not for an elevated or root FileCat (<see cref="AppServices.SweepTemporaryFolders"/>).
    /// </summary>
    internal static void Sweep(string tempRoot, TimeSpan age) => TemporarySweep.RemoveStaleFolders(tempRoot, Folder, age);
}
