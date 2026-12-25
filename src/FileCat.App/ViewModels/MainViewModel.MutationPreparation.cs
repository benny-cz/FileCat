using FileCat.Core.Archives;
using FileCat.App.Services;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;
using FileCat.Core.Threading;
using FileCat.App.Messages;
using FileCat.Core.Localization;

namespace FileCat.App.ViewModels;

public sealed partial class MainViewModel
{
    private sealed record ArchivePreparation(ArchiveBaseline Baseline, HashSet<string> Names, Dictionary<string, int> Copies)
    {
        public LocalizedText? Cost => Baseline.Length >= 64L * 1024 * 1024 ? MutationPreparationMsg.WholeArchiveRewrittenText(Baseline.Length) : null;
    }

    /// <summary>The revision and central directory belong to one preparation, captured before approval.</summary>
    private async Task<ArchivePreparation?> PrepareArchiveAsync(Location folder, bool names = false, PreparationScope? scope = null)
    {
        var container = folder.Container!; var archive = ArchiveFile(folder); var fs = Services.Platform.FileOperations;
        void Check() { if (Services.Io.IsStopped) throw new OperationCanceledException(); scope?.Check(); }
        try
        {
            var result = await Services.Io.Run(Services.Providers.For(container).GetDeviceKey(container), IoPriority.Normal, _ =>
            {
                Check();
                ArchiveBaseline ReadRevision()
                {
                    Check(); var info = fs.TryGetInfo(archive) ?? throw Fault.Attach(new FileNotFoundException(MutationPreparationMsg.ArchiveNoLongerExists, archive), MutationPreparationMsg.ArchiveNoLongerExistsText);
                    if (info.IsDirectory) throw Fault.New<IOException>(MutationPreparationMsg.ArchiveIsFolderText);
                    if (info.IsReadOnly) throw Fault.New<UnauthorizedAccessException>(MutationPreparationMsg.ArchiveFileReadOnlyText);
                    var revision = ArchiveBaseline.OfForMutation(archive, Check);
                    if (revision.Length != info.Size || revision.LastWriteUtcTicks != info.ModifiedUtc.Ticks)
                        throw Fault.New<IOException>(MutationPreparationMsg.ArchiveChangedMeanwhileText);
                    return revision;
                }
                var baseline = ReadRevision();
                using var source = new ArchiveMutationReadStream(archive);
                // The names the update will see (ArchiveLegacyNames), so name conflicts are judged on them.
                using var zip = ArchiveLegacyNames.OpenZip(source, leaveOpen: true);
                if (zip.Entries.Count > ZipProvider.MaxEntries) throw Fault.New<InvalidDataException>(MutationPreparationMsg.TooManyMembersText(ZipProvider.MaxEntries));
                var taken = new HashSet<string>(StringComparer.Ordinal); var copies = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var entry in zip.Entries)
                {
                    Check(); string member = ArchivePaths.Normalize(entry.FullName).TrimEnd('/');
                    if (!entry.FullName.EndsWith('/')) copies[member] = copies.GetValueOrDefault(member) + 1;
                    if (names)
                        for (string path = member; path.Length > 0 && taken.Add(path);)
                        {
                            Check(); if (taken.Count > ZipProvider.MaxEntries) throw Fault.New<InvalidDataException>(MutationPreparationMsg.TooManyNamesText);
                            path = path.LastIndexOf('/') is var slash and >= 0 ? path[..slash] : "";
                        }
                }
                if (ReadRevision() != baseline) throw Fault.New<IOException>(MutationPreparationMsg.ArchiveChangedMeanwhileText);
                return new ArchivePreparation(baseline, taken, copies);
            }); // Keep the owner until an active native call has returned.
            Check(); return result;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            if (!Services.Io.IsStopped && (scope is null || scope.Current)) Notify(MutationPreparationMsg.CannotReadArchiveText(ErrorText.ForPeople(ex)), true);
            return null;
        }
    }

    private async Task<T> MutationIoAsync<T>(string path, Func<T> read, Action check)
    {
        check(); var location = Location.FileSystem(path);
        var result = await Services.Io.Run(Services.Providers.For(location).GetDeviceKey(location), IoPriority.Normal, _ => { check(); return read(); });
        check(); return result;
    }

    /// <summary>Hold the account owner within the scheduler call through a direct write and its cleanup.</summary>
    private async Task<T> OwnedMutationIoAsync<T>(string path, Func<T> write, Action check)
    {
        check(); var location = Location.FileSystem(path);
        var result = await Services.Io.Run(Services.Providers.For(location).GetDeviceKey(location), IoPriority.Normal, _ =>
        {
            check();
            using var owner = Services.Jobs.BeginDirectMutation();
            check();
            return write();
        });
        check(); return result;
    }
}
