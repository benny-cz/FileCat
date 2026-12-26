using System.Security.Cryptography;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FileCat.Transfers;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.Selection;
using FileCat.Core.Operations;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.Views;

/// <param name="Panels">Panel locations captured when opening the transfer, with their roles and availability.</param>
public sealed record TransferDialogInput(JobKind Kind, IReadOnlyList<ItemRef> Items, LocalizedText Summary, string Destination, LocalizedText? TargetLabel, int HiddenMarked, bool FromResultSet,
    IReadOnlyList<PanelDestination>? Panels = null)
{
    /// <summary>A legacy recovery is an explicitly new transfer; show its missing intent beside the editable options.</summary>
    public LocalizedText? RecoveryReviewNotice { get; init; }
    public Location? BaseLocation { get; init; }
    public Location? InitialLocation { get; init; }
    internal LocalCopyDraft? LocalDraft { get; init; }
}

/// <summary>A panel's folder as a destination: its number, a short name, and the text that goes in the destination box.</summary>
public sealed record PanelDestination(int Number, string Name, string Destination, LocalizedText? Role = null, LocalizedText? Refusal = null);

public sealed record TransferDialogResult(string Destination, TransferOptions Options, bool Queue, bool IncludeHidden)
{
    public Location? ResolvedDestination { get; init; }
    public string? NewName { get; init; }
    internal LocalCopyReview? LocalReview { get; init; }
}

/// <param name="Unrecyclable">Examples (bounded); <paramref name="UnrecyclableCount"/> is the full count.</param>
public sealed record DeleteDialogInput(IReadOnlyList<ItemRef> Items, LocalizedText Summary, bool Permanent, int HiddenMarked, IReadOnlyList<(string Name, LocalizedText Why)> Unrecyclable, bool FromResultSet, int UnrecyclableCount = 0)
{
    public bool SkipDialog { get; init; }
}

public sealed record DeleteDialogResult(bool IncludeHidden, bool DeleteUnrecyclablePermanently);

/// <summary>Operation dialogs: concise, keyboard-first, and explicit about scope and destination (PI-05).</summary>
public static class OperationDialogs
{
    [DisplayText]
    internal static string RemoteReplacementWarning => OperationDialogsMsg.RemoteReplacement;

    private static TextBlock Muted([DisplayText] string text) => new() { Text = text, Classes = { "muted", "small" }, TextWrapping = TextWrapping.Wrap };

    private static TextBlock Text([DisplayText] string text, bool bold = false) =>
        new() { Text = text, TextWrapping = TextWrapping.Wrap, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, MaxWidth = 680, HorizontalAlignment = HorizontalAlignment.Left };

    /// <summary>The first names only: a captured selection may hold a million items.</summary>
    private static LocalizedText NameList(IReadOnlyList<ItemRef> items, int max = 6) =>
        Fmt.List(Enumerable.Range(0, Math.Min(max, items.Count)).Select(i => OperationDialogsMsg.QuotedNameText(items[i].Name)),
            items.Count > max ? ListKind.And : ListKind.Plain, max, items.Count - max);

    // ---- Copy / move ------------------------------------------------------------------------------------

    public static async Task<TransferDialogResult?> ShowTransferAsync(MainViewModel vm, TransferDialogInput input, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var kind = input.Kind == JobKind.Move ? JobKind.Move : JobKind.Copy;
        var local = input.LocalDraft;
        var body = new StackPanel { Spacing = 6 };
        if (input.RecoveryReviewNotice is { } recoveryNotice) body.Children.Add(Text(recoveryNotice));
        // The title is the verb; the body says what (one item by name, several counted and then named).
        var single = input.Items.Count == 1 ? input.Items[0] : null;
        var summary = Text(single is null || single.Name.Length == 0 ? OperationDialogsMsg.TransferItems(kind, input.Summary)
            : single.IsContainer ? OperationDialogsMsg.TransferFolder(kind, single.Name)
            : single.Size >= 0 ? OperationDialogsMsg.TransferFileWithSize(kind, single.Name, single.Size)
            : OperationDialogsMsg.TransferFile(kind, single.Name), bold: true);
        body.Children.Add(summary);
        if (single is null && local is null) body.Children.Add(Muted(NameList(input.Items)));
        var toLabel = new TextBlock { Text = input.TargetLabel is null ? OperationDialogsMsg.To : OperationDialogsMsg.ToTarget(input.TargetLabel), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        // With no target panel (one panel, or none chosen) nothing fills the box in: say why, not only that it is empty.
        string emptyDestination = input.TargetLabel is null ? OperationDialogsMsg.NoTargetPanel(kind) : OperationsMsg.EnterDestination;
        body.Children.Add(toLabel);
        var dest = new TextBox { Text = input.Destination };
        AutomationProperties.SetName(dest, OperationDialogsMsg.DestinationName);
        // Typing a destination suggests the folders that complete it; choosing one fills it in (Enter then starts).
        // The box's own panel holds the suggestions' popup (the stack would space it like a row).
        var destHost = new Panel { Children = { dest } };
        body.Children.Add(destHost);
        var completion = new PathCompletion(dest, destHost, () => vm.Services.Settings.ShowHidden, () => input.Destination,
            tabKeepsFolder: true);
        completion.Chosen += path =>
        {
            dest.Text = path;
            dest.CaretIndex = path.Length;
        };
        if (input.Panels is { Count: > 0 } panels && (DesktopReleaseFeatures.DestinationPanelReview || panels.Count > 1))
            body.Children.Add(PanelDestinationChoices.Create(dest, panels, panel =>
            {
                // A chosen panel folder is not typed text: no folder suggestions open over the choices.
                completion.Place(panel.Destination);
                if (panel.Role is null) toLabel.Text = OperationDialogsMsg.ToTarget(OperationsMsg.PanelAsDestinationText(panel.Number));
            }, value => value, role =>
            {
                if (DesktopReleaseFeatures.DestinationPanelReview) toLabel.Text = OperationDialogsMsg.ToTarget(role);
            }));
        // Paths in these lines wrap after separators only (the text itself stays plain).
        var interpretation = new PathTextBlock { Classes = { "muted", "small" }, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(interpretation, "Effective transfer destination");
        AutomationProperties.SetLiveSetting(interpretation, AutomationLiveSetting.Polite);
        body.Children.Add(interpretation);
        var mappingMode = new ComboBox
        {
            ItemsSource = new[] { OperationDialogsMsg.ChooseWhenAmbiguous, OperationDialogsMsg.IntoFolder, OperationDialogsMsg.UseExactName },
            SelectedIndex = 0,
        };
        var pathSyntax = new ComboBox
        {
            ItemsSource = new[] { OperationDialogsMsg.LiteralPath, OperationDialogsMsg.ExpandPath, OperationDialogsMsg.ProviderPath },
            SelectedIndex = 0,
        };
        var mappings = new PathTextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 680, HorizontalAlignment = HorizontalAlignment.Left };
        var previousMappings = new Button { Content = OperationDialogsMsg.PreviousPaths };
        var nextMappings = new Button { Content = OperationDialogsMsg.NextPaths };
        var mappingPages = new StackPanel
        {
            IsVisible = false, Orientation = Orientation.Horizontal, Spacing = 6,
            Children = { previousMappings, nextMappings },
        };
        if (local is not null)
        {
            body.Children.Add(new DialogForm((OperationDialogsMsg.InterpretationLabel, mappingMode), (OperationDialogsMsg.SyntaxLabel, pathSyntax)));
            body.Children.Add(mappings);
            body.Children.Add(mappingPages);
        }
        var signedCabinetWarning = new TextBlock
        {
            Text = ArchiveMemberCommandsMsg.SignedCabinetChange,
            TextWrapping = TextWrapping.Wrap, Classes = { "warning" }, IsVisible = false,
        };
        AutomationProperties.SetAutomationId(signedCabinetWarning, "Signed CAB change warning");
        AutomationProperties.SetLiveSetting(signedCabinetWarning, AutomationLiveSetting.Assertive);
        body.Children.Add(signedCabinetWarning);
        var baseLocation = input.BaseLocation ?? vm.ActiveTab?.Location;
        var destinationError = new TextBlock { Classes = { "error" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        AutomationProperties.SetAutomationId(destinationError, "Destination validation error");
        AutomationProperties.SetLiveSetting(destinationError, AutomationLiveSetting.Assertive);
        body.Children.Add(destinationError);

        var conflicts = new ComboBox
        {
            ItemsSource = new[] { OperationDialogsMsg.AskEachTime, OperationDialogsMsg.SkipExisting, OperationDialogsMsg.Replace, OperationDialogsMsg.ReplaceIfNewer,
                OperationDialogsMsg.KeepBothRenameCopy, OperationDialogsMsg.KeepBothRenameExisting },
            SelectedIndex = input.RecoveryReviewNotice is null ? 0 : 1,
            MinWidth = 260,
        };
        var verify = new ComboBox { ItemsSource = new[] { OperationDialogsMsg.VerifyFast, OperationDialogsMsg.VerifyContent }, SelectedIndex = vm.Services.Settings.DefaultVerify == "ReadBack" ? 1 : 0, MinWidth = 260 };
        var filter = new TextBox { PlaceholderText = OperationDialogsMsg.FilterPlaceholder, MinWidth = 260 };
        var limit = new TextBox { PlaceholderText = OperationDialogsMsg.UnlimitedPlaceholder, MinWidth = 120 };
        bool reviewedResultMove = local is not null && input.FromResultSet && input.Kind == JobKind.Move;
        var flatten = new CheckBox
        {
            Content = reviewedResultMove ? OperationDialogsMsg.FlatNamesRequired : OperationDialogsMsg.Flatten,
            IsVisible = input.FromResultSet,
            IsChecked = reviewedResultMove,
            IsEnabled = !reviewedResultMove,
        };
        var grid = new DialogForm((OperationDialogsMsg.IfExistsLabel, conflicts), (OperationDialogsMsg.VerificationLabel, verify),
            (OperationDialogsMsg.OnlyMatchingLabel, filter), (OperationDialogsMsg.SpeedLimitLabel, limit)) { Margin = new Thickness(0, 4, 0, 0) };
        var remoteReplacementWarning = new TextBlock
        {
            Text = RemoteReplacementWarning, TextWrapping = TextWrapping.Wrap,
            Classes = { "warning" }, IsVisible = false,
        };
        AutomationProperties.SetAutomationId(remoteReplacementWarning, "Remote replacement concurrency warning");
        AutomationProperties.SetLiveSetting(remoteReplacementWarning, AutomationLiveSetting.Assertive);
        var optionsPanel = new StackPanel { Spacing = 4 };
        // Keep the consequential warning beside the choice. Placing it after
        // the full options form left it below the viewport in a narrow window.
        optionsPanel.Children.Add(remoteReplacementWarning);
        optionsPanel.Children.Add(grid);
        optionsPanel.Children.Add(flatten);
        var expander = new Expander { Header = OperationDialogsMsg.Options, Content = optionsPanel, HorizontalAlignment = HorizontalAlignment.Stretch, IsExpanded = input.RecoveryReviewNotice is not null };
        body.Children.Add(expander);
        CheckBox? includeHidden = null;
        if (input.HiddenMarked > 0)
        {
            includeHidden = new CheckBox { Content = BulkRenameMsg.IncludeHidden(input.HiddenMarked), IsChecked = true };
            body.Children.Add(includeHidden);
        }
        var error = new TextBlock { Classes = { "error" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        AutomationProperties.SetAutomationId(error, "Transfer options error");
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Assertive);
        body.Children.Add(error);
        void ClearOptionError()
        {
            error.IsVisible = false;
            AutomationProperties.SetHelpText(filter, string.Empty);
            AutomationProperties.SetHelpText(limit, string.Empty);
        }
        void ShowOptionError(TextBox field, [DisplayText] string message, bool focusField = true)
        {
            error.Text = message;
            error.IsVisible = true;
            AutomationProperties.SetHelpText(field, message);
            if (focusField) field.Focus();
        }
        filter.TextChanged += (_, _) => ClearOptionError();
        limit.TextChanged += (_, _) => ClearOptionError();
        body.Children.Add(Muted(OperationDialogsMsg.StartHint()));

        int destinationRevision = 0;
        bool destinationOpen = true;
        string? validatedText = null;
        TransferDestinationResolution? resolved = null;
        LocalCopyReview? localReview = null;
        (string Text, int Mapping, int Syntax, bool Hidden, int Conflict, int Verify, string? Mask, string? Rate,
            bool Flatten)? localInput = null;
        bool usingSuggestion = input.InitialLocation is { IsFileSystem: true };
        int mappingOffset = 0;
        const int mappingPageSize = 4;
        CancellationTokenSource? destinationCancellation = null;
        int announcedRemoteChoice = -1;
        var macRemoteWarningTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        macRemoteWarningTimer.Tick += (_, _) =>
        {
            macRemoteWarningTimer.Stop();
            if (!destinationOpen || !remoteReplacementWarning.IsEffectivelyVisible) return;
            // VoiceOver can discard a live-region event while the native
            // replacement popup still owns its cursor. Speak after it closes.
            if (conflicts.IsDropDownOpen) macRemoteWarningTimer.Start();
            else LiveRegions.Repeat(remoteReplacementWarning);
        };
        void UpdateRemoteReplacementWarning()
        {
            bool visible = (resolved?.Destination?.Scheme is Schemes.Sftp or Schemes.Ftp) &&
                (conflicts.SelectedIndex is 2 or 3);
            remoteReplacementWarning.IsVisible = visible;
            AutomationProperties.SetHelpText(conflicts, visible ? RemoteReplacementWarning : string.Empty);
            if (!visible)
            {
                announcedRemoteChoice = -1;
                macRemoteWarningTimer.Stop();
            }
            else if (announcedRemoteChoice != conflicts.SelectedIndex)
            {
                announcedRemoteChoice = conflicts.SelectedIndex;
                // The warning has static text. Showing it does not change its accessible name,
                // so a live region alone stays silent to a screen reader.
                if (OperatingSystem.IsMacOS()) macRemoteWarningTimer.Start();
                else LiveRegions.Repeat(remoteReplacementWarning);
            }
        }
        conflicts.SelectionChanged += (_, _) => UpdateRemoteReplacementWarning();
        var destinationDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        bool IsLocalPath() => local is not null && pathSyntax.SelectedIndex != 2;
        (string Text, int Mapping, int Syntax, bool Hidden, int Conflict, int Verify, string? Mask, string? Rate,
            bool Flatten) LocalInput() =>
            (dest.Text ?? "", mappingMode.SelectedIndex, pathSyntax.SelectedIndex, includeHidden?.IsChecked != false,
                conflicts.SelectedIndex, verify.SelectedIndex, filter.Text, limit.Text, flatten.IsChecked == true);
        bool CanSubmit() => IsLocalPath()
            ? localReview is { IsPrepared: true } reviewed && local!.IsCurrent(reviewed) && localInput == LocalInput()
            : resolved is { Valid: true } && validatedText == (dest.Text ?? string.Empty).Trim() &&
                (local is null || local.IsSelectionCurrent && localInput == LocalInput());
        void ShowLocalPreparation()
        {
            if (!destinationOpen || local is null || !IsLocalPath() || localReview is { IsPrepared: true }) return;
            int total = local.EffectiveCount(includeHidden?.IsChecked != false);
            interpretation.Text = OperationDialogsMsg.PreparingIdentities(local.PreparedRootCount, total);
            AutomationProperties.SetHelpText(dest, interpretation.Text);
        }
        if (local is not null) local.PreparationChanged += ShowLocalPreparation;
        void ShowMappings()
        {
            mappings.Text = "";
            mappingPages.IsVisible = false;
            if (localReview is not { IsPrepared: true } reviewed || local?.IsCurrent(reviewed) != true) return;
            int count = Math.Min(mappingPageSize, reviewed.RootCount - mappingOffset);
            mappings.Text = Fmt.Lines(Enumerable.Range(mappingOffset, count).Select(i =>
            {
                var mapping = local.MappingAt(reviewed, i);
                PathValue from = PathValue.Local(mapping.Source), to = PathValue.Local(mapping.Destination);
                return mapping.MergesDirectory ? OperationDialogsMsg.MappingMergesText(from, to)
                    : mapping.DestinationExists ? OperationDialogsMsg.MappingExistsText(from, to)
                    : Fmt.Route(DialogText.WholePath(mapping.Source), DialogText.WholePath(mapping.Destination));
            }).ToArray());
            mappingPages.IsVisible = reviewed.RootCount > mappingPageSize;
            previousMappings.IsEnabled = mappingOffset > 0;
            nextMappings.IsEnabled = mappingOffset + count < reviewed.RootCount;
        }
        previousMappings.Click += (_, _) => { mappingOffset -= mappingPageSize; ShowMappings(); };
        nextMappings.Click += (_, _) => { mappingOffset += mappingPageSize; ShowMappings(); };
        async Task ValidateDestinationAsync(int mine, string text)
        {
            using var cancellation = new CancellationTokenSource();
            destinationCancellation = cancellation;
            TransferDestinationResolution result;
            LocalCopyReview? prepared = null;
            var attempt = LocalInput();
            SelectionSnapshot? borrowed = null;
            try
            {
                if (IsLocalPath())
                {
                    if (!TryReadOptions(out var options, focusField: false))
                    {
                        interpretation.Text = OperationDialogsMsg.ReviewOptions(kind);
                        return;
                    }
                    prepared = await local!.PrepareAsync(new(text, (LocalCopyDestinationMode)attempt.Mapping, attempt.Hidden,
                        new(options.Conflicts, options.Verify, options.Filter, options.RateLimit, options.Flatten),
                        usingSuggestion && text == input.Destination && attempt.Syntax == 0, attempt.Syntax == 1,
                        Kind: input.Kind, ReviewSameItem: DesktopReleaseFeatures.DestinationPanelReview));
                    var description = prepared.Destination is not { } target ? null :
                        prepared.NewName is { } name ? OperationDialogsMsg.ExactNameInText(name, PathValue.Local(target.Path))
                        : prepared.CreatesFolder ? OperationDialogsMsg.CreateFolderUnderText(PathValue.Local(target.Path), PathValue.Local(prepared.ExistingAncestor!))
                        : OperationDialogsMsg.IntoFolderAtText(PathValue.Local(target.Path));
                    if (prepared.IsPrepared)
                        description = Fmt.Parts(description,
                            prepared.SameItemSkipped > 0 ? OperationDialogsMsg.LeavingInPlaceText(prepared.SameItemSkipped) : null,
                            prepared.ExistingRelativeFolderCount > 0 ? OperationDialogsMsg.UseExistingFoldersText(prepared.ExistingRelativeFolderCount) : null,
                            prepared.NewRelativeFolderCount > 0 ? OperationDialogsMsg.CreateNewFoldersText(prepared.NewRelativeFolderCount) : null);
                    result = new(prepared.Destination, prepared.NewName, prepared.Problem, description ?? LocalizedText.Empty);
                }
                else
                {
                    borrowed = local?.RetainRoots(attempt.Hidden);
                    result = borrowed is { Count: 0 } ? new(null, null, OperationDialogsMsg.NoMarkedItemsVisibleText, LocalizedText.Empty) :
                        await vm.ResolveTransferDestinationAsync(text, borrowed ?? input.Items,
                            baseLocation, input.InitialLocation, input.Destination, cancellation.Token);
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                result = new(null, null, OperationDialogsMsg.CannotCheckDestinationText(ErrorText.ForPeople(ex)), LocalizedText.Empty);
            }
            finally
            {
                borrowed?.Release();
                if (ReferenceEquals(destinationCancellation, cancellation)) destinationCancellation = null;
            }
            if (!destinationOpen || mine != destinationRevision) return;
            localInput = attempt;
            localReview = prepared;
            resolved = result;
            validatedText = text.Trim();
            ShowMappings();
            UpdateRemoteReplacementWarning();
            signedCabinetWarning.IsVisible = result.Valid && result.Destination is { Scheme: Schemes.Archive } cabinet &&
                vm.Services.Archives.CarriesSignature(cabinet);
            interpretation.Text = result.Description;
            destinationError.Text = result.Error is null ? null
                : string.IsNullOrWhiteSpace(text) ? emptyDestination : OperationDialogsMsg.DestinationProblem(result.Error);
            destinationError.IsVisible = result.Error is not null;
            AutomationProperties.SetHelpText(dest, destinationError.Text ?? result.Description);
        }
        void StartDestinationValidation()
        {
            int mine = destinationRevision;
            string text = dest.Text ?? string.Empty;
            _ = ValidateDestinationAsync(mine, text);
        }
        destinationDebounce.Tick += (_, _) => { destinationDebounce.Stop(); StartDestinationValidation(); };
        void DestinationChanged()
        {
            if (!destinationOpen) return;
            destinationRevision++;
            destinationCancellation?.Cancel();
            local?.Invalidate();
            destinationDebounce.Stop();
            resolved = null;
            localReview = null;
            localInput = null;
            mappingOffset = 0;
            ShowMappings();
            if (local is not null)
            {
                int count = local.EffectiveCount(includeHidden?.IsChecked != false);
                summary.Text = OperationDialogsMsg.TransferCount(kind, count);
                mappingMode.IsEnabled = pathSyntax.SelectedIndex != 2;
            }
            validatedText = null;
            UpdateRemoteReplacementWarning();
            signedCabinetWarning.IsVisible = false;
            destinationError.IsVisible = false;
            interpretation.Text = string.IsNullOrWhiteSpace(dest.Text) ? emptyDestination : OperationDialogsMsg.CheckingDestination;
            AutomationProperties.SetHelpText(dest, interpretation.Text);
            destinationDebounce.Start();
        }
        dest.TextChanged += (_, _) =>
        {
            if (dest.Text != input.Destination) usingSuggestion = false;
            DestinationChanged();
        };
        if (local is not null)
        {
            mappingMode.SelectionChanged += (_, _) => DestinationChanged();
            pathSyntax.SelectionChanged += (_, _) => DestinationChanged();
            conflicts.SelectionChanged += (_, _) => DestinationChanged();
            verify.SelectionChanged += (_, _) => DestinationChanged();
            filter.TextChanged += (_, _) => DestinationChanged();
            limit.TextChanged += (_, _) => DestinationChanged();
            flatten.IsCheckedChanged += (_, _) => DestinationChanged();
            if (includeHidden is not null) includeHidden.IsCheckedChanged += (_, _) => DestinationChanged();
        }
        int historyIndex = -1;
        dest.KeyDown += (_, e) =>
        {
            var h = vm.Services.History.CopyDestinations;
            if (h.Count == 0 || (e.KeyModifiers & KeyModifiers.Alt) == 0 && e.Key is not (Key.Up or Key.Down)) return;
            if (e.Key == Key.Up && historyIndex < h.Count - 1) historyIndex++;
            else if (e.Key == Key.Down && historyIndex > 0) historyIndex--;
            else return;
            completion.Place(h[historyIndex]);
            e.Handled = true;
        };
        DestinationChanged();
        Dispatcher.UIThread.Post(() => dest.SelectAll(), DispatcherPriority.Input);

        TransferDialogResult? accepted = null;
        bool TryReadOptions(out TransferOptions options, bool focusField)
        {
            options = new();
            Mask? mask = null;
            if (!string.IsNullOrWhiteSpace(filter.Text))
            {
                if (!Mask.TryParse(filter.Text, out var m, out var maskError))
                {
                    ShowOptionError(filter, OperationDialogsMsg.FilterProblem(maskError!), focusField);
                    return false;
                }
                mask = m;
            }
            long rate = 0;
            if (!string.IsNullOrWhiteSpace(limit.Text))
            {
                if (!RateLimitInput.TryParse(limit.Text, out rate, out var speedError))
                {
                    ShowOptionError(limit, speedError!, focusField);
                    return false;
                }
            }
            options = new TransferOptions
            {
                Conflicts = conflicts.SelectedIndex switch
                {
                    1 => ConflictPolicy.Skip,
                    2 => ConflictPolicy.Replace,
                    3 => ConflictPolicy.ReplaceIfNewer,
                    4 => ConflictPolicy.KeepBothRenameIncoming,
                    5 => ConflictPolicy.KeepBothRenameExisting,
                    _ => ConflictPolicy.Ask,
                },
                Verify = verify.SelectedIndex == 1 ? VerifyMode.ReadBack : VerifyMode.Native,
                Filter = mask,
                RateLimit = rate,
                Flatten = flatten.IsChecked == true,
            };
            return true;
        }
        bool TryAccept(bool queue)
        {
            accepted = null;
            if (!TryReadOptions(out var options, focusField: true)) return false;
            if (!CanSubmit() || resolved is not { Valid: true } destinationResult)
            {
                dest.Focus();
                return false;
            }
            ClearOptionError();
            accepted = new TransferDialogResult(IsLocalPath() ? dest.Text! : dest.Text!.Trim(), options, queue, includeHidden?.IsChecked != false)
            {
                ResolvedDestination = destinationResult.Destination,
                NewName = destinationResult.NewName,
                LocalReview = localReview,
            };
            return true;
        }
        var closer = new DialogCloser();
        using var stopRegistration = cancellationToken.Register(() => Dispatcher.UIThread.Post(() => closer.Close(null), DispatcherPriority.Input));
        var result = await vm.Dialogs.ShowCustomAsync(input.RecoveryReviewNotice is null ? OperationDialogsMsg.TransferTitle(kind) : OperationDialogsMsg.NewTransferTitle(kind), body,
            [new DialogButton(DialogContractsMsg.Cancel, "cancel", IsCancel: true),
             new DialogButton(OperationDialogsMsg.Queue, "queue") { IsAvailable = CanSubmit, Validate = () => TryAccept(queue: true) },
             new DialogButton(OperationDialogsMsg.StartTransfer(kind), "start", IsDefault: true) { IsAvailable = CanSubmit, Validate = () => TryAccept(queue: false) }],
            dest, closer: closer);
        destinationOpen = false;
        if (local is not null) local.PreparationChanged -= ShowLocalPreparation;
        destinationRevision++;
        destinationCancellation?.Cancel();
        destinationDebounce.Stop();
        macRemoteWarningTimer.Stop();
        return !cancellationToken.IsCancellationRequested && result is ("start" or "queue") ? accepted : null;
    }

    /// <summary>A server's share or a mapped network drive (Windows): what may take long to answer.</summary>
    internal static bool IsNetworkPath(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)) return true;
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            return Path.GetPathRoot(path) is { Length: > 0 } root && new DriveInfo(root).DriveType == DriveType.Network;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    // ---- Delete -------------------------------------------------------------------------------------------

    public static async Task<DeleteDialogResult?> ShowDeleteAsync(MainViewModel vm, DeleteDialogInput input)
    {
        var body = new StackPanel { Spacing = 6 };
        string? single = input.Items.Count == 1 ? input.Items[0].Name : null;
        body.Children.Add(Text(input.Permanent
            ? single is null ? OperationDialogsMsg.DeletePermanentlyItems(input.Summary) : OperationDialogsMsg.DeletePermanentlyItem(single)
            : single is null ? OperationDialogsMsg.MoveItemsToBin(RecycleText.Kind, input.Summary) : OperationDialogsMsg.MoveItemToBin(RecycleText.Kind, single), bold: true));
        if (input.Items.Count > 1) body.Children.Add(Muted(NameList(input.Items, 8)));
        if (input.FromResultSet) body.Children.Add(Text(OperationDialogsMsg.OriginalItemsNotSetEntries));
        CheckBox? includeHidden = null;
        if (input.HiddenMarked > 0)
        {
            includeHidden = new CheckBox { Content = OperationDialogsMsg.AlsoDeleteHidden(input.HiddenMarked), IsChecked = false };
            body.Children.Add(includeHidden);
        }
        RadioButton? deletePermanently = null;
        int unrecyclableCount = Math.Max(input.UnrecyclableCount, input.Unrecyclable.Count);
        if (unrecyclableCount > 0)
        {
            var warn = new StackPanel { Spacing = 4, Margin = new Thickness(0, 6, 0, 0) };
            warn.Children.Add(new TextBlock { Text = OperationDialogsMsg.CannotGoToBin(RecycleText.Kind, unrecyclableCount), Classes = { "warning" }, FontWeight = FontWeight.SemiBold });
            foreach (var (name, why) in input.Unrecyclable.Take(6)) warn.Children.Add(Muted(Fmt.Bullets([OperationDialogsMsg.UnrecyclableItemText(name, why)])));
            var skip = new RadioButton { Content = OperationDialogsMsg.LeaveUntouched, IsChecked = true, GroupName = "unrecyclable" };
            deletePermanently = new RadioButton { Content = OperationDialogsMsg.DeleteThosePermanently, GroupName = "unrecyclable" };
            warn.Children.Add(skip);
            warn.Children.Add(deletePermanently);
            body.Children.Add(warn);
        }
        var result = await vm.Dialogs.ShowCustomAsync(input.Permanent ? OperationDialogsMsg.DeletePermanentlyTitle : OperationDialogsMsg.DeleteTitle, body,
            [new DialogButton(DialogContractsMsg.Cancel, "cancel", IsCancel: true),
             new DialogButton(input.Permanent ? DialogContractsMsg.DeletePermanently : DialogContractsMsg.Delete, "ok", IsDefault: true, IsDanger: input.Permanent)]);
        if (result as string != "ok") return null;
        return new DeleteDialogResult(includeHidden?.IsChecked == true, deletePermanently?.IsChecked == true);
    }

    // ---- Decisions from running jobs -------------------------------------------------------------------

    public static async Task<Decision> ShowDecisionAsync(MainViewModel vm, PendingDecision pending)
    {
        var job = pending.Job;
        if (job.Token.IsCancellationRequested || pending.Task.IsCompleted) return new Decision(DecisionAction.CancelJob);
        var closer = new DialogCloser();
        var dialog = pending.Request switch
        {
            ConflictRequest c => ConflictAsync(vm, job, c, closer),
            ErrorRequest e => ErrorAsync(vm, job, e, closer),
            ConfirmRequest cr => ConfirmAsync(vm, job, cr, closer),
            StorageEfsRecoveryDecision efs => EfsRecoveryAsync(vm, efs, closer),
            _ => Task.FromResult(new Decision(DecisionAction.CancelJob)),
        };
        using var stopped = new CancellationTokenSource();
        using var canceled = job.Token.Register(() => vm.Services.Ui.Post(() => closer.Close(DecisionAction.CancelJob)));
        async Task ObserveResolution()
        {
            try
            {
                await pending.Task.WaitAsync(stopped.Token);
                closer.Close(DecisionAction.CancelJob);
            }
            catch (OperationCanceledException) when (stopped.IsCancellationRequested) { }
        }
        var observation = ObserveResolution();
        try { return await dialog; }
        finally { stopped.Cancel(); await observation; }
    }

    private static async Task<Decision> EfsRecoveryAsync(MainViewModel vm, StorageEfsRecoveryDecision request, DialogCloser closer)
    {
        if (request.Keys.IsDefaultOrEmpty) return new(DecisionAction.CancelJob);
        var body = new StackPanel { Spacing = 8, MinWidth = 460, MaxWidth = 620 };
        body.Children.Add(Text(OperationDialogsMsg.WindowsAccount(request.Invoker, request.InvokerSid)));
        int selectedIndex = 0;
        for (int i = 0; i < request.Keys.Length; i++)
            if (request.Keys[i].CertificateSha1 == request.SelectedCertificateSha1) { selectedIndex = i; break; }
        var candidates = new ComboBox
        {
            ItemsSource = request.Keys.Select(key => Fmt.Parts(key.Subject is { Length: > 0 } subject ? DialogText.WholeName(subject) : null,
                LocalizedText.Of(MessageArg.Code(key.CertificateSha1))).ToString()).ToArray(),
            SelectedIndex = selectedIndex,
        };
        AutomationProperties.SetName(candidates, OperationDialogsMsg.EfsCertificateName);
        body.Children.Add(candidates);
        body.Children.Add(Text(OperationDialogsMsg.EfsKeepBackupReachable));
        body.Children.Add(Text(OperationDialogsMsg.EfsUseExistingArrangement));
        body.Children.Add(Text(OperationDialogsMsg.EfsWindowsChoosesKey));
        if (request.PreviousResult is { } previous) body.Children.Add(Text(previous));
        if (request.CleanupProblem is { } cleanup)
        {
            body.Children.Add(Text(cleanup.Message));
            if (request.RetainedSetupPath is { } path) body.Children.Add(Muted(Formatters.SafeName(path)));
        }

        nint owner = vm.View.TopLevel?.TryGetPlatformHandle() is { HandleDescriptor: "HWND", Handle: not 0 } hwnd ? hwnd.Handle : 0;
        StorageEfsRecoveryKeyOption? Selected() =>
            (uint)candidates.SelectedIndex < (uint)request.Keys.Length ? request.Keys[candidates.SelectedIndex] : null;
        bool CanAccess() => owner != 0 && Selected() is { RequiresProviderAccess: true };
        bool CanDeclare() => Selected() is { RequiresProviderAccess: false };
        bool CanBackUp() => owner != 0 && Selected() is { RequiresProviderAccess: false, BackupProblem: null };

        var buttons = new List<DialogButton>();
        var access = new DialogButtonPresentation(new(OperationDialogsMsg.AccessEfsKey));
        var backup = new DialogButtonPresentation(new(OperationDialogsMsg.BackUpEfsKey));
        var declare = new DialogButtonPresentation(new(OperationDialogsMsg.UseExistingRecovery));
        bool offersAccess = request.Keys.Any(key => key.RequiresProviderAccess);
        if (offersAccess || request.Keys.Any(key => key.BackupProblem is not null))
        {
            var accessHint = Text("");
            AutomationProperties.SetAutomationId(accessHint, "EFS recovery key availability");
            AutomationProperties.SetLiveSetting(accessHint, AutomationLiveSetting.Polite);
            void UpdateAccessHint()
            {
                var selected = Selected();
                accessHint.Text = selected is { RequiresProviderAccess: true }
                    ? owner != 0 ? OperationDialogsMsg.WindowsMayAskForKey : OperationDialogsMsg.OpenFromVisibleWindow
                    : selected?.BackupProblem?.Text ?? "";
                accessHint.IsVisible = accessHint.Text.Length != 0;
                AutomationProperties.SetHelpText(candidates, accessHint.Text);
                access.Update(access.Snapshot);
                backup.Update(backup.Snapshot);
                declare.Update(declare.Snapshot);
            }
            candidates.SelectionChanged += (_, _) => UpdateAccessHint();
            UpdateAccessHint();
            body.Children.Insert(2, accessHint);
            if (owner != 0 && offersAccess) buttons.Add(new(OperationDialogsMsg.AccessEfsKey, DecisionAction.AccessEfsKey)
                { IsAvailable = CanAccess, Validate = CanAccess, Presentation = access });
        }
        if (owner != 0) buttons.Add(new(OperationDialogsMsg.BackUpEfsKey, DecisionAction.BackUpEfsKey)
            { IsAvailable = CanBackUp, Validate = CanBackUp, Presentation = backup });
        buttons.Add(new(OperationDialogsMsg.UseExistingRecovery, DecisionAction.DeclareEfsRecovery)
            { IsAvailable = CanDeclare, Validate = CanDeclare, Presentation = declare });
        buttons.Add(new(OperationDialogsMsg.CancelOperation, DecisionAction.CancelJob, IsDefault: true, IsCancel: true));
        var answer = await vm.Dialogs.ShowCustomAsync(request.Title, body, buttons, closer: closer);
        bool approved = answer switch
        {
            DecisionAction.AccessEfsKey => CanAccess(),
            DecisionAction.BackUpEfsKey => CanBackUp(),
            DecisionAction.DeclareEfsRecovery => CanDeclare(),
            _ => false,
        };
        return approved && Selected() is { } selected
            ? new((DecisionAction)answer!) { EfsRecovery = new(selected.CertificateSha1, owner) }
            : new(DecisionAction.CancelJob);
    }

    private static async Task<Decision> ConflictAsync(MainViewModel vm, Job job, ConflictRequest c, DialogCloser closer)
    {
        bool rename = job.Kind == JobKind.Rename;
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(Muted(job.Title));
        // The title above usually names the destination already: the folder is repeated only when it says more.
        string folder = Path.GetDirectoryName(c.DestinationPath) ?? string.Empty;
        var exists = Names(job.TitleText, folder) ? OperationDialogsMsg.ExistsThereText(c.Message) : OperationDialogsMsg.ExistsInText(c.Message, PathValue.Local(folder));
        body.Children.Add(Text(exists, bold: true));
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto") };
        void Cell(int r, int col, [DisplayText] string text, bool bold = false)
        {
            var t = new TextBlock { Text = text, Margin = new Thickness(0, 2, 16, 2), FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(t, r);
            Grid.SetColumn(t, col);
            grid.Children.Add(t);
        }
        bool existingNewer = !c.IncomingIsNewer && c.Existing.ModifiedUtc > c.Incoming.ModifiedUtc;
        static string SizeOf(FileSystemItemInfo item) => item.IsDirectory ? OperationDialogsMsg.FolderInPlaceOfSize : Fmt.Size(item.Size, SizeStyle.Exact);
        static LocalizedText TimeOf(FileSystemItemInfo item, bool newer) =>
            newer ? OperationDialogsMsg.NewerTimeText(FormatTime(item.ModifiedUtc)) : FormatTime(item.ModifiedUtc);
        Cell(0, 1, OperationDialogsMsg.IncomingColumn, true);
        Cell(0, 2, OperationDialogsMsg.ExistingColumn, true);
        Cell(1, 0, OperationDialogsMsg.SizeRow);
        Cell(1, 1, SizeOf(c.Incoming));
        Cell(1, 2, SizeOf(c.Existing));
        Cell(2, 0, OperationDialogsMsg.ModifiedRow);
        Cell(2, 1, TimeOf(c.Incoming, c.IncomingIsNewer));
        Cell(2, 2, TimeOf(c.Existing, existingNewer));
        LocalizedText incomingAttributes = Attr(c.Incoming.Attributes), existingAttributes = Attr(c.Existing.Attributes);
        if (!incomingAttributes.IsEmpty || !existingAttributes.IsEmpty)
        {
            Cell(3, 0, OperationDialogsMsg.AttributesRow);
            Cell(3, 1, incomingAttributes.IsEmpty ? "—" : incomingAttributes);
            Cell(3, 2, existingAttributes.IsEmpty ? "—" : existingAttributes);
        }
        body.Children.Add(grid);
        TextBlock? remoteReplacementWarning = null;
        if (job.Request.Destination?.Scheme is Schemes.Sftp or Schemes.Ftp)
        {
            remoteReplacementWarning = new TextBlock { Text = RemoteReplacementWarning, TextWrapping = TextWrapping.Wrap, Classes = { "warning" } };
            AutomationProperties.SetAutomationId(remoteReplacementWarning, "Remote replacement concurrency warning");
            AutomationProperties.SetLiveSetting(remoteReplacementWarning, AutomationLiveSetting.Assertive);
            body.Children.Add(remoteReplacementWarning);
        }
        var mismatch = c.TypeMismatch ? OperationDialogsMsg.FileAndFolderText : null;
        var sameItem = !c.SameItem ? null : rename ? OperationDialogsMsg.NamesOfSameItemText : OperationDialogsMsg.SameItemOnlyRenamedText;
        if (mismatch is not null) body.Children.Add(new TextBlock { Text = mismatch, TextWrapping = TextWrapping.Wrap, Classes = { "warning" } });
        if (sameItem is not null) body.Children.Add(new TextBlock { Text = sameItem, TextWrapping = TextWrapping.Wrap, Classes = { "warning" } });
        if (c.RenameBackupName is { } backup) body.Children.Add(Text(OperationDialogsMsg.ExistingKeptAs(backup)));
        void SuggestedName([DisplayText] string label, string? name)
        {
            if (name is null) return;
            body.Children.Add(Muted(label));
            string display = Formatters.SafeName(name);
            var value = new SelectableTextBlock { Text = display, TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetName(value, label);
            if (!string.Equals(display, name, StringComparison.Ordinal))
                AutomationProperties.SetHelpText(value, OperationDialogsMsg.EscapedNameHelp);
            body.Children.Add(value);
            if (!string.Equals(display, name, StringComparison.Ordinal))
                body.Children.Add(Muted(OperationDialogsMsg.EscapedNameNote));
        }
        SuggestedName(OperationDialogsMsg.IncomingCopyName, c.SuggestedIncomingName);
        if (!c.TypeMismatch) SuggestedName(OperationDialogsMsg.ExistingItemName, c.SuggestedExistingName);

        var tools = DialogLayout.Actions();
        var compareResult = Muted(string.Empty);
        bool dialogOpen = true;
        CancellationTokenSource? comparison = null;
        if (!c.Incoming.IsDirectory && !c.Existing.IsDirectory)
        {
            var viewIn = new Button { Content = OperationDialogsMsg.ViewIncoming };
            viewIn.Click += async (_, _) => await ViewerLauncher.OpenPath(vm.Services, c.SourcePath);
            var viewEx = new Button { Content = OperationDialogsMsg.ViewExisting };
            viewEx.Click += async (_, _) => await ViewerLauncher.OpenPath(vm.Services, c.DestinationPath);
            var compare = new Button { Content = OperationDialogsMsg.CompareContent };
            compare.Click += async (_, _) =>
            {
                if (!dialogOpen || comparison is not null) return;
                var request = CancellationTokenSource.CreateLinkedTokenSource(job.Token);
                comparison = request;
                compare.IsEnabled = false;
                compareResult.Text = CompareMsg.Comparing;
                try
                {
                    var result = await Task.Run(() => CompareFiles(c.SourcePath, c.DestinationPath, request.Token), request.Token);
                    if (dialogOpen && !request.IsCancellationRequested)
                        compareResult.Text = result;
                }
                catch (OperationCanceledException) when (request.IsCancellationRequested)
                {
                    if (dialogOpen) compareResult.Text = OperationDialogsMsg.ComparisonStopped;
                }
                finally
                {
                    comparison = null;
                    request.Dispose();
                    if (dialogOpen) compare.IsEnabled = true;
                }
            };
            tools.Children.Add(viewIn);
            tools.Children.Add(viewEx);
            tools.Children.Add(compare);
        }
        body.Children.Add(tools);
        body.Children.Add(compareResult);
        var applyAll = new CheckBox { Content = OperationDialogsMsg.SameForOtherConflicts };
        if (!rename) body.Children.Add(applyAll);

        var buttons = new List<DialogButton>();
        if (c.CanReplace)
        {
            buttons.Add(new DialogButton(OperationDialogsMsg.ReplaceItem, DecisionAction.Replace, IsDanger: true));
            if (!rename) buttons.Add(new DialogButton(OperationDialogsMsg.ReplaceItemIfNewer, DecisionAction.ReplaceIfNewer, IsDanger: true));
        }
        // Plan §11.8, as for confirmations: the choice focused first also speaks what conflicts, which a screen reader
        // otherwise reads only when the user explores the dialog (Orca heard "Skip button" alone; RC rehearsal,
        // 18 December 2026).
        static LocalizedText Side(FileSystemItemInfo item, ConflictSide side) => item.IsDirectory
            ? OperationDialogsMsg.SpokenFolderText(side, FormatTime(item.ModifiedUtc)) : OperationDialogsMsg.SpokenFileText(side, item.Size, FormatTime(item.ModifiedUtc));
        var spoken = Fmt.Sentences(exists, Side(c.Incoming, c.IncomingIsNewer ? ConflictSide.IncomingNewer : ConflictSide.Incoming),
            Side(c.Existing, existingNewer ? ConflictSide.ExistingNewer : ConflictSide.Existing), mismatch, sameItem);
        buttons.Add(new DialogButton(OperationDialogsMsg.Skip, DecisionAction.Skip, IsDefault: true) { HelpText = spoken });
        if (!rename) buttons.Add(new DialogButton(OperationDialogsMsg.KeepBoth, DecisionAction.KeepBothRenameIncoming));
        if (c.SuggestedExistingName is not null && !c.TypeMismatch)
            buttons.Add(new DialogButton(OperationDialogsMsg.RenameExisting, DecisionAction.KeepBothRenameExisting));
        buttons.Add(new DialogButton(OperationDialogsMsg.CancelOperation, DecisionAction.CancelJob, IsCancel: true));
        DispatcherTimer? macConflictWarningTimer = null;
        try
        {
            var pending = vm.Dialogs.ShowCustomAsync(c.Title, body, buttons, closer: closer);
            if (remoteReplacementWarning is { } warning)
            {
                if (OperatingSystem.IsMacOS())
                {
                    macConflictWarningTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
                    macConflictWarningTimer.Tick += (_, _) =>
                    {
                        macConflictWarningTimer.Stop();
                        if (dialogOpen && warning.IsEffectivelyVisible) LiveRegions.Repeat(warning);
                    };
                    macConflictWarningTimer.Start();
                }
                else
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (dialogOpen) LiveRegions.Repeat(warning);
                    }, DispatcherPriority.Background);
            }
            var r = await pending;
            return r is DecisionAction a ? new Decision(a, applyAll.IsChecked == true) : new Decision(DecisionAction.CancelJob);
        }
        finally
        {
            dialogOpen = false;
            macConflictWarningTimer?.Stop();
            comparison?.Cancel();
            // The worker owns disposal, after its synchronous read has returned.
        }
    }

    private static async Task<Decision> ErrorAsync(MainViewModel vm, Job job, ErrorRequest e, DialogCloser closer)
    {
        var body = new StackPanel { Spacing = 6 };
        body.Children.Add(Muted(job.Title));
        body.Children.Add(Text(e.Message));
        if (e.Path.Length > 0) body.Children.Add(Muted(e.Path));
        var applyAll = new CheckBox { Content = OperationDialogsMsg.SkipSimilar };
        body.Children.Add(applyAll);
        bool isAuth = e.ErrorClass == ErrorClass.Access.Token() && PathUtil.IsUncPath(e.Path);
        bool canDeferAdministrator = vm.CanDeferAdministratorFileRetry(job, e);
        if (canDeferAdministrator)
            body.Children.Add(Muted(OperationDialogsMsg.OneReviewAtEnd));
        else if (e.ErrorClass == ErrorClass.Access.Token() && !isAuth && vm.CanRequestAdministratorTask && job.Kind != JobKind.Recycle &&
            !AdministratorFileRetry.IsSupportedKind(job.Kind) &&
            Platform.Windows.Elevation.ElevationBroker.Locate(vm.Services.Paths.IsPortable, out _) is not null)
            body.Children.Add(Muted(OperationDialogsMsg.RetryAsAdministratorLater()));
        var buttons = new List<DialogButton>
        {
            new(OperationDialogsMsg.Retry, DecisionAction.Retry, IsDefault: true),
            new(OperationDialogsMsg.Skip, DecisionAction.Skip),
            new(OperationDialogsMsg.CancelOperation, DecisionAction.CancelJob, IsCancel: true),
        };
        if (canDeferAdministrator) buttons.Insert(1, new DialogButton(OperationDialogsMsg.ReviewDeniedItems, "administrator"));
        if (isAuth) buttons.Insert(0, new DialogButton(OperationDialogsMsg.SignIn, "signin"));
        while (true)
        {
            if (job.Token.IsCancellationRequested) return new Decision(DecisionAction.CancelJob);
            var r = await vm.Dialogs.ShowCustomAsync(e.Title, body, buttons, closer: closer);
            if (r as string == "administrator")
            {
                vm.DeferAdministratorFileRetry(job);
                return new Decision(DecisionAction.Skip, ApplyToAll: true);
            }
            if (r as string == "signin")
            {
                await vm.SignInToServerAsync(PathUtil.GetUncServer(e.Path)!);
                continue;
            }
            if (r is DecisionAction a) return new Decision(a, applyAll.IsChecked == true && a == DecisionAction.Skip);
            return new Decision(DecisionAction.CancelJob);
        }
    }

    private static async Task<Decision> ConfirmAsync(MainViewModel vm, Job job, ConfirmRequest c, DialogCloser closer)
    {
        var body = new StackPanel { Spacing = 6, MinWidth = 480 };
        body.Children.Add(Muted(job.Title));
        body.Children.Add(Text(c.Message));
        var applyAll = new CheckBox { Content = OperationDialogsMsg.SameForSimilarItems };
        if (c.OffersApplyToAll) body.Children.Add(applyAll);
        var initial = c.Actions.Contains(c.InitialAction) ? c.InitialAction : DecisionAction.CancelJob;
        // Plan §11.8: the choice focused first also speaks the counts and the first example, which a screen reader
        // otherwise reads only when the user explores the dialog (it reads the focused button, not the message).
        string spoken = OverlayDialogService.SpokenMessage(c.Spoken ?? c.Message);
        var buttons = c.Actions.Select(a => new DialogButton(a switch
        {
            DecisionAction.Proceed => c.ProceedLabel ?? OperationDialogsMsg.DeleteAnyway,
            DecisionAction.KeepSource => OperationDialogsMsg.CopyKeepOriginal,
            DecisionAction.Skip => OperationDialogsMsg.Skip,
            DecisionAction.FollowLink => OperationDialogsMsg.CopyTargetContent,
            DecisionAction.CreateJunction => OperationDialogsMsg.CreateJunction,
            DecisionAction.Replace => OperationDialogsMsg.ReplaceItem,
            DecisionAction.ReplaceIfNewer => OperationDialogsMsg.ReplaceItemIfNewer,
            DecisionAction.KeepBothRenameIncoming => OperationDialogsMsg.KeepBoth,
            DecisionAction.KeepBothRenameExisting => OperationDialogsMsg.RenameExisting,
            DecisionAction.Retry => OperationDialogsMsg.Retry,
            DecisionAction.BackUpEfsKey => OperationDialogsMsg.BackUpEfsKey,
            DecisionAction.DeclareEfsRecovery => OperationDialogsMsg.UseExistingRecovery,
            DecisionAction.AccessEfsKey => OperationDialogsMsg.AccessEfsKey,
            _ => OperationDialogsMsg.CancelOperation,
        }, a, IsDefault: a == initial, IsCancel: a == DecisionAction.CancelJob, IsDanger: a == DecisionAction.Proceed)
        { HelpText = a == initial && spoken.Length > 0 ? spoken : null }).ToList();
        var r = await vm.Dialogs.ShowCustomAsync(c.Title, body, buttons, closer: closer);
        return r is DecisionAction act ? new Decision(act, applyAll.IsChecked == true) : new Decision(DecisionAction.CancelJob);
    }


    /// <summary>Whether an operation's title names this folder whole, so that “there” says which folder is meant.</summary>
    private static bool Names(LocalizedText title, string folder)
    {
        string wanted = Path.TrimEndingDirectorySeparator(folder);
        return wanted.Length > 0 && title.ToSegments().Any(part => part.Kind == SegmentKind.Path &&
            string.Equals(Path.TrimEndingDirectorySeparator(part.Text), wanted, StringComparison.OrdinalIgnoreCase));
    }

    private static LocalizedText FormatTime(DateTime utc) => utc <= DateTime.MinValue.AddDays(1) ? OperationDialogsMsg.UnknownTimeText
        : LocalizedText.Of(MessageArg.DateAndTime(DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime(), DateStyle.ColumnSeconds));

    /// <summary>The attributes that matter for a replacement, as a list; empty when there is none.</summary>
    private static LocalizedText Attr(FileAttributes a) => Fmt.List(new[]
    {
        (a & FileAttributes.ReadOnly) != 0 ? OperationDialogsMsg.ReadOnlyAttributeText : null,
        (a & FileAttributes.Hidden) != 0 ? OperationDialogsMsg.HiddenAttributeText : null,
        (a & FileAttributes.System) != 0 ? OperationDialogsMsg.SystemAttributeText : null,
        (a & FileAttributes.ReparsePoint) != 0 ? OperationDialogsMsg.LinkAttributeText : null,
    }.OfType<LocalizedText>(), ListKind.Plain);

    private static LocalizedText CompareFiles(string a, string b, CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            var fa = new FileInfo(a);
            var fb = new FileInfo(b);
            if (fa.Length != fb.Length) return OperationDialogsMsg.DifferentSizesText(fa.Length, fb.Length);
            var ha = PortableFileOperations.HashFile(a, HashAlgorithmName.SHA256, ct);
            ct.ThrowIfCancellationRequested();
            var hb = PortableFileOperations.HashFile(b, HashAlgorithmName.SHA256, ct);
            ct.ThrowIfCancellationRequested();
            return ha.AsSpan().SequenceEqual(hb) ? OperationDialogsMsg.IdenticalContentText : OperationDialogsMsg.DifferentContentText;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return OperationDialogsMsg.CouldNotCompareText(ErrorText.Describe(ex));
        }
    }

    // ---- Checksums ----------------------------------------------------------------------------------------

    public static async Task ShowChecksumsAsync(MainViewModel vm, IReadOnlyList<string> files, string? initialKind = null, string? initialExpected = null)
    {
        ChecksumKind[] kinds = [ChecksumKind.Sha256, ChecksumKind.Sha512, ChecksumKind.Sha384, ChecksumKind.Sha1, ChecksumKind.Md5, ChecksumKind.Crc32];
        int initialIndex = Enum.TryParse<ChecksumKind>(initialKind, out var requested) ? Array.IndexOf(kinds, requested) : 0;
        var algorithm = new ComboBox
        {
            ItemsSource = kinds.Select(kind => Checksums.IsCompatibilityOnly(kind) ? OperationDialogsMsg.CompatibilityAlgorithm(Checksums.Name(kind)) : Checksums.Name(kind)).ToArray(),
            SelectedIndex = Math.Max(0, initialIndex),
        };
        Avalonia.Automation.AutomationProperties.SetName(algorithm, OperationDialogsMsg.AlgorithmName);
        // One line for one file (and room for a scroll bar under a long SHA-512 line); more for more.
        // l10n: technical (names of font families)
        var output = new TextBox { IsReadOnly = true, AcceptsReturn = true, FontFamily = new FontFamily("Cascadia Mono,Consolas,Menlo,monospace"), MinHeight = files.Count == 1 ? 56 : 160, MaxHeight = 360, TextWrapping = TextWrapping.NoWrap };
        Avalonia.Automation.AutomationProperties.SetName(output, OperationDialogsMsg.ChecksumsName);
        var progress = new ProgressBar { Minimum = 0, Maximum = 100, IsVisible = false };
        var save = new Button { Content = OperationDialogsMsg.SaveManifest, IsEnabled = false };
        // The value a download page gives, pasted: compared with what the file has (the algorithm follows from its length).
        var expected = new TextBox { PlaceholderText = OperationDialogsMsg.PasteChecksum, Text = initialExpected };
        Avalonia.Automation.AutomationProperties.SetName(expected, OperationDialogsMsg.CompareWithName);
        var verdict = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var body = new StackPanel { Spacing = 6 };
        body.Children.Add(Muted(OperationDialogsMsg.ChecksumsPurpose));
        body.Children.Add(algorithm);
        body.Children.Add(progress);
        body.Children.Add(output);
        body.Children.Add(expected);
        body.Children.Add(verdict);
        body.Children.Add(save);
        var retry = new Button { Content = OperationDialogsMsg.ChecksumDenied, IsVisible = false };
        body.Children.Add(retry);
        var denied = new List<string>();
        var closer = new DialogCloser();
        retry.Click += (_, _) => closer.Close("administrator");
        var results = new List<(string Path, string Hash)>();
        var computedKind = ChecksumKind.Sha256;
        bool computing = false, dialogOpen = true, computationStarted = false;
        CancellationTokenSource? cts = null;
        void Compare()
        {
            string text = expected.Text ?? "";
            verdict.IsVisible = text.Trim().Length > 0;
            if (!verdict.IsVisible) return;
            verdict.Classes.Set("success", false);
            verdict.Classes.Set("error", false);
            if (Checksums.ParseExpected(text) is not { } wanted)
            {
                verdict.Text = OperationDialogsMsg.NotAChecksum;
                return;
            }
            string name = Checksums.Name(wanted.Kind);
            if (computing || computedKind != wanted.Kind || results.Count < files.Count)
            {
                verdict.Text = OperationDialogsMsg.PastedValueWaits(name);
                return;
            }
            var same = results.Where(r => string.Equals(r.Hash, wanted.Hex, StringComparison.OrdinalIgnoreCase)).ToList();
            if (same.Count > 0)
            {
                verdict.Classes.Set("success", true);
                verdict.Text = Fmt.Sentences(files.Count == 1 ? OperationDialogsMsg.PastedValueMatchesText(name)
                        : OperationDialogsMsg.PastedValueMatchesFilesText(Fmt.ListOfNames(same.Select(s => Path.GetFileName(s.Path)), ListKind.Plain)),
                    Checksums.IsCompatibilityOnly(wanted.Kind) ? OperationDialogsMsg.IntactNotAuthenticText(name) : null);
            }
            else
            {
                verdict.Classes.Set("error", true);
                verdict.Text = files.Count == 1 ? OperationDialogsMsg.PastedValueDiffers(name) : OperationDialogsMsg.PastedValueMatchesNone(files.Count);
            }
        }
        async Task Compute()
        {
            if (!dialogOpen) return;
            computationStarted = true;
            cts?.Cancel();
            var demand = new CancellationTokenSource();
            cts = demand;
            var token = demand.Token;
            bool Current() => dialogOpen && ReferenceEquals(cts, demand) && !token.IsCancellationRequested;
            save.IsEnabled = false;
            retry.IsVisible = false;
            denied.Clear();
            results.Clear();
            progress.IsVisible = true;
            output.Text = string.Empty;
            computing = true;
            Compare();
            var kind = kinds[Math.Max(0, algorithm.SelectedIndex)];
            long total = 0, done = 0;
            var lines = new List<string>();
            try
            {
                total = await Task.Run(() => files.Sum(f =>
                {
                    try { return new FileInfo(f).Length; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
                }), token);
                foreach (var f in files)
                {
                    try
                    {
                        var hash = await Task.Run(() =>
                        {
                            var before = Core.Verification.VerificationService.Stamp(f);
                            string value = Checksums.Compute(f, kind, token, n =>
                            {
                                long now = Interlocked.Add(ref done, n);
                                Dispatcher.UIThread.Post(() => { if (Current()) progress.Value = total > 0 ? 100.0 * now / total : 0; });
                            });
                            token.ThrowIfCancellationRequested();
                            if (before is { } stamp) Core.Verification.VerificationService.Current?.Remember(f, stamp, new Dictionary<ChecksumKind, string> { [kind] = value });
                            return value;
                        }, token);
                        if (!Current()) return;
                        results.Add((f, hash));
                        lines.Add($"{hash}  {Path.GetFileName(f)}");
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        if (!Current()) return;
                        lines.Add(Fmt.LabelValue(DialogText.WholeName(Path.GetFileName(f)), ErrorText.Describe(ex)));
                        if (vm.CanRequestAdministratorTask && ErrorText.Classify(ex) == ErrorClass.Access &&
                            AdministratorWindow.LocalVolume(f) is not null) denied.Add(f);
                    }
                    output.Text = string.Join(Environment.NewLine, lines);
                }
                computedKind = kind;
                save.IsEnabled = results.Count > 0;
                retry.IsVisible = denied.Count != 0;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (Current())
                {
                    lines.Add(OperationDialogsMsg.ChecksumsStopped(ErrorText.Describe(ex)));
                    output.Text = string.Join(Environment.NewLine, lines);
                }
            }
            finally
            {
                if (Current())
                {
                    computing = false;
                    progress.IsVisible = false;
                    Compare();
                }
                if (ReferenceEquals(cts, demand)) cts = null;
                demand.Dispose();
            }
        }
        save.Click += async (_, _) => await SaveManifestAsync(vm, computedKind, results.ToList());
        algorithm.SelectionChanged += async (_, _) => await Compute();
        expected.TextChanged += (_, _) =>
        {
            // A pasted value of another length picks its algorithm (and computes it); the same one compares at once.
            if (Checksums.ParseExpected(expected.Text) is { } wanted && Array.IndexOf(kinds, wanted.Kind) is var index and >= 0 && index != algorithm.SelectedIndex)
                algorithm.SelectedIndex = index;
            else Compare();
        };
        // A checksum on the clipboard is most likely the one to compare with: it is filled in (and picks the algorithm).
        if (initialExpected is null && vm.View.TopLevel?.Clipboard is { } clipboard)
        {
            try
            {
                string? copied = await Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(clipboard);
                if (copied is { Length: < 400 } && Checksums.ParseExpected(copied) is not null) expected.Text = copied.Trim();
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        }
        if (!computationStarted) _ = Compute(); // unless a pasted value of another length started it
        object? r;
        try
        {
            r = await vm.Dialogs.ShowCustomAsync(OperationDialogsMsg.ChecksumsTitle(files.Count), body,
                [new DialogButton(DialogContractsMsg.Copy, "copy"), new DialogButton(DialogContractsMsg.Close, "close", IsDefault: true, IsCancel: true)], closer: closer);
        }
        finally
        {
            dialogOpen = false;
            cts?.Cancel();
        }
        if (r as string == "copy" && output.Text is { Length: > 0 } text) vm.CopyTextToClipboard(text);
        if (r is "administrator" && denied.Count > 0)
            await vm.RequestAdministratorTaskAsync(new(AdministratorTaskKind.Checksums)
            {
                Paths = denied.ToArray(), Detail = computedKind.ToString(), Context = expected.Text,
            }, OperationDialogsMsg.ChecksumsAsAdministrator, OperationDialogsMsg.ChecksumsAsAdministratorPurposeText);
    }

    /// <summary>
    /// Writes a manifest that other tools read too (GNU "hash  name", SFV for CRC-32), next to the files or in their
    /// common folder with relative names. Linux requires a free name; other hosts ask before replacement.
    /// </summary>
    private static async Task SaveManifestAsync(MainViewModel vm, ChecksumKind kind, IReadOnlyList<(string Path, string Hash)> results)
    {
        string root = Path.GetDirectoryName(results[0].Path)!;
        foreach (var (path, _) in results)
        {
            while (!PathUtil.IsSameOrUnder(path, root)) root = Path.GetDirectoryName(root) ?? root;
        }
        string suggested = results.Count == 1 ? Path.GetFileName(results[0].Path) + Checksums.Extension(kind)
            : (Path.GetFileName(root.TrimEnd('\\', '/')) is { Length: > 0 } folder ? folder : OperationDialogsMsg.ManifestName) + Checksums.Extension(kind);
        var answer = await vm.Dialogs.PromptAsync(new PromptOptions(OperationDialogsMsg.SaveManifestTitle, OperationDialogsMsg.ManifestNameIn(PathValue.Local(root)))
        {
            Text = suggested,
            Validate = t => PathUtil.ValidateNewName(t.Trim()),
        });
        if (answer is null) return;
        string target = Path.Combine(root, answer.Text.Trim());
        var lines = results.Select(r => Checksums.ManifestLine(kind, r.Hash, Path.GetRelativePath(root, r.Path)));
        // l10n: technical (a comment line inside the SFV file)
        if (kind == ChecksumKind.Crc32) lines = lines.Prepend("; Generated by FileCat");
        string content = string.Join("\n", lines) + "\n";
        try
        {
            bool replace = File.Exists(target);
            if (replace && !OperatingSystem.IsLinux() && !await vm.Dialogs.ConfirmAsync(OperationDialogsMsg.ReplaceManifestTitle,
                OperationDialogsMsg.ReplaceManifestQuestion(Path.GetFileName(target)), ArchivesMsg.Replace, danger: true)) return;
            await SaveManifestContentAsync(target, content, vm.Services.Jobs, replace);
            vm.Notify(OperationDialogsMsg.ManifestSavedText(results.Count, Path.GetFileName(target)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            vm.Notify(OperationDialogsMsg.ManifestNotSavedText(ErrorText.Describe(ex)), true);
        }
    }

    internal static async Task SaveManifestContentAsync(string target, string content, JobManager jobs, bool replaceApproved,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        using var owner = jobs.BeginDirectMutation();
        owner?.Verify();
        if (OperatingSystem.IsLinux())
        {
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(content);
            await Task.Run(() => LinuxReviewedTextOutput.SaveNewBytes(Path.GetFullPath(target), bytes,
                () => owner?.Verify(), () => { }, cancellation), cancellation);
        }
        else if (OperatingSystem.IsWindows())
            await Task.Run(() => FileCat.Platform.Windows.WindowsMetadataReportOutput.Save(target, content,
                () => owner?.Verify(), cancellation, beforeCommit: () => owner?.Verify(),
                includeBom: false, atomicOutput: true, allowReplace: replaceApproved), cancellation);
        else if (replaceApproved)
            await File.WriteAllTextAsync(target, content, new System.Text.UTF8Encoding(false), cancellation);
        else
        {
            await using var stream = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await using var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false));
            await writer.WriteAsync(content.AsMemory(), cancellation);
        }
        owner?.Verify();
    }
}
