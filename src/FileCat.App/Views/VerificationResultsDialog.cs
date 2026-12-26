using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Operations;
using FileCat.Core.Verification;

namespace FileCat.App.Views;

/// <summary>
/// What "Verify checksums and signatures" found (D-57), shown whenever the check ends: the verdict, every file checked
/// (problems first) with the mark its icon shows, and the selected file's claims in full: each checksum's expected and
/// computed values and which file and line state it, each signature and who made it, and what a match does not show.
/// The whole report copies as text; failing files open as a list in a panel.
/// </summary>
internal static class VerificationResultsDialog
{
    /// <summary>The answer when the failing files are to be listed in a panel.</summary>
    [Technical] public const string ShowFailed = "show";
    // l10n: technical (names of font families)
    private static readonly FontFamily Mono = new("Cascadia Mono,Consolas,Menlo,monospace");
    /// <summary>How long Enter and Esc wait when the results open by themselves (a long check ends while the user types elsewhere).</summary>
    internal static TimeSpan KeyGuard { get; set; } = TimeSpan.FromMilliseconds(700);
    /// <summary>The notes about the check as a whole show this high at most, and scroll: the files and the buttons stay on screen.</summary>
    private const double NotesHeight = 84;

    /// <param name="jobs">The jobs one Verify started (files beside checksum files, then checksum files), all ended.</param>
    /// <param name="report">What they found, together.</param>
    /// <param name="failing">The files that failed or could not be read and are still there (to be listed in a panel); none offers no button.</param>
    /// <param name="title">The title when it is not the jobs' own (a whole folder's check names the folder).</param>
    /// <param name="notes">What the results say besides what the jobs found (checksum files not checked: the check was canceled).</param>
    /// <param name="guardKeys">The results open by themselves after a longer check: keys pressed at once (for something else) do not close them.</param>
    public static Task<object?> ShowAsync(MainViewModel vm, IReadOnlyList<Job> jobs, VerificationReport report, IReadOnlyList<VerifiedFile> failing,
        LocalizedText? title = null, IReadOnlyList<LocalizedText>? notes = null, bool guardKeys = false)
    {
        var files = report.Files;
        var icons = vm.Services.Icons;
        notes ??= [];
        // The command's title, not its key: a command placeholder shows the key when one is assigned.
        title ??= jobs is [var single] ? single.TitleText : vm.Services.Commands.Get(CommandIds.VerifyChecksums)!.Title;
        // As wide as the window leaves the card room for (its margins and padding aside), at most 700.
        var room = vm.View.TopLevel?.ClientSize ?? new Size(1000, 800);
        var body = new StackPanel { Spacing = 6, Width = Math.Clamp(room.Width - 140, 300, 700) };

        // The verdict first, marked as the panels mark it, then what it counts and how the files were read.
        var (headline, mark) = Verdict(jobs, report);
        var counts = report.Total > 1 ? Counts(report) : LocalizedText.Empty;
        string summary = counts.IsEmpty ? headline : ReportsMsg.ResultAndCountsText(headline, counts);
        var verdict = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        if (mark is { } state && icons.VerificationMark(state) is { } markImage)
            verdict.Children.Add(new Image { Source = markImage, Width = 22, Height = 22, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
        var headlineText = new TextBlock { Text = headline, FontWeight = FontWeight.SemiBold, FontSize = 15, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(headlineText, 1);
        verdict.Children.Add(headlineText);
        // It can hold the keyboard (read out as the verdict) while keys pressed for something else are held off.
        var verdictBox = new Border { Child = verdict, Focusable = true, Background = Brushes.Transparent };
        AutomationProperties.SetName(verdictBox, summary);
        body.Children.Add(verdictBox);
        // One file's verdict says it all; more are counted.
        if (!counts.IsEmpty) body.Children.Add(Muted(counts));
        var howRead = HowRead(jobs);
        body.Children.Add(Muted(howRead));
        var general = GeneralNotes(jobs, report, notes).ToList();
        if (general.Count > 0)
        {
            var noteList = new StackPanel { Spacing = 2 };
            foreach (var note in general) noteList.Children.Add(Muted(note));
            body.Children.Add(new ScrollViewer { Content = noteList, MaxHeight = NotesHeight, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        }
        // The list and the details share the height the rest leaves (a small window still shows the buttons).
        double share = Math.Clamp((room.Height - 330 - (general.Count > 0 ? NotesHeight : 0)) / 2, 70, 200);

        ListBox? list = null;
        if (files.Count > 0)
        {
            list = new ListBox
            {
                ItemsSource = files,
                Classes = { "choices" },
                MaxHeight = share,
                ItemTemplate = new FuncDataTemplate<VerifiedFile>((f, _) => f is null ? new TextBlock() : Row(f, icons)),
            };
            AutomationProperties.SetName(list, ReportsMsg.FilesChecked);
            // Whoever reaches the list by the keyboard hears the verdict too.
            AutomationProperties.SetHelpText(list, summary);
            // On the selected row, what was found is drawn in the selection's text color: the state colors lack contrast there
            // (the mark still says it).
            // l10n: technical (a state and a style class of the row)
            list.Styles.Add(new Style(x => x.OfType<ListBoxItem>().Class(":selected").Descendant().OfType<TextBlock>().Class("status"))
            {
                Setters = { new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("FcFocusText")) },
            });
            // Each row is announced as what it says.
            list.ContainerPrepared += (_, e) =>
            {
                if (e.Index >= 0 && e.Index < files.Count) AutomationProperties.SetName(e.Container, Spoken(files[e.Index]));
            };
            var details = new StackPanel { Spacing = 2 };
            // A fixed height: moving through the list must not resize the dialog (it is centered, so it would jump).
            var detailsView = new ScrollViewer { Content = details, Height = share - 10, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = true };
            AutomationProperties.SetName(detailsView, ReportsMsg.SelectedFileDetails);
            var detailsBox = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(10, 8),
                // Opaque, as tooltips are: a see-through theme would show the panels behind the values.
                [!Border.BackgroundProperty] = new DynamicResourceExtension("FcTipBackground"),
                [!Border.BorderBrushProperty] = new DynamicResourceExtension("FcBorder"),
                Child = detailsView,
            };
            var shown = list;
            list.SelectionChanged += (_, _) => ShowDetails(details, shown.SelectedItem as VerifiedFile);
            list.SelectedIndex = 0;
            body.Children.Add(list);
            body.Children.Add(detailsBox);
        }

        // Copied without closing: the failing files may still be wanted in a panel.
        var copy = new Button { Content = ReportsMsg.CopyReport, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        ToolTip.SetTip(copy, ReportsMsg.CopyReportHelp);
        copy.Click += (_, _) =>
        {
            vm.CopyTextToClipboard(ReportText(report, title, headline, howRead, general));
            copy.Content = ReportsMsg.ReportCopied;
            AutomationProperties.SetName(copy, ReportsMsg.ReportCopied);
        };
        body.Children.Add(copy);

        var buttons = new List<DialogButton>();
        if (failing.Count > 0)
            buttons.Add(new DialogButton(failing.All(f => f.Outcome == VerifiedOutcome.Failed)
                ? ReportsMsg.ShowFailedInPanel(failing.Count) : ReportsMsg.ShowProblemsInPanel(failing.Count), ShowFailed));
        buttons.Add(new DialogButton(DialogContractsMsg.Close, "close", IsDefault: true, IsCancel: true));

        // The list has the keyboard: arrows go through the files at once, Enter and Esc close (with no list, Close has it).
        // Results that open by themselves first hold the keyboard on the verdict for a moment, where Enter and Esc do nothing.
        Control? initial = list;
        if (guardKeys)
        {
            initial = verdictBox;
            bool guarding = true;
            body.AddHandler(InputElement.KeyDownEvent, (_, e) =>
            {
                if (guarding && e.Key is Key.Enter or Key.Escape) e.Handled = true;
            }, RoutingStrategies.Tunnel);
            DispatcherTimer.RunOnce(() =>
            {
                guarding = false;
                if (!verdictBox.IsFocused) return;
                if (list is not null) Controls.ListKeys.Focus(list);
                else DefaultButton(body)?.Focus();
            }, KeyGuard);
        }
        return vm.Dialogs.ShowCustomAsync(title, body, buttons, initialFocus: initial);
    }


    /// <summary>The dialog's default button (Close), in the card that holds <paramref name="body"/>.</summary>
    // l10n: technical (the style class of a dialog's card)
    private static Button? DefaultButton(Control body) =>
        body.GetVisualAncestors().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("card"))?.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.IsDefault);

    /// <summary>One file in the list: its mark, its name, what was found, and the claim it was checked against.</summary>
    private static Control Row(VerifiedFile f, IconProvider icons)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("22,*,Auto,Auto"), Margin = new Thickness(0, 1) };
        // A file nothing was compared for has no mark, as in the panel.
        if (MarkOf(f) is { } state && icons.VerificationMark(state) is { } image)
            row.Children.Add(new Image { Source = image, Width = 16, Height = 16, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center });
        // A long name (a path from a list of found files) keeps its end: the file's own name.
        var name = new TextBlock { Text = DialogText.WholeName(f.Name), TextTrimming = TextTrimming.PrefixCharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(name, 1);
        row.Children.Add(name);
        var found = new TextBlock { Text = Word(f), Classes = { "status" }, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        found.Classes.Add(f.Outcome switch
        {
            VerifiedOutcome.Good => "success",
            VerifiedOutcome.Failed => "error",
            VerifiedOutcome.Missing or VerifiedOutcome.Unreadable or VerifiedOutcome.Unsure => "warning",
            _ => "muted",
        });
        Grid.SetColumn(found, 2);
        row.Children.Add(found);
        var against = new TextBlock
        {
            Text = Against(f),
            Classes = { "muted", "small", "status" },
            Margin = new Thickness(12, 0, 0, 0),
            MaxWidth = 260,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(against, 3);
        row.Children.Add(against);
        return row;
    }

    /// <summary>A row as a screen reader says it: the name, what was found, and against what, in words.</summary>
    internal static LocalizedText Spoken(VerifiedFile f)
    {
        if (f.Checksums.Count > 0)
        {
            var claim = Telling(f).Claim;
            string kind = Checksums.Name(claim.Kind), source = Path.GetFileName(claim.Source);
            return f.Checksums.Count == 1 ? ReportsMsg.SpokenChecksumText(f.Name, Word(f), kind, source, claim.Line)
                : ReportsMsg.SpokenChecksumsText(f.Name, Word(f), kind, source, claim.Line, f.Checksums.Count - 1);
        }
        return f.Signatures.Count > 0 ? ReportsMsg.SpokenSignatureText(f.Name, Word(f), Path.GetFileName(f.Signatures[0].Claim.Signature))
            : Fmt.LabelValue(DialogText.WholeName(f.Name), Word(f));
    }

    /// <summary>The comparison that tells most about the file: one that differs, or else the first.</summary>
    private static ChecksumComparison Telling(VerifiedFile f) => f.Checksums.FirstOrDefault(c => !c.Matches) ?? f.Checksums[0];

    private static VerificationState ResultOf(ChecksumComparison c) => c.Matches ? VerificationState.Matches : VerificationState.Differs;

    /// <summary>The selected file in full: what was found, each checksum with both values, each signature, and the notes.</summary>
    private static void ShowDetails(StackPanel pane, VerifiedFile? f)
    {
        pane.Children.Clear();
        if (f is null) return;
        pane.Children.Add(new TextBlock { Text = Describe(f), FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (f.Path is { } path && !string.Equals(path, f.Name, StringComparison.Ordinal))
            pane.Children.Add(new SelectableTextBlock
            {
                Text = DialogText.WholePath(path),
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                IsTabStop = false,
                [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("FcTextMuted"),
            });
        foreach (var c in f.Checksums)
        {
            pane.Children.Add(new TextBlock
            {
                Text = ReportsMsg.ChecksumCompared(ResultOf(c), Checksums.Name(c.Claim.Kind), Path.GetFileName(c.Claim.Source), c.Claim.Line),
                Classes = { c.Matches ? "success" : "error" },
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0),
            });
            Value(pane, ReportsMsg.ExpectedText, c.Claim.Expected);
            Value(pane, ReportsMsg.ComputedText, c.Actual);
        }
        foreach (var s in f.Signatures)
        {
            pane.Children.Add(new TextBlock
            {
                Text = SignatureLine(s),
                Classes = { s.Result.State switch { VerificationState.SignatureGood => "success", VerificationState.SignatureBad => "error", _ => "warning" } },
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0),
            });
        }
        if (f.Notes.Count > 0) pane.Children.Add(new Border { Height = 4 });
        foreach (var note in f.Notes) pane.Children.Add(Muted(note));
    }

    /// <summary>A checksum value under its label, in a fixed-width font and selectable (a SHA-512 value wraps); Tab passes it by.</summary>
    private static void Value(StackPanel pane, LocalizedText label, [Technical] string value)
    {
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("72,*") };
        line.Children.Add(new TextBlock { Text = label, Classes = { "muted" }, FontFamily = Mono, FontSize = 12 });
        var text = new SelectableTextBlock { Text = value, FontFamily = Mono, FontSize = 12, TextWrapping = TextWrapping.Wrap, IsTabStop = false };
        AutomationProperties.SetName(text, Fmt.LabelValue(label, LocalizedText.Of(MessageArg.Code(value))));
        Grid.SetColumn(text, 1);
        line.Children.Add(text);
        pane.Children.Add(line);
    }

    /// <summary>
    /// The sentence on top, and the mark beside it (none when nothing was compared). "Failed" means a checksum differs or a
    /// signature is bad; what could not be read, is missing, or is unsure is said as such.
    /// </summary>
    private static (LocalizedText Text, VerificationState? Mark) Verdict(IReadOnlyList<Job> jobs, VerificationReport report)
    {
        int failed = report.Count(VerifiedOutcome.Failed), unreadable = report.Count(VerifiedOutcome.Unreadable), missing = report.Count(VerifiedOutcome.Missing);
        int unsure = report.Count(VerifiedOutcome.Unsure), good = report.Count(VerifiedOutcome.Good), lines = report.Lines;
        int files = report.Total - lines, notChecked = report.Count(VerifiedOutcome.NotChecked) - lines;
        VerificationState? worst = failed > 0 ? VerificationState.Differs : unreadable + missing > 0 ? VerificationState.Unreadable : null;
        // What else was found, after what the sentence leads with.
        LocalizedText Also(LocalizedText lead, bool withFailed) => Fmt.Clauses(lead,
            withFailed && failed > 0 ? ReportsMsg.FailedCountText(failed) : null,
            unreadable > 0 ? ReportsMsg.UnreadableCountText(unreadable) : null,
            missing > 0 ? ReportsMsg.MissingCountText(missing) : null);
        // A job that broke off (it could not start, or stopped on an error of its own) is never hidden behind a good verdict.
        if (jobs.Any(j => j.State == JobState.Failed && j.VerificationReport is not { IsComplete: true }))
            return (Also(ReportsMsg.CheckStoppedText, withFailed: true), worst ?? VerificationState.Unreadable);
        if (jobs.Any(j => j.State == JobState.Canceled))
        {
            long planned = jobs.Sum(j => j.ItemsTotal) - lines;
            bool known = jobs.All(j => j.ItemsTotal > 0 || j.State != JobState.Canceled);
            var how = files == 0 ? ReportsMsg.CanceledBeforeReadingText
                : known && planned > files ? ReportsMsg.CanceledAfterSomeText(files, planned)
                : ReportsMsg.CanceledAfterText(files);
            return (Also(how, withFailed: true), worst);
        }
        if (report.Total == 0) return (ReportsMsg.NothingVerifiedText, null);
        if (files == 0) return (lines == 1 ? ReportsMsg.OneLineNamesNoFileText : ReportsMsg.NoLineNamesFileText(lines), null);
        // One file: said of it by name.
        if (files == 1 && report.Files.Where(f => !f.IsLine).ToList() is [var only]) return (Describe(only), MarkOf(only));
        if (failed > 0) return (Also(ReportsMsg.SomeFailedText(failed, files), withFailed: false), worst);
        if (unreadable > 0) return (Fmt.Clauses(ReportsMsg.SomeUnreadableText(unreadable, files), missing > 0 ? ReportsMsg.MissingCountText(missing) : null), worst);
        if (missing > 0) return (ReportsMsg.SomeMissingText(missing, files), worst);
        if (unsure > 0) return (ReportsMsg.SomeUnvouchedText(unsure, files), VerificationState.SignatureUnknownKey);
        if (good == 0) return (ReportsMsg.NothingToCheckAgainstText, null);
        bool authentic = report.Authentic == good;
        if (notChecked > 0)
            return (Fmt.Clauses(authentic ? ReportsMsg.SomeAuthenticText(good, files) : ReportsMsg.SomeIntactText(good, files),
                ReportsMsg.WithNothingToCheckAgainstText(notChecked)), MarkOfGood(authentic));
        return (authentic ? ReportsMsg.AllAuthenticText(good) : ReportsMsg.AllIntactText(good), MarkOfGood(authentic));
    }

    private static VerificationState MarkOfGood(bool authentic) => authentic ? VerificationState.SignatureGood : VerificationState.Matches;

    /// <summary>One file's result in a sentence (the verdict for one file, and the details' first line).</summary>
    internal static LocalizedText Describe(VerifiedFile f)
    {
        string name = f.Name;
        var sums = Count.OneOrMany(f.Checksums.Count);
        int differ = f.Checksums.Count(c => !c.Matches);
        bool overFile(SignatureCheck s) => s.Manifest is null;
        return f.Outcome switch
        {
            // A good signature over the checksum file that names it vouches for it as much as one over the file.
            VerifiedOutcome.Good when f.Authentic => f.Signatures.Any(s => overFile(s) && s.Result.State == VerificationState.SignatureGood)
                ? ReportsMsg.FileSignedText(name) : ReportsMsg.FileListSignedText(name),
            VerifiedOutcome.Good => f.Checksums.Count > 0 ? ReportsMsg.FileMatchesText(sums, name) : ReportsMsg.FileIntactText(name),
            VerifiedOutcome.Failed when differ > 0 => f.Checksums.Count == 1 ? ReportsMsg.FileDiffersText(name)
                : differ == f.Checksums.Count ? ReportsMsg.FileMatchesNoneText(name)
                : ReportsMsg.FileDiffersFromSomeText(name, differ, f.Checksums.Count),
            VerifiedOutcome.Failed when f.Signatures.Any(s => overFile(s) && s.Result.State == VerificationState.SignatureBad) => ReportsMsg.FileSignatureBadText(name),
            VerifiedOutcome.Failed => ReportsMsg.FileListSignatureBadText(sums, name),
            VerifiedOutcome.Missing => f.FindingKind switch
            {
                VerificationFindingKind.FolderNotFile => ReportsMsg.FileIsFolderText(name),
                VerificationFindingKind.NotThereAnyMore => ReportsMsg.FileGoneText(name),
                _ => ReportsMsg.FileMissingText(name),
            },
            VerifiedOutcome.Unreadable => ReportsMsg.FileUnreadableText(name),
            VerifiedOutcome.Unsure => f.Checksums.Count > 0
                ? ReportsMsg.FileUnvouchedText(sums, name, Reason(f)) : ReportsMsg.FileNotVerifiedText(name, Reason(f)),
            _ => Fmt.LabelValue(DialogText.WholeName(name), f.Text),
        };
    }

    /// <summary>Why no signature vouched for an unsure file, in a few words.</summary>
    private static LocalizedText Reason(VerifiedFile f) =>
        f.Signatures.FirstOrDefault(s => s.Result.State != VerificationState.SignatureGood) is { } s
            ? Verifier.Words(s.Result) : ReportsMsg.ListSignatureUnknownText;

    /// <summary>Every outcome counted ("2 intact · 1 failed · 1 missing"), and how many are not listed.</summary>
    private static LocalizedText Counts(VerificationReport report)
    {
        int authentic = report.Authentic, lines = report.Lines;
        return Fmt.Parts(Counted(authentic, ReportsMsg.AuthenticCountText),
            Counted(report.Count(VerifiedOutcome.Good) - authentic, ReportsMsg.IntactCountText),
            Counted(report.Count(VerifiedOutcome.Failed), ReportsMsg.FailedCountText),
            Counted(report.Count(VerifiedOutcome.Unreadable), ReportsMsg.UnreadableCountText),
            Counted(report.Count(VerifiedOutcome.Unsure), ReportsMsg.UnsureCountText),
            Counted(report.Count(VerifiedOutcome.Missing), ReportsMsg.MissingCountText),
            Counted(report.Count(VerifiedOutcome.NotChecked) - lines, ReportsMsg.NotCheckedCountText),
            Counted(lines, ReportsMsg.LinesNotCheckedText),
            Counted(report.Unlisted, ReportsMsg.MoreNotListedText));

        static LocalizedText? Counted(long count, Func<long, LocalizedText> text) => count > 0 ? text(count) : null;
    }

    /// <summary>The files were read now, whatever earlier checks found: how much, how long it took, and when it ended.</summary>
    private static LocalizedText HowRead(IReadOnlyList<Job> jobs)
    {
        var started = jobs.Select(j => j.StartedUtc).OfType<DateTime>().ToList();
        var ended = jobs.Select(j => j.FinishedUtc).OfType<DateTime>().ToList();
        long read = jobs.Sum(j => j.DataBytesProcessed);
        if (ended.Count == 0)
            return read == 0 ? ReportsMsg.NothingReadText : Fmt.Sentences(ReportsMsg.ReadText(read), ReportsMsg.KeptResultsNotUsedText);
        var when = ended.Max().ToLocalTime();
        if (read == 0) return ReportsMsg.NothingReadFinishedText(when);
        TimeSpan? took = started.Count > 0 ? ended.Max() - started.Min() : null;
        return Fmt.Sentences(took is not { } time ? ReportsMsg.ReadFinishedText(read, when)
            : time.TotalSeconds < 1 ? ReportsMsg.ReadAtOnceText(read, when) : ReportsMsg.ReadInText(read, time, when), ReportsMsg.KeptResultsNotUsedText);
    }

    /// <summary>
    /// The check's own notes (a checksum file's signature, one that could not be read), what the results say besides, and what
    /// stopped a job that broke off (its errors are about no listed file).
    /// </summary>
    private static IEnumerable<LocalizedText> GeneralNotes(IReadOnlyList<Job> jobs, VerificationReport report, IReadOnlyList<LocalizedText> notes)
    {
        foreach (var note in report.Notes) yield return note;
        foreach (var note in notes) yield return note;
        foreach (var job in jobs.Where(j => j.State == JobState.Failed && j.VerificationReport is not { IsComplete: true }))
            foreach (var issue in job.Issues.Where(i => i.Severity >= IssueSeverity.Warning && i.Path.Length == 0).Take(8))
                yield return ReportsMsg.StoppedOnText(issue.Message);
    }

    /// <summary>The mark of a file's outcome, as its icon in the panel shows it; none when nothing was compared.</summary>
    private static VerificationState? MarkOf(VerifiedFile f) => f.Outcome switch
    {
        VerifiedOutcome.Good => MarkOfGood(f.Authentic),
        VerifiedOutcome.Failed => VerificationState.Differs,
        VerifiedOutcome.Missing or VerifiedOutcome.Unreadable => VerificationState.Unreadable,
        VerifiedOutcome.Unsure => VerificationState.SignatureUnknownKey,
        _ => null,
    };

    /// <summary>What was found, in a word or two.</summary>
    internal static LocalizedText Word(VerifiedFile f) => f.Outcome switch
    {
        VerifiedOutcome.Good => f.Authentic ? ReportsMsg.FoundAuthenticText : ReportsMsg.FoundIntactText,
        VerifiedOutcome.Failed => f.Checksums.Any(c => !c.Matches) ? ReportsMsg.FoundDiffersText : ReportsMsg.FoundBadSignatureText,
        VerifiedOutcome.Missing => f.FindingKind == VerificationFindingKind.FolderNotFile ? ReportsMsg.FoundFolderText : ReportsMsg.FoundMissingText,
        VerifiedOutcome.Unreadable => ReportsMsg.FoundUnreadableText,
        VerifiedOutcome.Unsure => ReportsMsg.FoundUnsureText,
        _ => ReportsMsg.FoundNotCheckedText,
    };

    /// <summary>What it was checked against: the first claim ("SHA-256 · SHA256SUMS:3"), or its signature.</summary>
    private static LocalizedText Against(VerifiedFile f)
    {
        if (f.Checksums.Count > 0)
        {
            var claim = Telling(f).Claim;
            string kind = Checksums.Name(claim.Kind), source = Path.GetFileName(claim.Source);
            return f.Checksums.Count == 1 ? ReportsMsg.AgainstText(kind, source, claim.Line)
                : ReportsMsg.AgainstAndMoreText(kind, source, claim.Line, f.Checksums.Count - 1);
        }
        if (f.Signatures.Count == 0) return LocalizedText.Empty;
        string signature = Path.GetFileName(f.Signatures[0].Claim.Signature);
        return f.Signatures.Count == 1 ? DialogText.WholeName(signature) : ReportsMsg.SignatureAndMoreText(signature, f.Signatures.Count - 1);
    }

    private static LocalizedText SignatureLine(SignatureCheck s)
    {
        string signature = Path.GetFileName(s.Claim.Signature);
        return Fmt.LabelValue(s.Manifest is { } manifest ? ReportsMsg.SignatureOverText(signature, manifest) : DialogText.WholeName(signature), s.Result.Text);
    }

    /// <summary>
    /// The results as text for the clipboard, as the dialog says them: every file listed, each claim with both values in full.
    /// </summary>
    [DisplayText]
    internal static string ReportText(VerificationReport report, LocalizedText title, LocalizedText verdict, LocalizedText howRead,
        IReadOnlyList<LocalizedText> notes)
    {
        var text = new StringBuilder();
        void Line(LocalizedText line, int indent = 0) => text.Append(' ', indent).AppendLine(line);
        Line(Fmt.LabelValue(title, verdict));
        if (Fmt.LanguageLine() is { } language) Line(language);
        if (Counts(report) is { IsEmpty: false } counts) Line(counts);
        Line(howRead);
        foreach (var note in notes) Line(note);
        foreach (var f in report.Files)
        {
            text.AppendLine();
            // What its row says, unless that is the word again ("missing (missing)").
            bool more = !f.Text.IsEmpty && f.FindingKind is not (VerificationFindingKind.OutcomeOnly or VerificationFindingKind.FolderNotFile);
            Line(Fmt.LabelValue(DialogText.WholeName(f.Name), more ? ReportsMsg.FoundWithDetailText(Word(f), f.Text) : Word(f)));
            if (f.Path is { } path && !string.Equals(path, f.Name, StringComparison.Ordinal)) Line(DialogText.WholePath(path), 2);
            foreach (var c in f.Checksums)
            {
                Line(ReportsMsg.ReportChecksumText(ResultOf(c), Checksums.Name(c.Claim.Kind), Path.GetFileName(c.Claim.Source), c.Claim.Line), 2);
                Line(ReportsMsg.ExpectedValueText(c.Claim.Expected), 4);
                Line(ReportsMsg.ComputedValueText(c.Actual), 4);
            }
            foreach (var s in f.Signatures) Line(SignatureLine(s), 2);
            foreach (var note in f.Notes) Line(note, 2);
        }
        return text.ToString();
    }

    private static TextBlock Muted(LocalizedText text) => new() { Text = text, Classes = { "muted", "small" }, TextWrapping = TextWrapping.Wrap };
}
