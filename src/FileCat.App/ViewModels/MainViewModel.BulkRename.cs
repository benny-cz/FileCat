using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.Controls;
using FileCat.App.Views;
using FileCat.Core.Jobs;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Operations;
using FileCat.Core.Resources;
using FileCat.Core.Threading;

namespace FileCat.App.ViewModels;

/// <summary>
/// Bulk rename (Ctrl+M, Total Commander's Multi-Rename Tool; plan §23.3, OPS-007): rules are previewed live for every
/// item, the plan runs only without problems, and Undo renames everything back (guarded by identity).
/// </summary>
public sealed partial class MainViewModel
{
    private const int MaxBulkRename = 50_000;
    private const int MaxEditedName = 4096;
    internal Func<string, bool> BulkRenameTargetExists { get; set; } = static path => File.Exists(path) || Directory.Exists(path);
    internal Action<string>? BulkRenameEditorLauncher { get; set; }

    private async Task BulkRenameAsync()
    {
        var sel = BulkRenameSelection();
        if (sel is null) return;
        using var capturedSelection = sel.Value.Items as IDisposable;
        if (sel.Value.Items.Count > MaxBulkRename) { Notify(BulkRenameMsg.AtMostText(MaxBulkRename), true); return; }
        var sourceTab = sel.Value.Tab;
        var sourceLocation = sourceTab.Location;
        var allItems = sel.Value.Items.ToList();
        var visibleSelection = sourceTab.Listing.GetSelection(includeHiddenMarks: false);
        using var capturedVisibleSelection = visibleSelection as IDisposable;
        var visibleItems = visibleSelection.ToList();
        var items = sel.Value.HiddenMarked > 0 ? visibleItems : allItems;
        if (allItems.Any(i => i.FileSystemPath is null))
        {
            Notify(BulkRenameMsg.OnlyOnDiskText(), true);
            return;
        }
        // Both scopes are captured before a dialog/editor can yield. Persistent Commander marks remain untouched.
        var hidden = new CheckBox
        {
            Content = BulkRenameMsg.IncludeHidden(sel.Value.HiddenMarked),
            IsChecked = false,
            IsVisible = sel.Value.HiddenMarked > 0,
        };
        var scopeNotice = new TextBlock
        {
            Text = BulkRenameMsg.HiddenNotice(sel.Value.HiddenMarked),
            TextWrapping = TextWrapping.Wrap, MaxWidth = 720, IsVisible = sel.Value.HiddenMarked > 0,
            Classes = { "warning" },
        };
        static TextBox Box([Technical] string text, string name, double width = 200)
        {
            var box = new TextBox { Text = text, MinWidth = width };
            Avalonia.Automation.AutomationProperties.SetName(box, name);
            return box;
        }
        var nameMask = Box("[N]", BulkRenameMsg.NameMask, 260);
        var extMask = Box("[E]", BulkRenameMsg.ExtensionMask, 120);
        var search = Box("", BulkRenameMsg.SearchForName);
        var replace = Box("", BulkRenameMsg.ReplaceWithName);
        var regex = new CheckBox { Content = BulkRenameMsg.RegularExpression, VerticalAlignment = VerticalAlignment.Center };
        var matchCase = new CheckBox { Content = BulkRenameMsg.MatchCase, VerticalAlignment = VerticalAlignment.Center };
        var caseBox = new ComboBox { ItemsSource = new[]
        {
            BulkRenameMsg.CaseUnchanged, BulkRenameMsg.CaseLower, BulkRenameMsg.CaseUpper, BulkRenameMsg.CaseFirst, BulkRenameMsg.CaseTitle,
        }, SelectedIndex = 0, MinWidth = 160 };
        Avalonia.Automation.AutomationProperties.SetName(caseBox, BulkRenameMsg.LetterCase);
        var counterStart = Box("1", BulkRenameMsg.CounterStart, 60);
        var counterStep = Box("1", BulkRenameMsg.CounterStep, 50);
        var counterDigits = Box("1", BulkRenameMsg.CounterDigits, 40);
        var counterStartError = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var counterStepError = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var counterDigitsError = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        AutomationProperties.SetAutomationId(counterStartError, "Counter start validation");
        AutomationProperties.SetAutomationId(counterStepError, "Counter step validation");
        AutomationProperties.SetAutomationId(counterDigitsError, "Counter digits validation");
        AutomationProperties.SetLiveSetting(counterStartError, AutomationLiveSetting.Assertive);
        AutomationProperties.SetLiveSetting(counterStepError, AutomationLiveSetting.Assertive);
        AutomationProperties.SetLiveSetting(counterDigitsError, AutomationLiveSetting.Assertive);
        AutomationProperties.SetHelpText(counterStep, BulkRenameMsg.StepHelp);
        var preview = new BulkRenameReview();
        var summary = new TextBlock { HorizontalAlignment = HorizontalAlignment.Left, TextWrapping = TextWrapping.Wrap, MaxWidth = 720 };
        AutomationProperties.SetAutomationId(summary, "Bulk rename validation status");
        AutomationProperties.SetLiveSetting(summary, AutomationLiveSetting.Polite);
        var editorButton = new Button { Content = BulkRenameMsg.EditNames };
        var administratorButton = new Button
        {
            Content = BulkRenameMsg.AsAdministrator,
            ContentTemplate = DialogLayout.WrappingText,
            IsVisible = CanRequestAdministratorTask,
            IsEnabled = false,
        };
        var closer = new DialogCloser();
        IReadOnlyList<string>? explicitNames = null;
        IReadOnlyList<RenamePreview> rows = [];
        RenameRules? plannedFor = null;
        int scopeRevision = 0, plannedScope = -1;
        bool dialogOpen = true;
        int generation = 0;
        bool requested = false;
        Task? previewWork = null;
        CancellationTokenSource? previewCancellation = null;

        RenameRules? Rules()
        {
            if (!long.TryParse(counterStart.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long start) ||
                !long.TryParse(counterStep.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long step) ||
                !int.TryParse(counterDigits.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int digits) ||
                digits is < 1 or > 12) return null;
            return new RenameRules(nameMask.Text ?? "", extMask.Text ?? "", search.Text ?? "", replace.Text ?? "", regex.IsChecked == true,
                matchCase.IsChecked == true, (RenameCase)Math.Max(0, caseBox.SelectedIndex), start, step, digits);
        }

        (LocalizedText? Message, bool Error) ValidateCounters()
        {
            static LocalizedText? Whole(TextBox box, LocalizedText missing, LocalizedText wrong) => string.IsNullOrWhiteSpace(box.Text) ? missing
                : long.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _) ? null : wrong;
            var start = Whole(counterStart, BulkRenameMsg.EnterStartText, BulkRenameMsg.StartWholeText);
            var step = Whole(counterStep, BulkRenameMsg.EnterStepText, BulkRenameMsg.StepWholeText);
            var digits = string.IsNullOrWhiteSpace(counterDigits.Text) ? BulkRenameMsg.EnterDigitsText
                : !int.TryParse(counterDigits.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int d) || d is < 1 or > 12
                    ? BulkRenameMsg.DigitsWholeText : null;
            static void Present(TextBox box, TextBlock label, LocalizedText? message, LocalizedText help)
            {
                label.Text = message?.ToString();
                label.IsVisible = message is not null;
                label.Classes.Set("error", message is not null && !string.IsNullOrWhiteSpace(box.Text));
                label.Classes.Set("muted", message is not null && string.IsNullOrWhiteSpace(box.Text));
                AutomationProperties.SetHelpText(box, Fmt.Sentences(message, help));
            }
            Present(counterStart, counterStartError, start, BulkRenameMsg.StartHintText);
            Present(counterStep, counterStepError, step, BulkRenameMsg.StepHintText);
            Present(counterDigits, counterDigitsError, digits, BulkRenameMsg.DigitsHintText);
            var first = start ?? step ?? digits;
            bool error = (start is not null && !string.IsNullOrWhiteSpace(counterStart.Text)) ||
                (step is not null && !string.IsNullOrWhiteSpace(counterStep.Text)) ||
                (digits is not null && !string.IsNullOrWhiteSpace(counterDigits.Text));
            return (first, error);
        }

        async Task<IReadOnlyList<RenamePreview>> ComputeRowsAsync(IReadOnlyList<ItemRef> snapshot, RenameRules rules,
            IReadOnlyList<string>? names, CancellationToken cancellationToken)
        {
            // Rule expansion and duplicate-name checks are pure CPU work. Each target device performs its own
            // existence checks on a bounded worker; cancellation retires queued work and late results.
            var prepared = await Task.Run(() => BulkRenamePlanner.Prepare(snapshot, rules, names, cancellationToken), cancellationToken);
            var groups = await Task.Run(() => prepared.Candidates
                .GroupBy(candidate => PathUtil.GetDeviceKey(candidate.TargetPath))
                .Select(group => (Device: group.Key, Candidates: group.ToArray())).ToArray(), cancellationToken);
            var occupied = new HashSet<int>();
            foreach (var group in groups)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var found = await Services.Io.Run(group.Device, IoPriority.Interactive, ct =>
                {
                    var hits = new List<int>();
                    foreach (var candidate in group.Candidates)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (BulkRenameTargetExists(candidate.TargetPath)) hits.Add(candidate.Index);
                    }
                    return hits;
                }, cancellationToken);
                occupied.UnionWith(found);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return await Task.Run(() => prepared.WithExistingTargets(occupied), cancellationToken);
        }

        void Invalidate()
        {
            generation++;
            previewCancellation?.Cancel();
            requested = false;
            plannedFor = null;
            plannedScope = -1;
            rows = [];
            preview.SetRows(rows);
            editorButton.IsEnabled = false;
            administratorButton.IsEnabled = false;
            var validation = ValidateCounters();
            summary.Text = validation.Message?.ToString() ?? BulkRenameMsg.Checking;
            summary.Classes.Set("error", validation.Error);
        }

        void RequestPreview()
        {
            if (!dialogOpen || Rules() is null) return;
            requested = true;
            if (previewWork is null || previewWork.IsCompleted) previewWork = RefreshPendingAsync();
        }

        async Task RefreshPendingAsync()
        {
            while (dialogOpen && requested && !Services.Io.IsStopped)
            {
                requested = false;
                await RefreshAsync();
            }
        }

        async Task RefreshAsync()
        {
            int mine = generation;
            int scope = scopeRevision;
            var rules = Rules();
            if (rules is null) return;
            var snapshot = items.ToArray();
            var names = explicitNames?.ToArray();
            using var cancellation = new CancellationTokenSource();
            previewCancellation = cancellation;
            IReadOnlyList<RenamePreview> result;
            try { result = await ComputeRowsAsync(snapshot, rules, names, cancellation.Token); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (dialogOpen && mine == generation)
                {
                    summary.Text = BulkRenameMsg.CannotCheck(ErrorText.ForPeople(ex));
                    summary.Classes.Set("error", true);
                }
                return;
            }
            finally { if (ReferenceEquals(previewCancellation, cancellation)) previewCancellation = null; }
            if (!dialogOpen || mine != generation || scope != scopeRevision || Services.Io.IsStopped) return;
            rows = result;
            plannedFor = rules;
            plannedScope = scope;
            editorButton.IsEnabled = rows.Count > 0;
            administratorButton.IsEnabled = CanRename();
            int changing = rows.Count(r => r.Changes), problems = rows.Count(r => r.Problem is not null);
            summary.Text = Fmt.Parts(BulkRenameMsg.ChangingText(changing, rows.Count), problems > 0 ? BulkRenameMsg.ProblemsBlockText(problems) : null,
                sel.Value.HiddenMarked == 0 ? null : hidden.IsChecked == true
                    ? BulkRenameMsg.IncludesHiddenText(sel.Value.HiddenMarked) : BulkRenameMsg.HiddenExcludedText(sel.Value.HiddenMarked),
                names is not null ? BulkRenameMsg.NamesFromEditorText : null);
            summary.Classes.Set("error", problems > 0);
            // The selected full-path mapping is the decision the user must
            // review. Publish its live region after the summary so VoiceOver
            // does not replace that mapping with only the aggregate count.
            preview.SetRows(rows);
        }
        var debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        debounce.Tick += (_, _) => { debounce.Stop(); RequestPreview(); };
        hidden.IsCheckedChanged += (_, _) =>
        {
            if (!dialogOpen) return;
            scopeRevision++;
            items = hidden.IsChecked == true ? allItems : visibleItems;
            explicitNames = null;
            debounce.Stop();
            Invalidate();
            RequestPreview();
        };
        void RulesChanged()
        {
            if (!dialogOpen) return;
            explicitNames = null;
            Invalidate();
            debounce.Stop();
            debounce.Start();
        }
        foreach (var box in new[] { nameMask, extMask, search, replace, counterStart, counterStep, counterDigits }) box.TextChanged += (_, _) => RulesChanged();
        regex.IsCheckedChanged += (_, _) => RulesChanged();
        matchCase.IsCheckedChanged += (_, _) => RulesChanged();
        caseBox.SelectionChanged += (_, _) => RulesChanged();
        editorButton.Click += async (_, _) =>
        {
            int editedScope = scopeRevision;
            int editedGeneration = generation;
            if (await EditNamesInEditorAsync(rows) is { } names)
            {
                if (!dialogOpen) return;
                if (editedScope != scopeRevision || editedGeneration != generation)
                {
                    Notify(BulkRenameMsg.ScopeChangedText, true);
                    return;
                }
                explicitNames = names;
                Invalidate();
                RequestPreview();
            }
        };

        static Control Field(string label, Control input) => new StackPanel
        {
            Spacing = 2,
            Children = { new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }, input },
        };
        static Control CounterField(string label, TextBox input, TextBlock error) => new StackPanel
        {
            Spacing = 2,
            Children = { new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }, input, error },
        };
        var searchOptions = new Expander
        {
            Header = BulkRenameMsg.Options,
            Content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    DialogLayout.Actions(CounterField(BulkRenameMsg.CounterFrom, counterStart, counterStartError),
                        CounterField(BulkRenameMsg.StepLabel, counterStep, counterStepError),
                        CounterField(BulkRenameMsg.DigitsLabel, counterDigits, counterDigitsError)),
                    DialogLayout.Actions(Field(BulkRenameMsg.SearchLabel, search), Field(BulkRenameMsg.ReplaceLabel, replace)),
                    DialogLayout.Actions(regex, matchCase, Field(BulkRenameMsg.CaseLabel, caseBox)),
                },
            },
        };
        AutomationProperties.SetName(searchOptions, BulkRenameMsg.Options);
        var body = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                scopeNotice,
                hidden,
                DialogLayout.Actions(Field(BulkRenameMsg.NameLabel, nameMask), Field(BulkRenameMsg.ExtensionLabel, extMask)),
                new TextBlock
                {
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Classes = { "muted", "small" }, TextWrapping = TextWrapping.Wrap, MaxWidth = 720,
                    Text = BulkRenameMsg.MaskHelp,
                },
                searchOptions,
                // Keep the alternate naming action in view before the large preview.
                // A review with hundreds of rows should not bury it below the list.
                DialogLayout.Actions(editorButton, administratorButton),
                preview,
                summary,
            },
        };
        var pinnedReview = preview.DetachNavigationForDialog();
        Invalidate();
        RequestPreview();
        bool CanRename() => plannedFor is not null && plannedScope == scopeRevision && plannedFor == Rules() &&
            rows.All(r => r.Problem is null) && rows.Any(r => r.Changes);
        administratorButton.Click += (_, _) => { if (CanRename()) closer.Close("administrator"); };
        var answer = await Dialogs.ShowCustomAsync(BulkRenameMsg.Title, body,
            [new(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new(DialogContractsMsg.Rename, "rename", IsDefault: true)],
            nameMask, CanRename, closer: closer, resizable: true, pinnedReview: pinnedReview,
            behavior: new DialogBehavior { SizeKey = "bulk-rename" });
        dialogOpen = false;
        generation++;
        previewCancellation?.Cancel();
        debounce.Stop();
        if (previewWork is not null) await previewWork;
        if (answer is "administrator" && CanRename())
        {
            var changes = rows.Where(row => row.Changes).ToArray();
            await RequestAdministratorTaskAsync(new(AdministratorTaskKind.Rename)
            {
                Paths = changes.Select(row => row.Item.FileSystemPath!).ToArray(),
                Names = changes.Select(row => row.NewName).ToArray(),
            }, BulkRenameMsg.AdministratorTitle, BulkRenameMsg.AdministratorQuestionText(changes.Length));
            return;
        }
        if (answer is not "rename") return;
        if (plannedFor is null || plannedScope != scopeRevision || plannedFor != Rules() ||
            rows.Any(r => r.Problem is not null) || !rows.Any(r => r.Changes)) return;
        // The destination can change after preview. A second bounded check precedes job admission;
        // the rename executor also refuses to replace a target that appears later.
        IReadOnlyList<RenamePreview> latest;
        try { latest = await ComputeRowsAsync(items.ToArray(), plannedFor!, explicitNames?.ToArray(), CancellationToken.None); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Notify(BulkRenameMsg.CannotRecheckText(ErrorText.ForPeople(ex)), true);
            return;
        }
        if (latest.Count != rows.Count || latest.Any(r => r.Problem is not null) ||
            latest.Where((r, i) => r.NewName != rows[i].NewName).Any())
        {
            Notify(BulkRenameMsg.PreviewChangedText, true);
            return;
        }
        var job = Services.Jobs.Submit(new JobRequest
        {
            Kind = JobKind.Rename,
            Sources = items,
            NewNames = rows.Select(r => r.NewName).ToList(),
            Description = BulkRenameMsg.JobTitleText(rows.Count(r => r.Changes)),
        });
        if (sourceLocation is not null) _jobOrigins[job] = (sourceTab, sourceLocation);
        if (!sourceTab.Listing.IsDisposed && sourceTab.Location == sourceLocation)
            sourceTab.Listing.RememberOperation(items);
    }

    private (TabViewModel Tab, IReadOnlyList<ItemRef> Items, int HiddenMarked, string Summary)? BulkRenameSelection()
    {
        var tab = ActiveTab;
        if (tab?.Location is not { IsFileSystem: true } || tab.Listing.HasMarks ||
            !tab.Listing.TryGetFocused(out var focused) || focused.Kind != EntryKind.Parent)
            return SourceSelection();

        // With no marks, ".." means the items currently shown in this panel. Capture the visible view in display
        // order, without changing persistent marks or pulling in items hidden by the setting or a quick filter.
        var listing = tab.Listing;
        if (listing.VisibleCount - 1 > MaxBulkRename)
        {
            Notify(BulkRenameMsg.AtMostText(MaxBulkRename), true);
            return null;
        }
        var items = new List<ItemRef>(Math.Max(0, listing.VisibleCount - 1));
        for (int row = 0; row < listing.VisibleCount; row++)
        {
            var entry = listing.GetVisible(row);
            if (entry.Kind is EntryKind.File or EntryKind.Directory)
                items.Add(listing.GetItemRef(listing.GetStoreIndex(row)));
        }
        if (items.Count == 0)
        {
            Notify(BulkRenameMsg.NothingVisibleText);
            return null;
        }
        return (tab, items, 0, SizeSummary(items));
    }

    /// <summary>
    /// The editor round-trip: one new name per line in the configured editor; FileCat reads the file back when you say
    /// you are done (an editor's process exit is not a reliable "done" signal).
    /// </summary>
    private async Task<IReadOnlyList<string>?> EditNamesInEditorAsync(IReadOnlyList<RenamePreview> rows)
    {
        string file = Path.Combine(Services.Paths.TempDirectory, $"rename-{Guid.NewGuid():N}.txt");
        try
        {
            using (var owner = Services.Jobs.BeginDirectMutation())
            {
                Directory.CreateDirectory(Services.Paths.TempDirectory);
                await File.WriteAllLinesAsync(file, rows.Select(r => r.NewName));
            }
            if (BulkRenameEditorLauncher is { } launcher) launcher(file);
            else LaunchEditor(file);
            while (true)
            {
                if (!await Dialogs.ConfirmAsync(BulkRenameMsg.EditorTitle, BulkRenameMsg.EditorBody(rows.Count), BulkRenameMsg.LoadNames))
                    return null;
                (IReadOnlyList<string> lines, int count) edited;
                try { edited = await Task.Run(() => ReadEditedNames(file, rows.Count)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    await Dialogs.AlertAsync(BulkRenameMsg.ListNotLoaded, ErrorText.ForPeople(ex));
                    continue;
                }
                if (edited.count == rows.Count) return edited.lines;
                await Dialogs.AlertAsync(BulkRenameMsg.LinesChanged,
                    Fmt.Sentences(BulkRenameMsg.FileLinesText(edited.count), BulkRenameMsg.NamesNeededText(rows.Count)));
            }
        }
        finally
        {
            try { using var owner = Services.Jobs.BeginDirectMutation(); File.Delete(file); }
            catch (IOException ex)
            {
                if (File.Exists(file))
                    Notify(BulkRenameMsg.ListKeptText(PathValue.Local(file), ErrorText.ForPeople(ex)), true);
            }
        }
    }

    internal static (IReadOnlyList<string> lines, int count) ReadEditedNames(string file, int expected)
    {
        // The external editor can replace this private path with a large file. Check and
        // read the same opened handle, then retain only the names this operation can use.
        long maxBytes = Math.Min(64L * 1024 * 1024, (long)expected * MaxEditedName + MaxEditedName);
        using var stream = OperatingSystem.IsWindows()
            ? new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)
            : new FileStream(UnixFiles.OpenRegularFileForRead(file), FileAccess.Read);
        if (stream.Length > maxBytes)
            throw Fault.New<InvalidDataException>(BulkRenameMsg.ListTooLargeText(maxBytes));
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1)
            throw Fault.New<InvalidDataException>(BulkRenameMsg.ListGrewText);
        using var reader = new StreamReader(new MemoryStream(bytes, writable: false), System.Text.Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true);
        var names = new List<string>(Math.Min(expected, 4096));
        int count = 0, trailingEmpty = 0;
        while (reader.ReadLine() is { } line)
        {
            if (line.Length > MaxEditedName) throw Fault.New<InvalidDataException>(BulkRenameMsg.NameTooLongText(MaxEditedName));
            count++;
            trailingEmpty = line.Length == 0 ? trailingEmpty + 1 : 0;
            if (names.Count < expected) names.Add(line);
        }
        // Match the old editor round-trip: ignore surplus blank lines only after
        // the expected number of entries (an intentional blank entry still fails preview).
        count = Math.Max(count - trailingEmpty, Math.Min(count, expected));
        return (names, count);
    }
}
