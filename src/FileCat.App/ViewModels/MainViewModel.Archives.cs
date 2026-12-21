using System.IO.Compression;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Interactions;
using FileCat.Archives;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.ViewModels;

/// <summary>
/// ZIP creation and updates (plan §15, P5). Every change is one job that rebuilds the archive beside itself and
/// replaces it only when complete, verified, and still the version the user saw; the dialogs say that a change
/// rewrites the whole archive.
/// </summary>
public sealed partial class MainViewModel
{
    private const int MaxArchiveBatch = 100_000;

    /// <summary>The Shell's Send to compressed-folder handler can outlive our isolated context host.</summary>
    internal void PackFromWindowsSendTo(IReadOnlyList<string?> paths, TabViewModel origin)
    {
        if (!OperatingSystem.IsWindows() || !WindowsContextMenu.CanShow(paths) || Services.Io.IsStopped) return;
        var items = new List<ItemRef>(paths.Count);
        try
        {
            foreach (string path in paths.Select(p => p!))
            {
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0 && ReparseLinks.IsLink(path))
                {
                    Notify("Linked selections are not packed. Select the link's target explicitly.", true);
                    return;
                }
                items.Add(ItemRef.ForFileSystemPath(path,
                    (attributes & FileAttributes.Directory) != 0 ? EntryKind.Directory : EntryKind.File));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notify("Cannot pack this selection: " + ex.Message, true);
            return;
        }
        string folder = Path.GetDirectoryName(paths[0]!)!;
        string stem = items.Count == 1 && items[0].IsContainer ? items[0].Name : Path.GetFileNameWithoutExtension(items[0].Name);
        if (stem.Length == 0) stem = "archive";
        string archive = Path.Combine(folder, stem + ".zip");
        for (int suffix = 2; File.Exists(archive) || Directory.Exists(archive); suffix++)
        {
            if (suffix > 10_000) { Notify("No available ZIP name was found in this folder.", true); return; }
            archive = Path.Combine(folder, stem + " (" + suffix + ").zip");
        }
        var changes = items.Select(i => new ArchiveChange(i.IsContainer ? ArchiveChangeKind.AddFolder : ArchiveChangeKind.AddFile,
            i.Name, i.FileSystemPath)).ToList();
        string description = $"Pack {Formatters.Plural(items.Count, "item", "items")} into \"{Path.GetFileName(archive)}\"";
        // Where a ZIP route is composed for this folder, the new ZIP takes the worker profile (normal Deflate, as before) or
        // is refused with the worker's reason; the existing route stays only where no ZIP route is composed.
        var worker = new ArchivePlan(archive, null, changes, Profile: new ArchiveWriteProfile(ArchiveWriteFormat.Zip, compressionLevel: 0));
        if (Services.Jobs.CoversArchive(worker))
        {
            if (Services.Jobs.ArchiveAvailability(worker) is { Available: false } refused)
            { Notify("Cannot pack this selection: " + (refused.Reason ?? "Writing ZIP archives is unavailable here."), true); return; }
            try
            {
                Services.Jobs.SubmitArchive(worker, description: description, register: job =>
                {
                    if (origin.Location is { } context) _jobOrigins[job] = (origin, context);
                    _focusAfter[job] = Path.GetFileName(archive);
                });
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            { Notify("Cannot pack this selection: " + Formatters.SafeName(error.Message), true); }
            return;
        }
        SubmitArchive(new ArchivePlan(archive, null, changes, CompressionLevel.Optimal), items, Location.FileSystem(folder),
            description, Path.GetFileName(archive), origin);
    }

    private static string ArchiveFile(Location zip) => zip.Container?.Path ?? throw new InvalidOperationException("Not an archive location.");

    private static string MemberPath(ItemRef item) => item.Parent.Path.Length == 0 ? item.Name : item.Parent.Path + "/" + item.Name;

    private static string InArchive(Location folder, string name) => folder.Path.Length == 0 ? name : folder.Path + "/" + name;

    private bool CheckWritable(Location zip)
    {
        if (Services.Providers.For(zip) is ZipProvider provider && provider.WhyReadOnly(zip) is { } reason)
        {
            Notify(reason, true);
            return false;
        }
        return true;
    }

    private void SubmitArchive(ArchivePlan plan, IReadOnlyList<ItemRef> sources, Location? refreshed, string description, string? focus = null, TabViewModel? origin = null,
        QueueMode mode = QueueMode.Start, Location? originLocation = null)
    {
        if (Services.Io.IsStopped) return;
        var tab = origin ?? ActiveTab;
        var context = originLocation ?? tab?.Location;
        Services.Jobs.SubmitWithRegistration(new JobRequest
        {
            Kind = JobKind.ArchiveUpdate,
            Archive = plan,
            Sources = sources.ToList(),
            Destination = refreshed,
            Description = description,
            Mode = mode,
        }, job =>
        {
            if (tab is not null && context is not null) _jobOrigins[job] = (tab, context);
            if (focus is not null) _focusAfter[job] = focus;
        });
    }

    /// <summary>F5 into an archive folder: files and folders from disk are added; existing names ask once.</summary>
    private async Task AddToArchiveAsync(JobKind kind, IReadOnlyList<ItemRef> items, Location destination, TransferOptions options)
        => await AddToArchiveTransferAsync(kind, items, destination, options, null, QueueMode.Start, null);

    private async Task AddToArchiveTransferAsync(JobKind kind, IReadOnlyList<ItemRef> items, Location destination, TransferOptions options,
        string? newName, QueueMode mode, TabViewModel? sourceTab, Location? sourceContext = null)
    {
        if (items.Count == 0) return;
        if (newName is not null && (items.Count != 1 || ArchivePaths.Problem(newName) is not null))
        { Notify("Choose one valid member name for a single item in the archive.", true); return; }
        if (items.Any(i => i.FileSystemPath is null))
        {
            Notify("Only files and folders from disk can be added to an archive. Extract items from other archives first.", true);
            return;
        }
        if (options.Filter is not null)
        {
            // Adding would take every file of the folders, not only the matching ones.
            Notify("\"Only files matching\" is not available when adding to an archive; nothing was added. Mark the files to add instead.", true);
            return;
        }
        if (items.Count > MaxArchiveBatch) { Notify($"Add at most {MaxArchiveBatch:N0} items at a time.", true); return; }
        if (destination.Scheme == Schemes.Archive || ZipWorker(destination))
        {
            await AddToNativeArchiveAsync(kind, items, destination, options, newName, mode, sourceTab, sourceContext);
            return;
        }
        if (!CheckWritable(destination)) return;
        string archive = ArchiveFile(destination);
        var names = items.Select(i => InArchive(destination, newName ?? i.Name)).ToList();
        if (names.Distinct(StringComparer.Ordinal).Count() != names.Count)
        {
            Notify("Two selected items have the same name; an archive folder holds each name once.", true);
            return;
        }
        var origin = sourceTab ?? ActiveTab;
        var prepared = await PrepareArchiveAsync(destination, names: true);
        if (prepared is null) return;
        var baseline = prepared.Baseline; var existing = prepared.Names;
        bool replace = options.Conflicts == ConflictPolicy.Replace;
        int clashes = names.Count(existing.Contains);
        if (clashes > 0 && options.Conflicts is ConflictPolicy.Ask or ConflictPolicy.ReplaceIfNewer or ConflictPolicy.KeepBothRenameExisting or ConflictPolicy.KeepBothRenameIncoming)
        {
            var answer = await Dialogs.ShowCustomAsync("Names already in the archive",
                new TextBlock
                {
                    HorizontalAlignment = HorizontalAlignment.Left,
                    TextWrapping = TextWrapping.Wrap, MaxWidth = 620,
                    Text = $"{Formatters.Plural(clashes, "item has a name that already exists", "items have names that already exist")} in {Path.GetFileName(archive)}. Replace the members with the new files, or keep the members and skip those files?",
                },
                [new DialogButton("Cancel", "cancel", IsCancel: true), new DialogButton("Skip existing", "skip", IsDefault: true), new DialogButton("Replace", "replace", IsDanger: true)]);
            if (answer is not ("skip" or "replace")) return;
            replace = answer as string == "replace";
        }
        string cost = prepared.Cost;
        string verb = kind == JobKind.Move ? "Move" : "Add";
        if (cost.Length > 0 && !await Dialogs.ConfirmAsync("Update archive", $"{verb} {Formatters.Plural(items.Count, "item", "items")} to {Path.GetFileName(archive)}?{cost}", verb))
            return;
        var changes = items.Select(i => new ArchiveChange(i.IsContainer ? ArchiveChangeKind.AddFolder : ArchiveChangeKind.AddFile,
            InArchive(destination, newName ?? i.Name), i.FileSystemPath)).ToList();
        SubmitArchive(new ArchivePlan(archive, baseline, changes, ReplaceExisting: replace) { MoveSources = kind == JobKind.Move }, items, destination,
            $"{verb} {Formatters.Plural(items.Count, "item", "items")} to \"{Path.GetFileName(archive)}\"", origin: origin, mode: mode, originLocation: sourceContext);
    }

    private async Task DeleteArchiveMembersAsync(Location folder, IReadOnlyList<ItemRef> items)
    {
        if (!CheckWritable(folder)) return;
        if (items.Count > MaxArchiveBatch) { Notify($"Delete at most {MaxArchiveBatch:N0} members at a time.", true); return; }
        string archive = ArchiveFile(folder);
        var origin = ActiveTab;
        using var scope = origin is null ? null : new PreparationScope(origin, Services.Io);
        var prepared = await PrepareArchiveAsync(folder, scope: scope);
        if (prepared is null) return;
        int folders = items.Count(i => i.IsContainer), files = items.Count - folders;
        var parts = new List<string>();
        if (files > 0) parts.Add(Formatters.Plural(files, "member", "members"));
        if (folders > 0) parts.Add(Formatters.Plural(folders, "folder", "folders") + " with everything in them");
        bool duplicates = items.Any(i => i.Ordinal > 0);
        if (!await Dialogs.ConfirmAsync("Delete from archive",
                $"Delete {string.Join(" and ", parts)} from {Path.GetFileName(archive)}? This cannot be undone; archive members do not go to {RecycleText.Destination}." +
                (duplicates ? " Duplicate names are deleted one copy at a time, exactly as selected." : "") + prepared.Cost,
                "Delete", danger: true))
            return;
        var changes = items.Select(i => new ArchiveChange(ArchiveChangeKind.Delete, MemberPath(i),
            Ordinal: i.IsContainer || prepared.Copies.GetValueOrDefault(MemberPath(i)) <= 1 ? null : i.Ordinal)).ToList();
        SubmitArchive(new ArchivePlan(archive, prepared.Baseline, changes), items, folder,
            $"Delete {Formatters.Plural(items.Count, "item", "items")} from \"{Path.GetFileName(archive)}\"", origin: origin);
    }

    // External edit sessions still use the provider's catalog; their separate admission audit remains outstanding.
    private int Copies(ItemRef item) => Services.Providers.For(item.Parent) is ZipProvider zip ? zip.CopiesOf(item.Parent, item.Name) : 1;

    private async Task CreateArchiveFolderAsync(TabViewModel tab, Location folder)
    {
        if (!CheckWritable(folder)) return;
        string archive = ArchiveFile(folder);
        using var scope = new PreparationScope(tab, Services.Io);
        var prepared = await PrepareArchiveAsync(folder, scope: scope);
        if (prepared is null) return;
        var r = await Dialogs.PromptAsync(new PromptOptions("Create folder in archive", $"Folder name in {Path.GetFileName(archive)} (use / for nested folders):")
        {
            Validate = n => ArchivePaths.Problem(InArchive(folder, n.Trim('/'))),
            ConfirmText = "Create",
        });
        if (r is null) return;
        string member = InArchive(folder, r.Text.Trim('/'));
        SubmitArchive(new ArchivePlan(archive, prepared.Baseline, [new ArchiveChange(ArchiveChangeKind.CreateFolderEntry, member)]), [], folder,
            $"Create folder \"{r.Text.Trim('/')}\" in \"{Path.GetFileName(archive)}\"", r.Text.Trim('/').Split('/')[0], tab);
    }

    private async Task RenameArchiveMemberAsync(TabViewModel tab, Location folder)
    {
        if (!tab.Listing.TryGetFocused(out var row) || row.Kind == EntryKind.Parent) return;
        if (!CheckWritable(folder)) return;
        var item = tab.Listing.GetItemRef(tab.Listing.FocusedStoreIndex);
        using var scope = new PreparationScope(tab, Services.Io);
        var prepared = await PrepareArchiveAsync(folder, scope: scope);
        if (prepared is null) return;
        if (prepared.Copies.GetValueOrDefault(MemberPath(item)) > 1)
        {
            Notify("This name appears more than once in the archive; rename is not offered for duplicated names. Delete the copy you do not want (F8).", true);
            return;
        }
        string archive = ArchiveFile(folder);
        var newName = await View.RenameInlineAsync(new PromptOptions("Rename in archive", $"New name for \"{Formatters.SafeName(item.Name)}\":")
        {
            Text = item.Name,
            SelectStem = !item.IsContainer,
            Validate = n => n == item.Name ? "The name is unchanged." : n.Contains('/') ? "Rename within the same folder." : ArchivePaths.Problem(InArchive(folder, n)),
            ConfirmText = "Rename",
        });
        if (newName is null) return;
        string cost = prepared.Cost;
        if (cost.Length > 0 && !await Dialogs.ConfirmAsync("Rename in archive", $"Rename \"{item.Name}\" to \"{newName}\"?{cost}", "Rename")) return;
        SubmitArchive(new ArchivePlan(archive, prepared.Baseline, [new ArchiveChange(ArchiveChangeKind.Rename, MemberPath(item), NewMemberPath: InArchive(folder, newName))]),
            [item], folder, $"Rename \"{item.Name}\" to \"{newName}\" in \"{Path.GetFileName(archive)}\"", newName, tab);
    }

    /// <summary>
    /// Alt+F5 (Salamander, Total Commander): pack the selection into a new ZIP, or add it to an existing one. Folders
    /// keep their structure; links are not followed; paths are relative to each item's folder.
    /// </summary>
    private async Task PackAsync()
    {
        var selected = SourceSelection();
        if (selected is null) return;
        var origin = selected.Value.Tab; var originLocation = origin.Location;
        List<ItemRef> items;
        try { items = selected.Value.Items.ToList(); } finally { ItemSources.Release(selected.Value.Items); }
        if (items.Count > MaxArchiveBatch) { Notify($"Pack at most {MaxArchiveBatch:N0} items at a time.", true); return; }
        if (items.Count == 0) return;
        if (items.Any(item => item.FileSystemPath is null)) { Notify("Pack works on files and folders on disk.", true); return; }
        if (items.Select(item => item.Name).Distinct(StringComparer.Ordinal).Count() != items.Count)
        { Notify("Two selected items have the same name; pack them from their own folders.", true); return; }
        string targetFolder = Workspace.ActiveTarget?.ActiveTab?.Location is { IsFileSystem: true } target
            ? target.Path : Path.GetDirectoryName(items[0].FileSystemPath!)!;
        string stem = items.Count == 1 ? items[0].IsContainer ? items[0].Name : Path.GetFileNameWithoutExtension(items[0].Name)
            : Path.GetFileName(Path.GetDirectoryName(items[0].FileSystemPath!)!.TrimEnd('\\', '/'));
        if (string.IsNullOrEmpty(stem)) stem = "archive";
        string suggestion = Path.Combine(targetFolder, stem + ".zip");
        bool panels = DesktopReleaseFeatures.DestinationPanelReview;
        var formats = ArchiveCreationFormat.All.Where(format => format.DefaultProfile is not { } profile ||
            Services.Jobs.ArchiveAvailability(new(Path.Combine(targetFolder, ".filecat-format-check" + format.Extension), null, [], Profile: profile)).Available).ToArray();
        using var dialog = new ArchiveCreationDialog(suggestion, selected.Value.Summary, formats, Services.Jobs.ArchiveAvailability,
            items.Count == 1 && !items[0].IsContainer ? items[0].Name : null, Services.Jobs.CoversArchive,
            panels ? PanelDestinations(origin) : null,
            panels ? (path, format, ct) => InspectPackDestinationAsync(path, format, items, ct) : null,
            panels ? (folder, ct) => MeasurePackAsync(items, folder, ct) : null);
        using var estimateStop = CancellationTokenSource.CreateLinkedTokenSource(Services.Io.StoppingToken);
        if (!panels) _ = ShowPackEstimateAsync(dialog, items, targetFolder, estimateStop.Token);
        using var stopEstimate = new CancelOnDispose(estimateStop);
        while (!Services.Io.IsStopped)
        {
            // A refused destination keeps the form and password draft. Each overlay owns a fresh wrapper;
            // detach the reusable form before the next overlay takes ownership of it.
            var body = new Border { Child = dialog.Content };
            object? answer;
            try
            {
                string title = panels ? "Pack" : dialog.ExistingTarget ? "Add to archive" : "Create archive";
                var confirm = new DialogButton(dialog.ExistingTarget ? "Continue" : "Pack", "pack", IsDefault: true)
                    { Presentation = dialog.ConfirmPresentation };
                answer = await Dialogs.ShowCustomAsync(title, body,
                    [new DialogButton("Cancel", "cancel", IsCancel: true), confirm],
                    dialog.InitialFocus, canConfirm: () => dialog.CanConfirm, behavior: new DialogBehavior { DismissOnBackdrop = false });
            }
            finally { body.Child = null; }
            if (answer as string != "pack" || dialog.Selection is not { } choice || Services.Io.IsStopped) return;
            FileSystemItemInfo? info;
            try
            {
                if (panels)
                {
                    var latest = await InspectPackDestinationAsync(choice.Path, choice.Format, items, Services.Io.StoppingToken, choice.Profile,
                        includeFormats: false);
                    if (choice.Destination is not { } reviewedTarget || !latest.SameTarget(reviewedTarget))
                    {
                        dialog.Recheck(latest.Problem ?? "The archive path or writer changed. Review the current destination again.");
                        continue;
                    }
                    if (latest.Problem is not null) { dialog.ShowProblem(latest.Problem); continue; }
                    info = latest.Item;
                }
                else info = await MutationIoAsync(choice.Path, () => Services.Platform.FileOperations.TryGetInfo(choice.Path),
                    () => { if (Services.Io.IsStopped) throw new OperationCanceledException(); });
            }
            catch (OperationCanceledException) { return; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { if (!Services.Io.IsStopped) dialog.ShowProblem("Cannot read this archive path: " + Formatters.SafeName(error.Message)); continue; }
            if (info?.IsDirectory == true) { dialog.ShowProblem("A folder with that name exists; choose an archive filename."); continue; }
            if (info?.IsReadOnly == true) { dialog.ShowProblem("The archive file is read-only; clear its read-only attribute or choose another filename."); continue; }
            if (items.Any(item => PathUtil.IsSameOrUnder(choice.Path, item.FileSystemPath!)))
            { dialog.ShowProblem("The archive cannot be created inside a folder that is being packed."); continue; }
            if (info is not null)
            {
                if (choice.Format.Format != ArchiveWriteFormat.Zip)
                {
                    bool cab = choice.Format.Format == ArchiveWriteFormat.Cab;
                    var reviewProfile = cab ? ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3) : choice.Profile;
                    if (!Services.Jobs.CanReviewArchive(new(choice.Path, null, [], Profile: reviewProfile)))
                    { dialog.ShowProblem("That filename already exists. Choose a new filename; the existing file will be kept."); continue; }
                    ArchiveJobPassword? existingPassword = null;
                    try
                    {
                        dialog.MarkExistingTarget();
                        var existingChoice = dialog.Selection ?? throw new ArgumentException("Review the existing archive's password.");
                        var readAnswer = ProviderPromptGate.Ask(new ProviderSecretRequest(ProviderSecretKind.ArchiveReadPassword, choice.Path),
                            userInitiated: true, synchronousOwnerThread: false, () => !Services.Io.IsStopped,
                            dialog.CopyPassword, (ArchiveJobPassword?)null);
                        if (!readAnswer.Presented) return;
                        existingPassword = readAnswer.Value;
                        var reviewed = await ReviewArchiveTargetAsync(choice.Path, cab ? reviewProfile! : existingChoice.Profile!, existingPassword);
                        if (reviewed is null || Services.Io.IsStopped) return;
                        if (choice.Format.IsStandalone)
                        {
                            // AW7 / plan §8.5: an explicit replacement of the one payload, never an addition beside it. The old
                            // contents are not kept, so Enter (still repeating from Pack, if held) cancels (plan §11.8).
                            if (!await Dialogs.ConfirmAsync("Replace compressed contents",
                                $"{Path.GetFileName(choice.Path)} already exists. Replace its compressed contents with {items[0].Name}? The new file is " +
                                "compressed and verified before it replaces the old one; the old contents are not kept.", "Replace contents", danger: true)) return;
                            if (Services.Io.IsStopped) return;
                            if (panels && !await RevalidatePackReviewAsync(dialog, choice, items)) continue;
                            Services.Jobs.SubmitArchive(reviewed.CreatePlan([new ArchiveChange(ArchiveChangeKind.Replace, ArchiveStandalone.MemberName, items[0].FileSystemPath)]),
                                null, description: $"Replace the contents of “{Path.GetFileName(choice.Path)}”", register: job =>
                                { if (originLocation is not null) _jobOrigins[job] = (origin, originLocation); });
                            dialog.CompleteTransfer();
                            return;
                        }
                        string question = cab
                            ? $"Add {selected.Value.Summary} to “{CabTexts.ShortName(Path.GetFileName(choice.Path))}”? The files are compressed the way this cabinet already is; the method and level chosen in the dialog are not used. The complete cabinet is rebuilt and verified before saving. Existing names are reviewed in the job."
                            : $"Add {selected.Value.Summary} to {Path.GetFileName(choice.Path)}? The complete archive is rebuilt and verified before saving. Existing names are reviewed in the job.";
                        if (cab && ArchiveCabFeatures.CarriesSignature(reviewed.Assessment.Manifest.Features))
                            question += " This cabinet is digitally signed. The change removes its signature; the job asks you to confirm that before it rebuilds the cabinet.";
                        if (!await Dialogs.ConfirmAsync("Add to this archive", question, "Add")) return;
                        if (Services.Io.IsStopped) return;
                        if (panels && !await RevalidatePackReviewAsync(dialog, choice, items)) continue;
                        if (reviewed.Profile.Encryption.Mode == ArchiveEncryptionMode.None) { existingPassword?.Dispose(); existingPassword = null; }
                        var additions = items.Select(item => new ArchiveChange(item.IsContainer ? ArchiveChangeKind.AddFolder : ArchiveChangeKind.AddFile,
                            item.Name, item.FileSystemPath)).ToArray();
                        Services.Jobs.SubmitArchive(reviewed.CreatePlan(additions) with { AddConflictPolicy = ArchiveAddConflictPolicy.Ask }, existingPassword,
                            description: $"Add {selected.Value.Summary} to “{Path.GetFileName(choice.Path)}”", register: job =>
                            { if (originLocation is not null) _jobOrigins[job] = (origin, originLocation); });
                        existingPassword = null;
                        dialog.CompleteTransfer();
                        return;
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or System.ComponentModel.Win32Exception)
                    {
                        if (Services.Io.IsStopped) return;
                        dialog.ShowProblem(choice.Format.Format == ArchiveWriteFormat.Cab
                            ? "Cannot update this archive: " + (error is ArchiveWriteException write && ArchiveWriteMessages.Attached(write) is { } attached
                                ? attached : Formatters.SafeName(error.Message))
                            : "Cannot update this archive: " + Formatters.SafeName(error.Message) +
                                " If it is password protected, enter its existing password and try again.");
                        continue;
                    }
                    finally { existingPassword?.Dispose(); }
                }
                // Plan §11.2 step 5: an existing ZIP is changed only after an explicit "Add to this archive", never silently.
                if (!await Dialogs.ConfirmAsync("Add to this archive",
                    $"{Path.GetFileName(choice.Path)} already exists. Add {selected.Value.Summary} to it? " +
                    "New files use Deflate at the normal compression level. Choose Cancel to pick another filename.",
                    "Add")) continue;
                if (Services.Io.IsStopped) return;
                if (panels && !await RevalidatePackReviewAsync(dialog, choice, items)) continue;
                await AddToArchiveTransferAsync(JobKind.Copy, items, ZipProvider.ForFile(choice.Path), new TransferOptions(),
                    null, QueueMode.Start, origin, originLocation);
                return;
            }
            string? focus = originLocation is { IsFileSystem: true } &&
                string.Equals(originLocation.Path, Path.GetDirectoryName(choice.Path), StringComparison.Ordinal) ? Path.GetFileName(choice.Path) : null;
            string description = choice.Format.IsStandalone ? $"Compress “{items[0].Name}” to “{Path.GetFileName(choice.Path)}”"
                : $"Create {choice.Format.Name} archive “{Path.GetFileName(choice.Path)}”";
            // A compressed file's one payload uses the synthetic member; its shown name always comes from the outer file name.
            var changes = choice.Format.IsStandalone ? [new ArchiveChange(ArchiveChangeKind.AddFile, ArchiveStandalone.MemberName, items[0].FileSystemPath)]
                : items.Select(item => new ArchiveChange(item.IsContainer ? ArchiveChangeKind.AddFolder : ArchiveChangeKind.AddFile,
                    item.Name, item.FileSystemPath)).ToArray();
            if (choice.Profile is null)
            {
                SubmitArchive(new(choice.Path, null, changes, choice.LegacyLevel), items, Location.FileSystem(Path.GetDirectoryName(choice.Path)!),
                    description, focus, origin, originLocation: originLocation);
                return;
            }
            var plan = new ArchivePlan(choice.Path, null, changes, Profile: choice.Profile);
            ArchiveJobAvailability availability;
            try
            {
                availability = panels ? await Services.Io.Run(PathUtil.GetDeviceKey(choice.Path),
                    Core.Threading.IoPriority.Interactive, _ => Services.Jobs.ArchiveAvailabilityNow(plan), Services.Io.StoppingToken) :
                    Services.Jobs.ArchiveAvailability(plan);
            }
            catch (OperationCanceledException) { return; }
            if (availability is { Available: false } refused)
            { dialog.ShowProblem(refused.Reason ?? "Writing this format is unavailable here. Choose another format or location."); continue; }
            ArchiveJobPassword? password = null;
            try
            {
                var writeAnswer = ProviderPromptGate.Ask(new ProviderSecretRequest(ProviderSecretKind.ArchiveWritePassword, choice.Path),
                    userInitiated: true, synchronousOwnerThread: false, () => !Services.Io.IsStopped,
                    dialog.TakePassword, (ArchiveJobPassword?)null);
                if (!writeAnswer.Presented) return;
                password = writeAnswer.Value;
                Services.Jobs.SubmitArchive(plan, password, description: description, register: job =>
                {
                    if (originLocation is not null) _jobOrigins[job] = (origin, originLocation);
                    if (focus is not null) _focusAfter[job] = focus;
                });
                password = null; // The manager now owns the secret through queueing, execution and cleanup.
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            { Notify("Cannot create this archive: " + Formatters.SafeName(error.Message), true); return; }
            finally { password?.Dispose(); }
        }
    }

    /// <summary>Test the selected ZIP and CAB files or the archive open in the panel.</summary>
    private void TestArchives()
    {
        var tab = ActiveTab;
        if (tab?.Location is { Scheme: Schemes.Zip, Container.IsFileSystem: true } inside)
        {
            var archive = ArchiveFile(inside);
            SubmitTest([ItemRef.ForFileSystemPath(archive, EntryKind.File)]);
            return;
        }
        if (tab?.Location is { Scheme: Schemes.Archive, Container: { } container } location &&
            ArchiveFormats.KindOf(location.Session, Path.GetFileName(container.Path)) == ArchiveKind.Cab)
        {
            if (container.IsFileSystem)
                SubmitTest([ItemRef.ForFileSystemPath(container.Path, EntryKind.File)], Schemes.Archive);
            else
                Notify(CabTexts.TestNested, true);
            return;
        }
        var selection = tab?.Listing.GetSelection(includeHiddenMarks: true);
        if (selection is null)
        {
            Notify(CabTexts.SelectToTest, true);
            return;
        }
        List<ItemRef> zips, cabinets;
        bool nestedCabinet;
        try
        {
            Services.Providers.TryGet(Schemes.Zip, out var zip);
            Services.Providers.TryGet(Schemes.Archive, out var archive);
            (zips, cabinets, nestedCabinet) = TestSelection(selection, archive as IArchiveTester, zip as ZipProvider);
        }
        finally { ItemSources.Release(selection); }
        if (zips.Count == 0 && cabinets.Count == 0)
        {
            Notify(nestedCabinet ? CabTexts.TestNested : CabTexts.SelectToTest, true);
            return;
        }
        if (zips.Count != 0) SubmitTest(zips);
        if (cabinets.Count != 0) SubmitTest(cabinets, Schemes.Archive);
    }

    /// <summary>
    /// What Test does with a selection: the ZIP files and the cabinets it tests by their file-system paths, and whether
    /// a cabinet in it is inside another archive or file (<see cref="IsNestedCabinet"/>), which explains an empty result
    /// with CAB-T-14 instead of CAB-T-10.
    /// </summary>
    internal static (List<ItemRef> Zips, List<ItemRef> Cabinets, bool NestedCabinet) TestSelection(IEnumerable<ItemRef> selection,
        IArchiveTester? tester, ZipProvider? zip)
    {
        var zips = new List<ItemRef>();
        var cabinets = new List<ItemRef>();
        bool nested = false;
        foreach (var item in selection)
        {
            if (item.Kind != EntryKind.File) continue;
            if (item.FileSystemPath is not { } path)
            {
                nested |= IsNestedCabinet(item, tester);
                continue;
            }
            if (tester is not null && tester.CanTest(path)) cabinets.Add(item);
            else if (zip is not null && zip.IsContainer(item.Name)) zips.Add(item);
        }
        return (zips, cabinets, nested);
    }

    /// <summary>
    /// Whether a selected file is a cabinet inside an archive, a program's host listing or a file's hidden data (an
    /// alternate data stream named <c>x.cab</c>), which Test explains with CAB-T-14, "inside another archive or file"
    /// (plan §3.1, §5.2.8; CABS question 5). A cabinet on a remote panel, a device or in the Recycle Bin is in no other
    /// file: it gets CAB-T-10 like any selection without a testable file (CABE EF-02).
    /// </summary>
    internal static bool IsNestedCabinet(ItemRef item, IArchiveTester? tester) =>
        item.Kind == EntryKind.File && item.FileSystemPath is null &&
        (item.Parent.Scheme is Schemes.Archive or Schemes.Zip or Schemes.HiddenData) && tester is not null && tester.CanTest(item.Name);

    private void SubmitTest(IReadOnlyList<ItemRef> archives, string? testerScheme = null)
    {
        var job = Services.Jobs.Submit(new JobRequest
        {
            Kind = JobKind.ArchiveTest,
            Sources = archives,
            ArchiveTestProviderScheme = testerScheme,
            Description = archives.Count == 1 ? $"Test \"{archives[0].Name}\"" : $"Test {archives.Count:N0} archives",
        });
        if (ActiveTab is { } tab) Track(job, tab);
        Notify("Testing… the result shows here when it is done (details: Ctrl+J).");
    }

    /// <summary>Plan §11.2 step 7: show a newly created archive in the active panel, after checking it is still there.</summary>
    internal async Task OpenCreatedArchiveAsync(Job job)
    {
        if (job.Request.Archive is not { } plan || ActiveTab is not { } tab) return;
        string path = plan.ArchivePath;
        bool exists;
        try { exists = await Services.Io.Run(PathUtil.GetDeviceKey(path), Core.Threading.IoPriority.Normal, _ => File.Exists(path)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException) { exists = false; }
        if (!exists) { Notify("The archive is no longer at " + Formatters.SafeName(path) + ".", true); return; }
        bool native = Services.Archives.IsContainer(Path.GetFileName(path));
        tab.Navigate(native ? FileCat.Archives.ArchiveProvider.ForFile(path) : ZipProvider.ForFile(path));
    }

    /// <summary>
    /// Plan §11.2 step 6: count what will be packed and compare an upper bound of the space needed with what the drive has,
    /// off the UI thread and without following links. Bounded; an incomplete count or unknown capacity is said so.
    /// </summary>
    private Task<PackDestinationObservation> InspectPackDestinationAsync(string path, ArchiveCreationFormat selected,
        IReadOnlyList<ItemRef> items, CancellationToken ct, ArchiveWriteProfile? profile = null, bool includeFormats = true) =>
        Services.Io.Run(PathUtil.GetDeviceKey(path), Core.Threading.IoPriority.Interactive, token =>
        {
            token.ThrowIfCancellationRequested();
            var files = Services.Platform.FileOperations;
            string folder = Path.GetDirectoryName(path)!;
            string? refusal = files.TryGetInfo(folder) is not { IsDirectory: true }
                ? "The archive destination folder is unavailable." : null;
            string? parentIdentity = refusal is null ? files.GetFileIdentity(folder) : null;
            string? parentFinal = refusal is null ? files.GetFinalPath(folder) : null;
            ulong? parentMount = OperatingSystem.IsLinux() && refusal is null ? UnixFiles.LinuxMountId(folder) : null;
            if (refusal is null && (parentIdentity is null || OperatingSystem.IsLinux() && parentMount is null))
                refusal = "The archive destination folder cannot be identified for review.";
            var info = files.TryGetInfo(path);
            string? identity = info is null ? null : files.GetFileIdentity(path);
            refusal ??= info switch
            {
                { IsDirectory: true } => "A folder with that name exists; choose an archive filename.",
                { IsReadOnly: true } => "The archive file is read-only. Choose a writable filename.",
                not null when identity is null => "The existing archive cannot be identified for review.",
                _ => null,
            };
            if (items.Any(item => PathUtil.IsSameOrUnder(path, item.FileSystemPath!)))
                refusal ??= "The archive cannot be created inside a folder that is being packed.";
            var zip = new ArchiveWriteProfile(ArchiveWriteFormat.Zip);
            bool zipWorker = selected.Format == ArchiveWriteFormat.Zip && Services.Jobs.CoversArchiveNow(new(path, null, [], Profile: zip));
            bool linked = false;
            if (DesktopReleaseFeatures.LinkedArchiveReview && OperatingSystem.IsWindows())
            {
                var (source, target) = FindPackPathRestrictions(path, items, token);
                linked = source is not null || target is not null;
                if (linked && (selected.Format != ArchiveWriteFormat.Zip || zipWorker))
                    refusal ??= PackPathRestriction.Explain(selected.Name, source, target);
            }
            if (refusal is null && (profile ?? selected.DefaultProfile ?? (zipWorker ? zip : null)) is { } current &&
                Services.Jobs.ArchiveAvailabilityNow(new(path, null, [], Profile: current)) is { Available: false } unavailable)
                refusal = unavailable.Reason ?? "Writing this archive format is unavailable here.";

            var formats = new List<ArchiveCreationFormat>();
            if (includeFormats)
            {
                foreach (var format in ArchiveCreationFormat.All)
                {
                    token.ThrowIfCancellationRequested();
                    if (linked || format.DefaultProfile is not { } other || Services.Jobs.ArchiveAvailabilityNow(new(
                        Path.Combine(folder, ".filecat-format-check" + format.Extension), null, [], Profile: other)).Available)
                        formats.Add(format);
                }
            }
            return new PackDestinationObservation(info, identity, zipWorker, formats, refusal, parentIdentity, parentFinal, parentMount);
        }, ct);

    private sealed record PackPathRestriction(string Path, string Reason)
    {
        internal static string Explain(string format, PackPathRestriction? source, PackPathRestriction? target)
        {
            var parts = new List<string>();
            if (source is not null) parts.Add(source.Describe("Source"));
            if (target is not null) parts.Add(target.Describe("Destination"));
            return $"{format} cannot use this selection and destination. " + string.Join(" ", parts);
        }

        private string Describe(string role) => Reason == Platform.Windows.Archives.WindowsArchiveJobBackend.LinkedFolder ||
            Reason == Platform.Windows.Archives.WindowsArchiveJobBackend.LinkedArchive
                ? $"{role} {Formatters.SafeName(Path)} is reached through a link. Open its direct path and review Pack again."
                : $"{role} {Formatters.SafeName(Path)}. {Reason}";
    }

    private static (PackPathRestriction? Source, PackPathRestriction? Target) FindPackPathRestrictions(string archive,
        IReadOnlyList<ItemRef> items, CancellationToken token)
    {
        PackPathRestriction? source = null;
        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            string path = item.FileSystemPath!;
            if (Platform.Windows.Archives.WindowsArchiveJobBackend.SourcePathProblem(path) is not { } reason) continue;
            source = new(path, reason);
            break;
        }
        string folder = Path.GetDirectoryName(archive)!;
        var target = Platform.Windows.Archives.WindowsArchiveJobBackend.FolderProblem(folder) is { } targetReason
            ? new PackPathRestriction(folder, targetReason) : null;
        return (source, target);
    }

    private async Task<bool> RevalidatePackReviewAsync(ArchiveCreationDialog dialog, ArchiveCreationSelection choice,
        IReadOnlyList<ItemRef> items)
    {
        if (choice.Destination is not { } reviewed) return false;
        var latest = await InspectPackDestinationAsync(choice.Path, choice.Format, items, Services.Io.StoppingToken,
            choice.Profile, includeFormats: false);
        if (latest.Problem is null && latest.SameTarget(reviewed))
            return true;
        dialog.Recheck(latest.Problem ?? "The archive path or writer changed. Review the current destination again.");
        return false;
    }

    private Task<PackEstimateResult> MeasurePackAsync(IReadOnlyList<ItemRef> items, string folder, CancellationToken ct)
    {
        return Services.Io.Run(PathUtil.GetDeviceKey(items[0].FileSystemPath!), Core.Threading.IoPriority.Background, token =>
        {
            using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, token);
            return PackEstimate.Measure(items.Select(item => (item.FileSystemPath!, item.IsContainer)).ToArray(), folder, both.Token);
        }, ct);
    }

    private async Task ShowPackEstimateAsync(ArchiveCreationDialog dialog, IReadOnlyList<ItemRef> items, string folder, CancellationToken ct)
    {
        try
        {
            var measured = await MeasurePackAsync(items, folder, ct);
            if (!ct.IsCancellationRequested) dialog.SetEstimate(measured);
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or UnauthorizedAccessException)
        { if (!ct.IsCancellationRequested) dialog.ShowEstimate("The size of the selection could not be checked."); }
    }

    private readonly struct CancelOnDispose(CancellationTokenSource source) : IDisposable { public void Dispose() => source.Cancel(); }
}
