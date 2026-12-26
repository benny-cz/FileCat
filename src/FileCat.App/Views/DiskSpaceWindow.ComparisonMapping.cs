using System.Collections.Immutable;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FileCat.App.Messages;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private sealed partial class SessionView
    {
        private Task<ImmutableDictionary<string, string>?> ReviewRootMappingAsync(DiskSpaceViewModel.ComparisonInputs inputs) =>
            _window.ReviewRootMappingAsync(inputs.PreviousRoots, inputs.CurrentRoots);
    }

        private sealed record RootMappingChoice(RootBinding? Root)
        {
            public override string ToString() => Root is null ? DiskUsageWindowMsg.LeaveUnmapped : Fmt.Parts(
                DiskUsageWindowMsg.EntryInRootText(AnalysisNames.Display(Root.Id, 256), AnalysisNames.Display(Root.Label, 256)),
                LocalizedText.Of(MessageArg.Path(PathValue.Shown(AnalysisNames.Display(Root.CanonicalLocator, 1024)), 1024)));
        }

        private async Task<ImmutableDictionary<string, string>?> ReviewRootMappingAsync(ImmutableArray<RootBinding> previousRoots,
            ImmutableArray<RootBinding> currentRoots, DialogCloser? closer = null)
        {
            var previous = previousRoots.Where(r => r.Disposition == AnalysisRootDisposition.Active).ToArray();
            var current = currentRoots.Where(r => r.Disposition == AnalysisRootDisposition.Active).ToArray();
            var body = new StackPanel { Spacing = 10 };
            body.Children.Add(new TextBlock { Text = DiskUsageWindowMsg.MapRecordedRoots, FontWeight = FontWeight.SemiBold });
            body.Children.Add(new TextBlock { Text = DiskUsageWindowMsg.ChoosePreviousRootCorrespondingToEach, TextWrapping = TextWrapping.Wrap });
            var choices = new List<(RootBinding Current, ComboBox Previous)>();
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap }; AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            foreach (var root in current)
            {
                body.Children.Add(new TextBlock { Text = DiskUsageWindowMsg.CurrentRootLocation(root.Id, PathValue.Shown(root.CanonicalLocator)), TextWrapping = TextWrapping.Wrap });
                var available = previous.Where(p => p.Kind == root.Kind && p.NameRules == root.NameRules).Select(p => new RootMappingChoice(p));
                var select = new ComboBox { ItemsSource = new[] { new RootMappingChoice(null) }.Concat(available).ToArray(), SelectedIndex = 0,
                    HorizontalAlignment = HorizontalAlignment.Stretch, MaxWidth = 620 };
                AutomationProperties.SetName(select, DiskUsageWindowMsg.PreviousRootForCurrent(root.Id));
                choices.Add((root, select)); body.Children.Add(select);
                var detail = new TextBlock { TextWrapping = TextWrapping.Wrap };
                void Describe() => detail.Text = select.SelectedItem is RootMappingChoice { Root: { } selected }
                    ? DiskUsageWindowMsg.SelectedPreviousRoot(selected.Id, PathValue.Shown(selected.CanonicalLocator)) : DiskUsageWindowMsg.NoPreviousRootSelected;
                select.SelectionChanged += (_, _) => Describe(); Describe(); body.Children.Add(detail);
            }
            ImmutableDictionary<string, string>? Selected()
            {
                var result = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
                foreach (var choice in choices)
                {
                    if (choice.Previous.SelectedItem is not RootMappingChoice { Root: { } root }) continue;
                    if (!result.TryAdd(root.Id, choice.Current.Id)) return null;
                }
                return result.ToImmutable();
            }
            void Validate()
            {
                var selected = Selected();
                if (selected is null) { status.Text = DiskUsageWindowMsg.EachPreviousRootOnce; return; }
                if (selected.Count == 0) { status.Text = DiskUsageWindowMsg.ChooseCompatibleRootPair; return; }
                var counts = Fmt.Parts(DiskUsageWindowMsg.RootPairsSelectedText(selected.Count), DiskUsageWindowMsg.PreviousRootsCountText(previous.Length), DiskUsageWindowMsg.CurrentRootsCountText(current.Length));
                status.Text = selected.Count == previous.Length && selected.Count == current.Length ? DiskUsageWindowMsg.AllRootsPaired(counts) : DiskUsageWindowMsg.SomeRootsPaired(counts);
            }
            foreach (var choice in choices) choice.Previous.SelectionChanged += (_, _) => Validate();
            body.Children.Add(status); Validate();
            var answer = await _dialogs.ShowCustomAsync(DiskUsageWindowMsg.ReviewStructuralComparison, body,
                [new DialogButton(DialogContractsMsg.Cancel, false, IsDefault: true, IsCancel: true), new DialogButton(DiskUsageWindowMsg.CompareMappedObservations, true) { IsAvailable = () => Selected() is { Count: > 0 } }],
                choices.FirstOrDefault().Previous, closer: closer);
            return answer is true ? Selected() : null;
        }
}
