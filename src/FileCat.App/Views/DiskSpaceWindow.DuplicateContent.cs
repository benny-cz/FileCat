using System.Collections.Immutable;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Avalonia.Threading;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private sealed record DuplicateReadDisplay(AnalysisPrimaryReadItem Item, string Label, string Details)
    {
        public override string ToString() => Label;
    }

    private async Task ShowDuplicateReadConsentAsync(AnalysisDuplicateReadPlan plan, int unknownBytePaths, CancellationToken lifetime)
    {
        var selected = plan.Items.Select(item => item.Target.PathId).ToImmutableHashSet();
        var reviewScope = plan.Select(selected);
        var summary = DuplicateText("");
        AutomationProperties.SetAutomationId(summary, "Approved primary-content read scope");
        AutomationProperties.SetLiveSetting(summary, AutomationLiveSetting.Polite);
        var list = DuplicateList(DiskUsageWindowMsg.EligiblePrimaryContentReads);
        var details = DuplicateDetails(DiskUsageWindowMsg.ExactReviewedContentPath);
        var toggle = new Button { Content = DiskUsageWindowMsg.ExcludeSelectedFile, IsEnabled = false };
        var read = new Button { Content = DiskUsageWindowMsg.ReadSelectedContents, IsEnabled = false };
        ToolTip.SetTip(read, new RichTip(DiskUsageWindowMsg.ReadPrimaryFileContents, detail: DiskUsageWindowMsg.ReadExactlyListedSameSizePeers));
        var body = new StackPanel { Spacing = 8, Children =
        {
            DuplicateText(DiskUsageWindowMsg.DuplicateReadExplanation),
            DuplicateText(DiskUsageWindowMsg.AsSentence(Fmt.Parts(DiskUsageWindowMsg.CapturedRevisionPartText(plan.Identity.Revision),
                DiskUsageWindowMsg.UnknownSizePathsText((long)unknownBytePaths), DiskUsageWindowMsg.WithoutBindingText((long)plan.WithoutBinding)))),
            summary, list, details,
            new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Children = { toggle, read } }
        } };
        if (plan.Items.IsEmpty)
            body.Children.Insert(3, DuplicateText(DiskUsageWindowMsg.NoMarkedCandidatesHaveQualifiedLocal));

        ImmutableHashSet<ulong>? consent = null;
        var closer = new DialogCloser();
        list.SelectionChanged += (_, _) => UpdateSelected();
        toggle.Click += (_, _) =>
        {
            if (list.SelectedItem is not DuplicateReadDisplay row) return;
            int index = list.SelectedIndex;
            ulong id = row.Item.Target.PathId;
            selected = selected.Contains(id) ? selected.Remove(id) : selected.Add(id);
            Refresh(index);
        };
        read.Click += (_, _) =>
        {
            if (!reviewScope.CanRead) return;
            consent = selected;
            closer.Close(null);
        };
        Refresh(-1);
        using var close = lifetime.Register(() => Dispatcher.UIThread.Post(() => closer.Close(null)));
        lifetime.ThrowIfCancellationRequested();
        await _dialogs.ShowCustomAsync(DiskUsageWindowMsg.ReviewPrimaryContentReads, body,
            [new DialogButton(DiskUsageWindowMsg.CloseReadReview, false, IsDefault: true, IsCancel: true)], closer: closer, resizable: true,
            behavior: new DialogBehavior { SizeKey = "analysis.duplicate-read-review" });
        lifetime.ThrowIfCancellationRequested();
        if (consent is null) return;
        var result = await IndexedComparisonProgressAsync(DiskUsageWindowMsg.ReadingApprovedPrimaryContents, token => plan.ReadAsync(consent, token), lifetime,
            DiskUsageWindowMsg.ReadingApprovedPrimaryContentsTheirSource);
        await ShowDuplicateReadResultAsync(result, lifetime);

        void Refresh(int index)
        {
            reviewScope = plan.Select(selected);
            var reads = reviewScope.Items.Select(item => item.Target.PathId).ToHashSet();
            summary.Text = Fmt.Sentences(DiskUsageWindowMsg.ReadBytesFromFilesText((long)System.Numerics.BigInteger.Min(reviewScope.Bytes, long.MaxValue), reviewScope.Items.Length),
                DiskUsageWindowMsg.WithoutSizePeerText(reviewScope.WithoutSizePeer),
                reviewScope.Bytes > AnalysisDuplicateReadScope.MaximumBytes ? DiskUsageWindowMsg.NarrowToReadLimitText((long)AnalysisDuplicateReadScope.MaximumBytes)
                : reviewScope.Items.Length < 2 ? DiskUsageWindowMsg.SelectTwoSameSizeText : null);
            list.ItemsSource = plan.Items.Select(item =>
            {
                ulong id = item.Target.PathId;
                var status = reads.Contains(id) ? DiskUsageWindowMsg.IncludeReadText : selected.Contains(id) ? DiskUsageWindowMsg.NoSelectedSizePeerText : DiskUsageWindowMsg.ExcludedText;
                return new DuplicateReadDisplay(item, Fmt.Parts(status, ShortDuplicatePath(item), DiskSpaceViewModel.ExactBytes((ulong)item.Target.Bytes)),
                    ExactDuplicatePath(item));
            }).ToArray();
            list.SelectedIndex = index;
            read.IsEnabled = reviewScope.CanRead;
            UpdateSelected();
        }

        void UpdateSelected()
        {
            var row = list.SelectedItem as DuplicateReadDisplay;
            toggle.IsEnabled = row is not null;
            details.Text = row?.Details ?? "";
            toggle.Content = row is not null && !selected.Contains(row.Item.Target.PathId)
                ? DiskUsageWindowMsg.IncludeSelectedFile : DiskUsageWindowMsg.ExcludeSelectedFile;
        }
    }

    private async Task ShowDuplicateReadResultAsync(AnalysisDuplicateReadResult result, CancellationToken lifetime)
    {
        var groups = result.Groups;
        var seen = new HashSet<ulong>();
        var rows = new List<DuplicateReadDisplay>(result.Rows.Length);
        for (int group = 0; group < groups.Length; group++)
        {
            var matches = groups[group];
            for (int member = 0; member < matches.Length; member++)
            {
                var row = matches[member];
                seen.Add(row.Item.Target.PathId);
                rows.Add(Format(row, Fmt.Parts(DiskUsageWindowMsg.PrimaryMatchText(group + 1), ShortDuplicatePath(row.Item),
                    member == 0 ? DiskUsageWindowMsg.ProposedKeeperText : null)));
            }
        }
        foreach (var row in result.Rows.OrderBy(row => row.Item.Target.PathId))
        {
            if (seen.Contains(row.Item.Target.PathId)) continue;
            if (!Enum.IsDefined(row.State)) throw new ArgumentOutOfRangeException();
            rows.Add(Format(row, Fmt.Parts(DiskUsageWindowMsg.DuplicateReadResultText(row.State), ShortDuplicatePath(row.Item))));
        }

        var list = DuplicateList(DiskUsageWindowMsg.PrimaryContentEvidenceRows);
        list.ItemsSource = rows;
        var details = DuplicateDetails(DiskUsageWindowMsg.PrimaryContentEvidenceDetails);
        list.SelectionChanged += (_, _) => details.Text = (list.SelectedItem as DuplicateReadDisplay)?.Details ?? "";
        int read = result.Rows.Count(row => row.State == AnalysisDuplicateReadState.Read);
        var body = new StackPanel { Spacing = 8, Children =
        {
            DuplicateText(DiskUsageWindowMsg.AsSentence(Fmt.Parts(DiskUsageWindowMsg.CapturedRevisionPartText(result.Identity.Revision),
                DiskUsageWindowMsg.MatchingGroupsText(groups.Length), DiskUsageWindowMsg.FilesReadCountText(read), DiskUsageWindowMsg.UnavailableCountText(result.Rows.Length - read)))),
            DuplicateText(DiskUsageWindowMsg.DuplicateEvidenceExplanation),
            list, details
        } };
        if (!groups.IsEmpty)
            body.Children.Insert(2, DuplicateText(DiskUsageWindowMsg.EachGroupSuggestsItsFirstCaptured));
        var closer = new DialogCloser();
        using var close = lifetime.Register(() => Dispatcher.UIThread.Post(() => closer.Close(null)));
        lifetime.ThrowIfCancellationRequested();
        await _dialogs.ShowCustomAsync(DiskUsageWindowMsg.PrimaryContentResults, body,
            [new DialogButton(DiskUsageWindowMsg.CloseContentResults, false, IsDefault: true, IsCancel: true)], closer: closer, resizable: true,
            behavior: new DialogBehavior { SizeKey = "analysis.duplicate-read-results" });

        static DuplicateReadDisplay Format(AnalysisDuplicateReadRow row, LocalizedText label) => new(row.Item, label, row.Proof is not { } proof
            ? ExactDuplicatePath(row.Item)
            : Fmt.Lines(ExactDuplicatePath(row.Item), DiskUsageWindowMsg.StablePrimaryReadText(proof.BytesRead, proof.ObservedUtc.LocalDateTime),
                DiskUsageWindowMsg.Sha256DigestText(proof.Sha256)));
    }

    private static LocalizedText ShortDuplicatePath(AnalysisPrimaryReadItem item) =>
        Fmt.Parts(LocalizedText.Of(MessageArg.Path(PathValue.Shown(item.RelativePath), 800)), LocalizedText.Of(MessageArg.Name(item.Root.Label, 120)));

    private static LocalizedText ExactDuplicatePath(AnalysisPrimaryReadItem item) =>
        Fmt.Lines(AnalysisRecipeDialog.LocationLabel(item.Root), DialogText.ShownPath(item.RelativePath));

    private static TextBlock DuplicateText(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private static ListBox DuplicateList(string name)
    {
        var list = new ListBox { MinHeight = 100, MaxHeight = 260,
            ItemTemplate = new FuncDataTemplate<DuplicateReadDisplay>((row, _) => DuplicateText(row?.Label ?? "")) };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(list, name);
        return list;
    }

    private static TextBox DuplicateDetails(string name)
    {
        var detail = new TextBox { IsReadOnly = true, AcceptsReturn = true, MaxHeight = 106, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetName(detail, name);
        ScrollViewer.SetVerticalScrollBarVisibility(detail, ScrollBarVisibility.Auto);
        return detail;
    }
}
