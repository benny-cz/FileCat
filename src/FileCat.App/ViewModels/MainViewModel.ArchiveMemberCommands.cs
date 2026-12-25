using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.Core.Archives;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.ViewModels;

public sealed partial class MainViewModel
{
    private sealed class NativeArchiveCommand(ArchiveTargetReview target, ArchiveMemberCommandReview members,
        ArchiveJobPassword? password) : IDisposable
    {
        internal ArchiveTargetReview Target { get; } = target;
        internal ArchiveMemberCommandReview Members { get; } = members;
        private ArchiveJobPassword? secret = password;
        internal ArchiveJobPassword? Password => secret;
        internal bool SignedCabinet => Target.Profile.Format == ArchiveWriteFormat.Cab &&
            ArchiveCabFeatures.CarriesSignature(Target.Assessment.Manifest.Features);
        internal ArchiveJobPassword? TakePassword() { var value = secret; secret = null; return value; }
        public void Dispose() { secret?.Dispose(); secret = null; }
    }

    /// <summary>
    /// A ZIP folder whose archive is changed through the worker profile here (a composed ZIP route): its commands take the
    /// same native review, plan and job as every other worker format. Elsewhere ZIP keeps its existing route.
    /// </summary>
    private bool ZipWorker(Location location) => location.Scheme == Schemes.Zip && Services.Zip.UsesWorkerRoute(location);

    private bool TryGetNativeWriteTarget(Location folder, out string path, out ArchiveWriteProfile profile)
    {
        if (folder.Scheme != Schemes.Zip) return Services.Archives.TryGetWriteTarget(folder, out path, out profile);
        path = folder.Container?.Path ?? ""; profile = ZipProvider.WorkerProfile;
        return ZipWorker(folder);
    }

    private async Task<NativeArchiveCommand?> PrepareNativeArchiveCommandAsync(Location folder, bool moveSources = false, string? expectedRevision = null,
        ArchiveWriteProfile? requestedProfile = null)
    {
        if (!TryGetNativeWriteTarget(folder, out string path, out var profile))
        { Notify(Services.Providers.For(folder).ExplainUnavailable(folder, LocationCapabilities.TransferTarget), true); return null; }
        if (requestedProfile is not null)
        {
            if (requestedProfile.Format != profile.Format) throw Fault.New<NotSupportedException>(ArchiveMemberCommandsMsg.ProfileDiffersText);
            // Re-discover protection with the current password; retain the explicitly saved codec options.
            profile = new(requestedProfile.Format, requestedProfile.Version, requestedProfile.CompressionLevel,
                requestedProfile.DictionaryBytes, requestedProfile.SevenZip, requestedProfile.Rar5, cab: requestedProfile.Cab);
        }
        var probe = new ArchivePlan(path, null, [], Profile: profile) { MoveSources = moveSources };
        if (!Services.Jobs.CanReviewArchive(probe))
        { Notify(Services.Jobs.ArchiveAvailability(probe).Reason ?? ArchiveMemberCommandsMsg.UpdatingUnavailableText, true); return null; }
        ArchiveJobPassword? password = null;
        try
        {
            var info = await MutationIoAsync(path, () => Services.Platform.FileOperations.TryGetInfo(path),
                () => { if (Services.Io.IsStopped) throw new OperationCanceledException(); });
            if (info is null || info.IsDirectory) { Notify(ArchiveMemberCommandsMsg.ArchiveGoneText, true); return null; }
            if (info.IsReadOnly) { Notify(ArchiveMemberCommandsMsg.ArchiveReadOnlyText, true); return null; }
            while (!Services.Io.IsStopped)
            {
                try
                {
                    var target = await ReviewArchiveTargetAsync(path, profile, password, expectedRevision, listing: folder);
                    if (target is null) return null;
                    var members = await RunArchivePreparationAsync(path, ArchiveMemberCommandsMsg.ReviewMembersTitle,
                        ArchiveMemberCommandsMsg.CheckingMembers, ct => new ArchiveMemberCommandReview(target.Assessment, ct));
                    if (members is null) return null;
                    if (target.Profile.Encryption.Mode == ArchiveEncryptionMode.None) { password?.Dispose(); password = null; }
                    var result = new NativeArchiveCommand(target, members, password); password = null; return result;
                }
                catch (ArchiveWriteException error) when ((profile.Format is ArchiveWriteFormat.Rar5 or ArchiveWriteFormat.SevenZip) &&
                    (error.Reason == ArchiveWriteReason.PasswordRequired || password is not null && error.Reason == ArchiveWriteReason.InvalidArchive))
                {
                    password?.Dispose(); password = null;
                    password = await AskArchivePasswordAsync(path, profile.Format, error.Reason != ArchiveWriteReason.PasswordRequired);
                    if (password is null) return null;
                    profile = new(profile.Format, profile.Version, profile.CompressionLevel, profile.DictionaryBytes,
                        profile.SevenZip, profile.Rar5, new(ArchiveEncryptionMode.Data));
                }
            }
            return null;
        }
        catch (OperationCanceledException) { return null; }
        // A controlled refusal says why in the plan's words for this format (§11.7), for example that a ZIP holds metadata
        // the worker profile cannot preserve and is therefore read-only here; the worker's own message is technical.
        catch (ArchiveWriteException error)
        { if (!Services.Io.IsStopped) Notify(ArchiveMemberCommandsMsg.CannotUpdateText(
            ArchiveWriteMessages.Attached(error) ?? ArchiveWriteMessages.ForUser(error, profile.Format, null)), true); return null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or System.ComponentModel.Win32Exception)
        { if (!Services.Io.IsStopped) Notify(ArchiveMemberCommandsMsg.CannotUpdateText(ErrorText.ForPeople(error)), true); return null; }
        finally { password?.Dispose(); }
    }

    private async Task<ArchiveJobPassword?> AskArchivePasswordAsync(string path, ArchiveWriteFormat format, bool retry,
        CancellationToken ct = default, bool reading = false)
    {
        var password = new TextBox { PasswordChar = '•', MinWidth = 260 };
        AutomationProperties.SetName(password, ArchiveMemberCommandsMsg.PasswordBox);
        var problem = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 620, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        bool valid = false;
        void Validate()
        {
            valid = false;
            try
            {
                if (string.IsNullOrEmpty(password.Text)) { problem.Text = ArchiveMemberCommandsMsg.EnterPassword; return; }
                ArchiveJobPassword.ValidateEncoding(format, password.Text.AsSpan()); valid = true; problem.Text = "";
            }
            catch (ArgumentException error) { problem.Text = ErrorText.ForPeople(error); }
        }
        password.PropertyChanged += (_, change) => { if (change.Property == TextBox.TextProperty) Validate(); };
        Validate();
        var body = new StackPanel { Spacing = 10, Children = {
            new TextBlock { Text = System.IO.Path.GetFileName(path), TextWrapping = TextWrapping.Wrap, MaxWidth = 620, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left },
            new TextBlock { Text = retry ? ArchiveMemberCommandsMsg.PasswordDidNotUnlock
                : reading && format == ArchiveWriteFormat.Zip ? ArchiveMemberCommandsMsg.PasswordForMembers
                : reading ? ArchiveMemberCommandsMsg.PasswordToBrowse
                : ArchiveMemberCommandsMsg.PasswordToCheck, TextWrapping = TextWrapping.Wrap, MaxWidth = 620, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left },
            password, problem,
        } };
        try
        {
            var closer = new DialogCloser();
            using var cancellation = ct.Register(() => Services.Ui.Post(() => closer.Close("cancel")));
            ct.ThrowIfCancellationRequested();
            var answer = await Dialogs.ShowCustomAsync(ArchiveMemberCommandsMsg.PasswordTitle, body,
                [new(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new(ArchiveMemberCommandsMsg.Unlock, "unlock", IsDefault: true)], password, canConfirm: () => valid, closer: closer);
            return answer as string == "unlock" && valid && !ct.IsCancellationRequested && !Services.Io.IsStopped ? new(password.Text.AsSpan()) : null;
        }
        finally { password.Text = ""; }
    }

    private sealed record NativeMemberPlanResult(ArchivePlan? Plan, LocalizedText? Problem);

    private async Task<NativeMemberPlanResult?> ReviewNativeMemberChangesAsync(NativeArchiveCommand command, IReadOnlyList<ArchiveChange> changes)
    {
        var result = await RunArchivePreparationAsync(command.Target.Path, ArchiveMemberCommandsMsg.CheckChangeTitle,
            ArchiveMemberCommandsMsg.CheckingChange, ct =>
        {
            try { return new NativeMemberPlanResult(command.Target.ReviewMemberChanges(changes, ct), null); }
            catch (Exception error) when (error is IOException or ArgumentException or NotSupportedException)
            { return new NativeMemberPlanResult(null, ErrorText.ForPeople(error)); }
        });
        if (result?.Problem is { } problem && !Services.Io.IsStopped) Notify(ArchiveMemberCommandsMsg.CannotMakeChangeText(problem), true);
        return result;
    }

    private bool SubmitNativeArchiveCommand(NativeArchiveCommand command, ArchivePlan plan, LocalizedText description,
        TabViewModel? origin, Location? originLocation, QueueMode mode = QueueMode.Start, string? focus = null)
    {
        if (Services.Io.IsStopped) return false;
        try
        {
            Services.Jobs.SubmitArchive(plan, command.TakePassword(), mode, description, register: job =>
            {
                if (origin is not null && originLocation is not null) _jobOrigins[job] = (origin, originLocation);
                if (focus is not null) _focusAfter[job] = focus;
            });
            return true;
        }
        catch (Exception error) when (error is IOException or ArgumentException or NotSupportedException)
        { Notify(ArchiveMemberCommandsMsg.CannotQueueChangeText(ErrorText.ForPeople(error)), true); return false; }
    }

    private sealed record NativeMemberScopes(ArchiveMemberCommandScope[] Values);

    /// <summary>The nearest row after (then before) the focus whose name is not among the removed names.</summary>
    private static string? SurvivingNeighbor(TabViewModel? tab, IReadOnlySet<string> removed)
    {
        if (tab is null) return null;
        var listing = tab.Listing; int count = listing.VisibleCount, at = listing.FocusedIndex;
        if (at < 0) return null;
        for (int i = at + 1; i < count; i++) if (listing.GetVisible(i).Name is var name && !removed.Contains(name)) return name;
        for (int i = at - 1; i >= 0; i--) if (listing.GetVisible(i).Name is var name && !removed.Contains(name)) return name;
        return null;
    }

    private async Task DeleteNativeArchiveMembersAsync(Location folder, IReadOnlyList<ItemRef> items)
    {
        if (items.Count == 0) return;
        if (items.Count > MaxArchiveBatch || items.Any(item => !item.Parent.Equals(folder) || item.Kind is not (EntryKind.File or EntryKind.Directory)))
        { Notify(ArchiveMemberCommandsMsg.SelectInOneFolderText, true); return; }
        var origin = ActiveTab;
        string? revision = items[0].ArchiveRevision;
        if (revision is null || items.Any(item => !string.Equals(item.ArchiveRevision, revision, StringComparison.OrdinalIgnoreCase)))
        { Notify(items.Select(item => item.ArchiveMutationProblem).FirstOrDefault(problem => problem is not null) ?? ArchiveMemberCommandsMsg.RefreshBeforeChangingText, true); return; }
        var frozen = items.Select(item => (item.Name, Directory: item.IsContainer, item.Ordinal)).ToArray();
        using var command = await PrepareNativeArchiveCommandAsync(folder, expectedRevision: revision);
        if (command is null) return;
        try
        {
            var scopes = await RunArchivePreparationAsync(command.Target.Path, ArchiveMemberCommandsMsg.ReviewRemovalTitle, ArchiveMemberCommandsMsg.CountingMembers, ct =>
            {
                var result = new ArchiveMemberCommandScope[frozen.Length]; var unique = new HashSet<(string, bool, int)>();
                var budget = new ArchiveWriteBudget(); budget.AddMetadata(0, checked(command.Members.RetainedHeapBytes + frozen.Length * 64L));
                for (int i = 0; i < frozen.Length; i++)
                {
                    ct.ThrowIfCancellationRequested(); var item = frozen[i];
                    if (!unique.Add((item.Name, item.Directory, item.Ordinal))) throw Fault.New<ArgumentException>(ArchiveMemberCommandsMsg.SelectedMoreThanOnceText);
                    long length = checked((long)folder.Path.Length + (folder.Path.Length == 0 ? 0 : 1) + item.Name.Length);
                    if (length > ArchiveWritePolicy.MaxNameChars) throw ArchiveWriteBudget.Limit();
                    budget.AddNameChars(length); budget.AddMetadata(0, checked(256 + length * 2));
                    result[i] = command.Members.Select(InArchive(folder, item.Name), item.Directory, item.Ordinal);
                }
                return new NativeMemberScopes(result);
            });
            if (scopes is null) return;
            long total = scopes.Values.Sum(scope => (long)scope.PhysicalEntries);
            string archive = System.IO.Path.GetFileName(command.Target.Path);
            if (!await Dialogs.ConfirmAsync(ArchiveMemberCommandsMsg.RemoveTitle, Fmt.Lines([
                    Fmt.Sentences(ArchiveMemberCommandsMsg.RemoveQuestionText(total, archive), ArchiveMemberCommandsMsg.RemoveScopeText(RecycleText.Kind)),
                    .. scopes.Values.Take(8).Select(NativeScopeText),
                    command.SignedCabinet ? ArchiveMemberCommandsMsg.SignedCabinetChangeText : null]), DialogContractsMsg.Remove, danger: true)) return;
            var reviewed = await ReviewNativeMemberChangesAsync(command, scopes.Values.Select(scope => scope.Change(ArchiveChangeKind.Delete)).ToArray());
            // Plan §11.4: focus the nearest surviving row, never another copy that shares a removed name.
            string? neighbor = SurvivingNeighbor(origin, frozen.Select(item => item.Name).ToHashSet(StringComparer.Ordinal));
            if (reviewed?.Plan is { } plan) SubmitNativeArchiveCommand(command, plan, ArchiveMemberCommandsMsg.RemoveEntriesJobText(total, archive),
                origin, folder, focus: neighbor);
        }
        catch (Exception error) when (error is IOException or ArgumentException or NotSupportedException)
        { if (!Services.Io.IsStopped) Notify(ArchiveMemberCommandsMsg.CannotRemoveMembersText(ErrorText.ForPeople(error)), true); }
    }

    private async Task CreateNativeArchiveFolderAsync(TabViewModel tab, Location folder)
    {
        using var command = await PrepareNativeArchiveCommandAsync(folder);
        if (command is null) return;
        if (!command.Members.DirectoryExists(folder.Path)) { Notify(ArchiveMemberCommandsMsg.FolderChangedText, true); return; }
        string draft = "";
        while (!Services.Io.IsStopped)
        {
            var answer = await Dialogs.PromptAsync(new(ArchiveMemberCommandsMsg.CreateFolderTitle, ArchiveMemberCommandsMsg.FolderNameLabel)
            {
                Text = draft, ConfirmText = DialogContractsMsg.Create, Hint = ArchiveMemberCommandsMsg.WholeArchiveRebuilt,
                Validate = name => name.TrimEnd('/').Length == 0 ? ArchiveMemberCommandsMsg.EnterFolderNameText : ArchivePaths.Problem(InArchive(folder, name.TrimEnd('/'))) ??
                    command.Members.FolderProblem(InArchive(folder, name.TrimEnd('/'))),
            });
            if (answer is null) return;
            draft = answer.Text; string path = InArchive(folder, draft.TrimEnd('/')) + "/";
            var reviewed = await ReviewNativeMemberChangesAsync(command, [new(ArchiveChangeKind.CreateFolderEntry, path)]);
            if (reviewed is null) return;
            if (reviewed.Plan is not { } plan) continue;
            SubmitNativeArchiveCommand(command, plan, ArchiveMemberCommandsMsg.CreateFolderJobText(draft), tab, folder,
                focus: draft.TrimEnd('/').Split('/')[0]);
            return;
        }
    }

    private async Task RenameNativeArchiveMemberAsync(TabViewModel tab, Location folder)
    {
        if (!tab.Listing.TryGetFocused(out var row) || row.Kind == EntryKind.Parent) return;
        var item = tab.Listing.GetItemRef(tab.Listing.FocusedStoreIndex);
        if (item.ArchiveRevision is null) { Notify(item.ArchiveMutationProblem ?? ArchiveMemberCommandsMsg.RefreshBeforeChangingText, true); return; }
        string path = MemberPath(item), draft = item.Name; bool directory = item.IsContainer; int occurrence = item.Ordinal;
        using var command = await PrepareNativeArchiveCommandAsync(folder, expectedRevision: item.ArchiveRevision);
        if (command is null) return;
        try
        {
            var scope = command.Members.Select(path, directory, occurrence);
            while (!Services.Io.IsStopped)
            {
                var prompt = new PromptOptions(ArchiveMemberCommandsMsg.RenameTitle, NewNamePrompt(scope))
                {
                    Text = draft, SelectStem = !directory, ConfirmText = DialogContractsMsg.Rename,
                    Validate = name => name.IndexOfAny(['/', '\\']) >= 0 ? ArchiveMemberCommandsMsg.RenameWithinFolder :
                        ArchivePaths.Problem(InArchive(folder, name)) ?? command.Members.RenameProblem(scope, InArchive(folder, name)),
                };
                bool sameRow = ReferenceEquals(ActiveTab, tab) && tab.Location?.Equals(folder) == true &&
                    tab.Listing.TryGetFocused(out var focused) && focused.Kind != EntryKind.Parent &&
                    tab.Listing.GetItemRef(tab.Listing.FocusedStoreIndex).Equals(item);
                string? answer = sameRow ? await View.RenameInlineAsync(prompt) : (await Dialogs.PromptAsync(prompt))?.Text;
                if (answer is null) return;
                draft = answer;
                if ((directory || scope.Copies > 1 || command.SignedCabinet) && !await Dialogs.ConfirmAsync(ArchiveMemberCommandsMsg.RenameTitle,
                    Fmt.Sentences(RenameQuestion(scope, answer), ArchiveMemberCommandsMsg.WholeArchiveRebuiltText,
                        command.SignedCabinet ? ArchiveMemberCommandsMsg.SignedCabinetChangeText : null), DialogContractsMsg.Rename)) return;
                string destination = InArchive(folder, answer) + (directory ? "/" : "");
                var reviewed = await ReviewNativeMemberChangesAsync(command, [scope.Change(ArchiveChangeKind.Rename, destination)]);
                if (reviewed is null) return;
                if (reviewed.Plan is not { } plan) continue;
                SubmitNativeArchiveCommand(command, plan, RenameJob(scope, answer), tab, folder, focus: answer);
                return;
            }
        }
        catch (Exception error) when (error is IOException or ArgumentException or NotSupportedException)
        { if (!Services.Io.IsStopped) Notify(ArchiveMemberCommandsMsg.CannotRenameMemberText(ErrorText.ForPeople(error)), true); }
    }

    /// <summary>What is changed as the archive shows it. A sentence with it is a text of its own for each of the three kinds.</summary>
    private static PathValue ScopePath(ArchiveMemberCommandScope scope) => new(scope.Directory ? scope.Path.TrimEnd('/') : scope.Path, PathSyntax.Slash);

    private static LocalizedText NativeScopeText(ArchiveMemberCommandScope scope) =>
        scope.Directory ? ArchiveMemberCommandsMsg.FolderScopeText(ScopePath(scope), scope.PhysicalEntries, scope.DirectoryRecords)
        : scope.Copies > 1 ? ArchiveMemberCommandsMsg.CopyScopeText(ScopePath(scope), scope.Occurrence + 1, scope.Copies)
        : LocalizedText.Of(MessageArg.Path(ScopePath(scope), 400, quoted: true));

    private static string NewNamePrompt(ArchiveMemberCommandScope scope) =>
        scope.Directory ? ArchiveMemberCommandsMsg.NewNameForFolder(ScopePath(scope), scope.PhysicalEntries, scope.DirectoryRecords)
        : scope.Copies > 1 ? ArchiveMemberCommandsMsg.NewNameForCopy(ScopePath(scope), scope.Occurrence + 1, scope.Copies)
        : ArchiveMemberCommandsMsg.NewNameForFile(ScopePath(scope));

    private static LocalizedText RenameQuestion(ArchiveMemberCommandScope scope, string name) =>
        scope.Directory ? ArchiveMemberCommandsMsg.RenameFolderQuestionText(ScopePath(scope), scope.PhysicalEntries, scope.DirectoryRecords, name)
        : scope.Copies > 1 ? ArchiveMemberCommandsMsg.RenameCopyQuestionText(ScopePath(scope), scope.Occurrence + 1, scope.Copies, name)
        : ArchiveMemberCommandsMsg.RenameFileQuestionText(ScopePath(scope), name);

    private static LocalizedText RenameJob(ArchiveMemberCommandScope scope, string name) =>
        scope.Directory ? ArchiveMemberCommandsMsg.RenameFolderJobText(ScopePath(scope), scope.PhysicalEntries, scope.DirectoryRecords, name)
        : scope.Copies > 1 ? ArchiveMemberCommandsMsg.RenameCopyJobText(ScopePath(scope), scope.Occurrence + 1, scope.Copies, name)
        : ArchiveMemberCommandsMsg.RenameFileJobText(ScopePath(scope), name);

    /// <summary>
    /// AW7 (plan §8.5, §11.6): F5 of exactly one regular file onto a standalone .gz/.bz2/.zst file explicitly replaces its one
    /// payload. Several items, a folder or a move never broaden into an addition; they are refused with the TAR alternative.
    /// </summary>
    private async Task ReplaceCompressedContentsAsync(JobKind kind, IReadOnlyList<ItemRef> items, Location destination, QueueMode mode,
        TabViewModel? origin, Location? originLocation)
    {
        if (!Services.Archives.TryGetWriteTarget(destination, out string archive, out _)) return;
        string outer = System.IO.Path.GetFileName(archive);
        if (kind == JobKind.Move)
        { Notify(ArchiveMemberCommandsMsg.MovingNotAvailableText(outer), true); return; }
        if (items.Count != 1 || items[0].IsContainer || items[0].FileSystemPath is null)
        { Notify(ArchiveMemberCommandsMsg.HoldsOneFileText(outer), true); return; }
        using var command = await PrepareNativeArchiveCommandAsync(destination.WithPath(""));
        if (command is null) return;
        string shown = FileCat.Archives.ArchiveProvider.StandaloneMemberDisplayName(command.Target.Path, command.Target.Profile.Format);
        // The old contents are not kept: Enter cancels (plan §11.8).
        if (!await Dialogs.ConfirmAsync(ArchiveMemberCommandsMsg.ReplaceContentsTitle,
            ArchiveMemberCommandsMsg.ReplaceContentsQuestion(outer, items[0].Name, shown), ArchiveMemberCommandsMsg.ReplaceContents, danger: true)) return;
        try
        {
            var plan = command.Target.CreatePlan([new ArchiveChange(ArchiveChangeKind.Replace, ArchiveStandalone.MemberName, items[0].FileSystemPath)]);
            SubmitNativeArchiveCommand(command, plan, ArchiveMemberCommandsMsg.ReplaceContentsJobText(outer), origin, originLocation, mode);
        }
        catch (Exception error) when (error is IOException or ArgumentException or NotSupportedException)
        { if (!Services.Io.IsStopped) Notify(ArchiveMemberCommandsMsg.CannotReplaceContentsText(ErrorText.ForPeople(error)), true); }
    }

    private async Task AddToNativeArchiveAsync(JobKind kind, IReadOnlyList<ItemRef> items, Location destination, TransferOptions options,
        string? newName, QueueMode mode, TabViewModel? sourceTab, Location? sourceContext)
    {
        if (options.Conflicts is not (ConflictPolicy.Ask or ConflictPolicy.Skip or ConflictPolicy.Replace))
        { Notify(ArchiveMemberCommandsMsg.ConflictChoiceUnavailableText, true); return; }
        var origin = sourceTab ?? ActiveTab; var originLocation = sourceContext ?? origin?.Location;
        // These are captured before password/review dialogs; navigation cannot replace the selection or destination.
        var frozen = items.ToArray(); var folder = destination; string? incomingName = newName;
        if (Services.Archives.IsStandaloneTarget(destination))
        { await ReplaceCompressedContentsAsync(kind, frozen, destination, mode, origin, originLocation); return; }
        if (frozen.Select(item => incomingName ?? item.Name).Distinct(StringComparer.Ordinal).Count() != frozen.Length)
        { Notify(ArchiveMemberCommandsMsg.SameArchiveNameText, true); return; }
        using var command = await PrepareNativeArchiveCommandAsync(folder, moveSources: kind == JobKind.Move);
        if (command is null) return;
        if (incomingName is not null && command.Members.DirectoryExists(InArchive(folder, incomingName)))
        {
            var resolved = folder.WithPath(InArchive(folder, incomingName));
            var into = new PathValue(resolved.Path, PathSyntax.Slash);
            if (!await Dialogs.ConfirmAsync(ArchiveMemberCommandsMsg.ExistingFolderTitle, kind == JobKind.Move
                    ? ArchiveMemberCommandsMsg.MoveIntoFolderQuestion(into) : ArchiveMemberCommandsMsg.CopyIntoFolderQuestion(into),
                kind == JobKind.Move ? DialogContractsMsg.Move : DialogContractsMsg.Copy)) return;
            folder = resolved; incomingName = null;
        }
        if (command.Members.DestinationFolderProblem(folder.Path) is { } problem) { Notify(problem, true); return; }
        var changes = frozen.Select(item => new ArchiveChange(item.IsContainer ? ArchiveChangeKind.AddFolder : ArchiveChangeKind.AddFile,
            InArchive(folder, incomingName ?? item.Name), item.FileSystemPath)).ToArray();
        try
        {
            var plan = command.Target.CreatePlan(changes, moveSources: kind == JobKind.Move) with
            { AddConflictPolicy = options.Conflicts switch { ConflictPolicy.Skip => ArchiveAddConflictPolicy.Skip, ConflictPolicy.Replace => ArchiveAddConflictPolicy.Replace, _ => ArchiveAddConflictPolicy.Ask } };
            string archive = System.IO.Path.GetFileName(command.Target.Path);
            SubmitNativeArchiveCommand(command, plan, kind == JobKind.Move ? ArchiveMemberCommandsMsg.MoveItemsJobText(frozen.Length, archive)
                : ArchiveMemberCommandsMsg.AddItemsJobText(frozen.Length, archive), origin, originLocation, mode);
        }
        catch (Exception error) when (error is IOException or ArgumentException or NotSupportedException)
        { if (!Services.Io.IsStopped) Notify(ArchiveMemberCommandsMsg.CannotAddInputsText(ErrorText.ForPeople(error)), true); }
    }
}
