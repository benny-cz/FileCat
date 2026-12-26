using System.IO.Compression;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.Localization;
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
                    Notify(ArchivesMsg.LinksNotPackedText, true);
                    return;
                }
                items.Add(ItemRef.ForFileSystemPath(path,
                    (attributes & FileAttributes.Directory) != 0 ? EntryKind.Directory : EntryKind.File));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notify(ArchivesMsg.CannotPackText(ErrorText.ForPeople(ex)), true);
            return;
        }
        string folder = Path.GetDirectoryName(paths[0]!)!;
        string stem = items.Count == 1 && items[0].IsContainer ? items[0].Name : Path.GetFileNameWithoutExtension(items[0].Name);
        if (stem.Length == 0) stem = "archive"; // l10n: stored-form (the name of a file that is made without a question)
        string archive = Path.Combine(folder, stem + ".zip");
        for (int suffix = 2; File.Exists(archive) || Directory.Exists(archive); suffix++)
        {
            if (suffix > 10_000) { Notify(ArchivesMsg.NoZipNameText, true); return; }
            archive = Path.Combine(folder, stem + " (" + suffix + ").zip");
        }
        var changes = items.Select(i => new ArchiveChange(i.IsContainer ? ArchiveChangeKind.AddFolder : ArchiveChangeKind.AddFile,
            i.Name, i.FileSystemPath)).ToList();
        var description = ArchivesMsg.PackItemsJobText(items.Count, Path.GetFileName(archive));
        // Where a ZIP route is composed for this folder, the new ZIP takes the worker profile (normal Deflate, as before) or
        // is refused with the worker's reason; the existing route stays only where no ZIP route is composed.
        var worker = new ArchivePlan(archive, null, changes, Profile: new ArchiveWriteProfile(ArchiveWriteFormat.Zip, compressionLevel: 0));
        if (Services.Jobs.CoversArchive(worker))
        {
            if (Services.Jobs.ArchiveAvailability(worker) is { Available: false } refused)
            { Notify(ArchivesMsg.CannotPackText(refused.Reason ?? ArchivesMsg.ZipWritingUnavailableText), true); return; }
            try
            {
                Services.Jobs.SubmitArchive(worker, description: description, register: job =>
                {
                    if (origin.Location is { } context) _jobOrigins[job] = (origin, context);
                    _focusAfter[job] = Path.GetFileName(archive);
                });
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            { Notify(ArchivesMsg.CannotPackText(ErrorText.ForPeople(error)), true); }
            return;
        }
        SubmitArchive(new ArchivePlan(archive, null, changes, CompressionLevel.Optimal), items, Location.FileSystem(folder),
            description, Path.GetFileName(archive), origin);
    }

    private static string ArchiveFile(Location zip) => zip.Container?.Path ?? throw Fault.New<InvalidOperationException>(ArchivesMsg.NotArchiveLocationText);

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

    private void SubmitArchive(ArchivePlan plan, IReadOnlyList<ItemRef> sources, Location? refreshed, LocalizedText description, string? focus = null, TabViewModel? origin = null,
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
        { Notify(ArchivesMsg.ChooseOneMemberNameText, true); return; }
        if (items.Any(i => i.FileSystemPath is null))
        {
            Notify(ArchivesMsg.OnlyFromDiskText, true);
            return;
        }
        if (options.Filter is not null)
        {
            // Adding would take every file of the folders, not only the matching ones.
            Notify(ArchivesMsg.FilterNotAvailableText, true);
            return;
        }
        if (items.Count > MaxArchiveBatch) { Notify(ArchivesMsg.AddAtMostText(MaxArchiveBatch), true); return; }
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
            Notify(ArchivesMsg.SameNameOnceText, true);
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
            var answer = await Dialogs.ShowCustomAsync(ArchivesMsg.NamesExistTitle,
                new TextBlock
                {
                    HorizontalAlignment = HorizontalAlignment.Left,
                    TextWrapping = TextWrapping.Wrap, MaxWidth = 620,
                    Text = ArchivesMsg.NamesExistQuestion(clashes, Path.GetFileName(archive)),
                },
                [new DialogButton(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new DialogButton(ArchivesMsg.SkipExisting, "skip", IsDefault: true), new DialogButton(ArchivesMsg.Replace, "replace", IsDanger: true)]);
            if (answer is not ("skip" or "replace")) return;
            replace = answer as string == "replace";
        }
        bool move = kind == JobKind.Move;
        string shown = Path.GetFileName(archive);
        if (prepared.Cost is { } cost && !await Dialogs.ConfirmAsync(ArchivesMsg.UpdateTitle, Fmt.Sentences(
                move ? ArchivesMsg.MoveItemsQuestionText(items.Count, shown) : ArchivesMsg.AddItemsQuestionText(items.Count, shown), cost),
                move ? DialogContractsMsg.Move : DialogContractsMsg.Add))
            return;
        var changes = items.Select(i => new ArchiveChange(i.IsContainer ? ArchiveChangeKind.AddFolder : ArchiveChangeKind.AddFile,
            InArchive(destination, newName ?? i.Name), i.FileSystemPath)).ToList();
        SubmitArchive(new ArchivePlan(archive, baseline, changes, ReplaceExisting: replace) { MoveSources = move }, items, destination,
            move ? ArchiveMemberCommandsMsg.MoveItemsJobText(items.Count, shown) : ArchiveMemberCommandsMsg.AddItemsJobText(items.Count, shown), origin: origin, mode: mode, originLocation: sourceContext);
    }

    private async Task DeleteArchiveMembersAsync(Location folder, IReadOnlyList<ItemRef> items)
    {
        if (!CheckWritable(folder)) return;
        if (items.Count > MaxArchiveBatch) { Notify(ArchivesMsg.DeleteAtMostText(MaxArchiveBatch), true); return; }
        string archive = ArchiveFile(folder);
        var origin = ActiveTab;
        using var scope = origin is null ? null : new PreparationScope(origin, Services.Io);
        var prepared = await PrepareArchiveAsync(folder, scope: scope);
        if (prepared is null) return;
        int folders = items.Count(i => i.IsContainer), files = items.Count - folders;
        var parts = new List<LocalizedText>();
        if (files > 0) parts.Add(ArchivesMsg.MemberCountText(files));
        if (folders > 0) parts.Add(ArchivesMsg.FolderWithContentsCountText(folders));
        bool duplicates = items.Any(i => i.Ordinal > 0);
        if (!await Dialogs.ConfirmAsync(ArchivesMsg.DeleteTitle, Fmt.Sentences(
                    ArchivesMsg.DeleteQuestionText(Path.GetFileName(archive), Fmt.List(parts, ListKind.And)),
                    ArchivesMsg.DeleteCannotBeUndoneText(RecycleText.Kind),
                    duplicates ? ArchivesMsg.DuplicatesOneCopyEachText : null, prepared.Cost),
                DialogContractsMsg.Delete, danger: true))
            return;
        var changes = items.Select(i => new ArchiveChange(ArchiveChangeKind.Delete, MemberPath(i),
            Ordinal: i.IsContainer || prepared.Copies.GetValueOrDefault(MemberPath(i)) <= 1 ? null : i.Ordinal)).ToList();
        SubmitArchive(new ArchivePlan(archive, prepared.Baseline, changes), items, folder,
            ArchivesMsg.DeleteItemsJobText(items.Count, Path.GetFileName(archive)), origin: origin);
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
        var r = await Dialogs.PromptAsync(new PromptOptions(ArchiveMemberCommandsMsg.CreateFolderTitle, ArchivesMsg.FolderNameInArchive(Path.GetFileName(archive)))
        {
            Validate = n => ArchivePaths.Problem(InArchive(folder, n.Trim('/'))),
            ConfirmText = DialogContractsMsg.Create,
        });
        if (r is null) return;
        string member = InArchive(folder, r.Text.Trim('/'));
        SubmitArchive(new ArchivePlan(archive, prepared.Baseline, [new ArchiveChange(ArchiveChangeKind.CreateFolderEntry, member)]), [], folder,
            ArchivesMsg.CreateFolderJobText(r.Text.Trim('/'), Path.GetFileName(archive)), r.Text.Trim('/').Split('/')[0], tab);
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
            Notify(ArchivesMsg.RenameNotOfferedText(), true);
            return;
        }
        string archive = ArchiveFile(folder);
        var newName = await View.RenameInlineAsync(new PromptOptions(ArchiveMemberCommandsMsg.RenameTitle, ArchiveMemberCommandsMsg.NewNameForFile(new PathValue(item.Name, PathSyntax.Slash)))
        {
            Text = item.Name,
            SelectStem = !item.IsContainer,
            Validate = n => n == item.Name ? ArchivesMsg.NameUnchanged : n.Contains('/') ? ArchiveMemberCommandsMsg.RenameWithinFolder : ArchivePaths.Problem(InArchive(folder, n)),
            ConfirmText = DialogContractsMsg.Rename,
        });
        if (newName is null) return;
        if (prepared.Cost is { } cost && !await Dialogs.ConfirmAsync(ArchiveMemberCommandsMsg.RenameTitle, Fmt.Sentences(
                ArchiveMemberCommandsMsg.RenameFileQuestionText(new PathValue(item.Name, PathSyntax.Slash), newName), cost), DialogContractsMsg.Rename)) return;
        SubmitArchive(new ArchivePlan(archive, prepared.Baseline, [new ArchiveChange(ArchiveChangeKind.Rename, MemberPath(item), NewMemberPath: InArchive(folder, newName))]),
            [item], folder, ArchivesMsg.RenameInArchiveJobText(item.Name, newName, Path.GetFileName(archive)), newName, tab);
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
        if (items.Count > MaxArchiveBatch) { Notify(ArchivesMsg.PackAtMostText(MaxArchiveBatch), true); return; }
        if (items.Count == 0) return;
        if (items.Any(item => item.FileSystemPath is null)) { Notify(ArchivesMsg.PackFromDiskText, true); return; }
        if (items.Select(item => item.Name).Distinct(StringComparer.Ordinal).Count() != items.Count)
        { Notify(ArchivesMsg.PackSameNameText, true); return; }
        string targetFolder = Workspace.ActiveTarget?.ActiveTab?.Location is { IsFileSystem: true } target
            ? target.Path : Path.GetDirectoryName(items[0].FileSystemPath!)!;
        string stem = items.Count == 1 ? items[0].IsContainer ? items[0].Name : Path.GetFileNameWithoutExtension(items[0].Name)
            : Path.GetFileName(Path.GetDirectoryName(items[0].FileSystemPath!)!.TrimEnd('\\', '/'));
        string suggestion = Path.Combine(targetFolder, string.IsNullOrEmpty(stem) ? ArchivesMsg.ArchiveName(".zip") : stem + ".zip");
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
                string title = panels ? ArchivesMsg.PackTitle : dialog.ExistingTarget ? ArchivesMsg.AddToArchiveTitle : ArchivesMsg.CreateArchiveTitle;
                var confirm = new DialogButton(dialog.ExistingTarget ? DialogContractsMsg.Continue : ArchivesMsg.Pack, "pack", IsDefault: true)
                    { Presentation = dialog.ConfirmPresentation };
                answer = await Dialogs.ShowCustomAsync(title, body,
                    [new DialogButton(DialogContractsMsg.Cancel, "cancel", IsCancel: true), confirm],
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
                        dialog.Recheck(latest.Problem ?? ArchivesMsg.DestinationChangedText);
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
            { if (!Services.Io.IsStopped) dialog.ShowProblem(ArchivesMsg.CannotReadPathText(ErrorText.ForPeople(error))); continue; }
            if (info?.IsDirectory == true) { dialog.ShowProblem(ArchivesMsg.FolderHasThisNameText); continue; }
            if (info?.IsReadOnly == true) { dialog.ShowProblem(ArchivesMsg.FileIsReadOnlyText); continue; }
            if (items.Any(item => PathUtil.IsSameOrUnder(choice.Path, item.FileSystemPath!)))
            { dialog.ShowProblem(ArchivesMsg.InsidePackedFolderText); continue; }
            if (info is not null)
            {
                if (choice.Format.Format != ArchiveWriteFormat.Zip)
                {
                    bool cab = choice.Format.Format == ArchiveWriteFormat.Cab;
                    var reviewProfile = cab ? ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3) : choice.Profile;
                    if (!Services.Jobs.CanReviewArchive(new(choice.Path, null, [], Profile: reviewProfile)))
                    { dialog.ShowProblem(ArchivesMsg.NameExistsText); continue; }
                    ArchiveJobPassword? existingPassword = null;
                    try
                    {
                        dialog.MarkExistingTarget();
                        var existingChoice = dialog.Selection ?? throw Fault.New<ArgumentException>(ArchivesMsg.ReviewPasswordText);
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
                            if (!await Dialogs.ConfirmAsync(ArchiveMemberCommandsMsg.ReplaceContentsTitle,
                                ArchivesMsg.ReplaceExistingQuestion(Path.GetFileName(choice.Path), items[0].Name), ArchiveMemberCommandsMsg.ReplaceContents, danger: true)) return;
                            if (Services.Io.IsStopped) return;
                            if (panels && !await RevalidatePackReviewAsync(dialog, choice, items)) continue;
                            Services.Jobs.SubmitArchive(reviewed.CreatePlan([new ArchiveChange(ArchiveChangeKind.Replace, ArchiveStandalone.MemberName, items[0].FileSystemPath)]),
                                null, description: ArchiveMemberCommandsMsg.ReplaceContentsJobText(Path.GetFileName(choice.Path)), register: job =>
                                { if (originLocation is not null) _jobOrigins[job] = (origin, originLocation); });
                            dialog.CompleteTransfer();
                            return;
                        }
                        var question = Fmt.Sentences(cab ? ArchivesMsg.AddToCabinetQuestionText(Path.GetFileName(choice.Path), selected.Value.Summary)
                                : ArchivesMsg.AddToArchiveQuestionText(Path.GetFileName(choice.Path), selected.Value.Summary),
                            cab && ArchiveCabFeatures.CarriesSignature(reviewed.Assessment.Manifest.Features)
                                ? ArchiveMemberCommandsMsg.SignedCabinetChangeText : null);
                        if (!await Dialogs.ConfirmAsync(ArchivesMsg.AddToThisTitle, question, DialogContractsMsg.Add)) return;
                        if (Services.Io.IsStopped) return;
                        if (panels && !await RevalidatePackReviewAsync(dialog, choice, items)) continue;
                        if (reviewed.Profile.Encryption.Mode == ArchiveEncryptionMode.None) { existingPassword?.Dispose(); existingPassword = null; }
                        var additions = items.Select(item => new ArchiveChange(item.IsContainer ? ArchiveChangeKind.AddFolder : ArchiveChangeKind.AddFile,
                            item.Name, item.FileSystemPath)).ToArray();
                        Services.Jobs.SubmitArchive(reviewed.CreatePlan(additions) with { AddConflictPolicy = ArchiveAddConflictPolicy.Ask }, existingPassword,
                            description: ArchivesMsg.AddSummaryJobText(Path.GetFileName(choice.Path), selected.Value.Summary), register: job =>
                            { if (originLocation is not null) _jobOrigins[job] = (origin, originLocation); });
                        existingPassword = null;
                        dialog.CompleteTransfer();
                        return;
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or System.ComponentModel.Win32Exception)
                    {
                        if (Services.Io.IsStopped) return;
                        dialog.ShowProblem(choice.Format.Format == ArchiveWriteFormat.Cab
                            ? ArchiveMemberCommandsMsg.CannotUpdateText(error is ArchiveWriteException write && ArchiveWriteMessages.Attached(write) is { } attached
                                ? attached : ErrorText.ForPeople(error))
                            : Fmt.Sentences(ArchiveMemberCommandsMsg.CannotUpdateText(ErrorText.ForPeople(error)), ArchivesMsg.EnterPasswordAndRetryText));
                        continue;
                    }
                    finally { existingPassword?.Dispose(); }
                }
                // Plan §11.2 step 5: an existing ZIP is changed only after an explicit "Add to this archive", never silently.
                if (!await Dialogs.ConfirmAsync(ArchivesMsg.AddToThisTitle,
                    ArchivesMsg.AddToZipQuestion(Path.GetFileName(choice.Path), selected.Value.Summary), DialogContractsMsg.Add)) continue;
                if (Services.Io.IsStopped) return;
                if (panels && !await RevalidatePackReviewAsync(dialog, choice, items)) continue;
                await AddToArchiveTransferAsync(JobKind.Copy, items, ZipProvider.ForFile(choice.Path), new TransferOptions(),
                    null, QueueMode.Start, origin, originLocation);
                return;
            }
            string? focus = originLocation is { IsFileSystem: true } &&
                string.Equals(originLocation.Path, Path.GetDirectoryName(choice.Path), StringComparison.Ordinal) ? Path.GetFileName(choice.Path) : null;
            var description = choice.Format.IsStandalone ? ArchivesMsg.CompressJobText(items[0].Name, Path.GetFileName(choice.Path))
                : ArchivesMsg.CreateArchiveJobText(choice.Format.Name, Path.GetFileName(choice.Path));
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
            { dialog.ShowProblem(refused.Reason ?? ArchivesMsg.FormatUnavailableText); continue; }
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
            { Notify(ArchivesMsg.CannotCreateText(ErrorText.ForPeople(error)), true); return; }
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
            Description = archives.Count == 1 ? ArchivesMsg.TestArchiveJobText(archives[0].Name) : ArchivesMsg.TestArchivesJobText(archives.Count),
        });
        if (ActiveTab is { } tab) Track(job, tab);
        Notify(ArchivesMsg.TestingText());
    }

    /// <summary>Plan §11.2 step 7: show a newly created archive in the active panel, after checking it is still there.</summary>
    internal async Task OpenCreatedArchiveAsync(Job job)
    {
        if (job.Request.Archive is not { } plan || ActiveTab is not { } tab) return;
        string path = plan.ArchivePath;
        bool exists;
        try { exists = await Services.Io.Run(PathUtil.GetDeviceKey(path), Core.Threading.IoPriority.Normal, _ => File.Exists(path)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException) { exists = false; }
        if (!exists) { Notify(ArchivesMsg.ArchiveNoLongerThereText(PathValue.Local(path)), true); return; }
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
            LocalizedText? refusal = files.TryGetInfo(folder) is not { IsDirectory: true }
                ? ArchivesMsg.FolderUnavailableText : null;
            string? parentIdentity = refusal is null ? files.GetFileIdentity(folder) : null;
            string? parentFinal = refusal is null ? files.GetFinalPath(folder) : null;
            ulong? parentMount = OperatingSystem.IsLinux() && refusal is null ? UnixFiles.LinuxMountId(folder) : null;
            if (refusal is null && (parentIdentity is null || OperatingSystem.IsLinux() && parentMount is null))
                refusal = ArchivesMsg.FolderNotIdentifiedText;
            var info = files.TryGetInfo(path);
            string? identity = info is null ? null : files.GetFileIdentity(path);
            refusal ??= info switch
            {
                { IsDirectory: true } => ArchivesMsg.FolderHasThisNameText,
                { IsReadOnly: true } => ArchivesMsg.ChooseWritableNameText,
                not null when identity is null => ArchivesMsg.ArchiveNotIdentifiedText,
                _ => null,
            };
            if (items.Any(item => PathUtil.IsSameOrUnder(path, item.FileSystemPath!)))
                refusal ??= ArchivesMsg.InsidePackedFolderText;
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
                refusal = unavailable.Reason ?? ArchivesMsg.WritingFormatUnavailableText;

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

    private sealed record PackPathRestriction(string Path, LocalizedText Reason)
    {
        internal static LocalizedText Explain(LocalizedText format, PackPathRestriction? source, PackPathRestriction? target) =>
            Fmt.Sentences(ArchivesMsg.CannotUseSelectionText(format),
                source is null ? null : source.Linked ? ArchivesMsg.SourceThroughLinkText(PathValue.Local(source.Path))
                    : ArchivesMsg.SourceRefusedText(PathValue.Local(source.Path), source.Reason),
                target is null ? null : target.Linked ? ArchivesMsg.DestinationThroughLinkText(PathValue.Local(target.Path))
                    : ArchivesMsg.DestinationRefusedText(PathValue.Local(target.Path), target.Reason));

        private bool Linked => Reason == Platform.Windows.Archives.WindowsArchiveJobBackend.LinkedFolder ||
            Reason == Platform.Windows.Archives.WindowsArchiveJobBackend.LinkedArchive;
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
        dialog.Recheck(latest.Problem ?? ArchivesMsg.DestinationChangedText);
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
        { if (!ct.IsCancellationRequested) dialog.ShowEstimate(ArchivesMsg.SizeNotChecked); }
    }

    private readonly struct CancelOnDispose(CancellationTokenSource source) : IDisposable { public void Dispose() => source.Cancel(); }
}
