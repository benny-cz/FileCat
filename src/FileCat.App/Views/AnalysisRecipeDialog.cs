using System.Collections.Immutable;
using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Avalonia.Threading;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

internal static class AnalysisRecipeDialog
{
    /// <summary>Sizes as a person types them; the same in every language, because the filter's size syntax is.</summary>
    [Technical] private const string SizeExample = "1GiB", SmallerSizeExample = "500MiB";
    private const int LongestAge = 36_500;

    internal abstract record Choice
    {
        internal sealed record BuiltIn(AnalysisRecipeRequest Request) : Choice;
        internal sealed record Saved : Choice;
    }

    private sealed record Location(string Id, LocalizedText Label)
    {
        public override string ToString() => Label;
    }

    internal static async Task<Choice?> ChooseAsync(IDialogService dialogs, ImmutableArray<RootBinding> roots,
        AnalysisMetric metric, bool hasPrivateStore, CancellationToken lifetime)
    {
        var locations = roots.Where(root => root.Disposition == AnalysisRootDisposition.Active)
            .Select(root => new Location(root.Id, LocationLabel(root))).ToArray();
        if (locations.Length == 0)
        {
            await dialogs.AlertAsync(DiskUsageDialogsMsg.CandidateRecipes, DiskUsageDialogsMsg.NoLocationsForPreview);
            return null;
        }
        var recipe = new ComboBox { ItemsSource = AnalysisRecipes.Definitions.Select(definition => definition.Title.ToString()).ToArray(), SelectedIndex = 0 };
        var scope = new ListBox { ItemsSource = locations, SelectionMode = SelectionMode.Multiple, MaxHeight = 150,
            ItemTemplate = new FuncDataTemplate<Location>((location, _) => Text(location?.Label ?? "")) };
        ScrollViewer.SetHorizontalScrollBarVisibility(scope, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(recipe, DiskUsageDialogsMsg.CandidateRecipe);
        AutomationProperties.SetName(scope, DiskUsageDialogsMsg.LocationsForCandidatePreview);
        var bytes = new TextBox { Text = SizeExample, MaxLength = 48 };
        var days = new TextBox { Text = "180", MaxLength = 5 };
        AutomationProperties.SetName(bytes, DiskUsageDialogsMsg.MinimumFileSize);
        AutomationProperties.SetName(days, DiskUsageDialogsMsg.MinimumModificationAge);
        var thresholds = new StackPanel { Spacing = 4, Children = { Text(DiskUsageDialogsMsg.MinimumFileSize), bytes, Text(DiskUsageDialogsMsg.MinimumModificationAge), days } };
        var rule = Text("");
        var validation = Text("");
        AutomationProperties.SetLiveSetting(validation, AutomationLiveSetting.Polite);
        var body = new StackPanel { Spacing = 8, Children = { recipe, rule, Text(DiskUsageDialogsMsg.ChooseCapturedLocations), scope, thresholds, validation } };
        AnalysisRecipeRequest? request = null;
        var preview = new Button { Content = DiskUsageDialogsMsg.ViewCandidates };
        body.Children.Add(preview);
        void Update()
        {
            request = null;
            LocalizedText? problem = null;
            if (recipe.SelectedIndex < 0)
            {
                preview.IsEnabled = false;
                return;
            }
            var definition = AnalysisRecipes.Definitions[recipe.SelectedIndex];
            rule.Text = Fmt.Sentences(definition.Rule, definition.Limitations);
            thresholds.IsVisible = definition.Recipe == AnalysisMetadataRecipe.OldLargeFiles;
            var selected = scope.SelectedItems!.Cast<Location>().ToArray();
            UInt128? minimumBytes = null;
            int? minimumDays = null;
            if (definition.Recipe == AnalysisMetadataRecipe.LargestFiles && metric == AnalysisMetric.Files)
                problem = DiskUsageDialogsMsg.ChooseByteMeasureText;
            else if (selected.Length == 0)
                problem = DiskUsageDialogsMsg.ChooseCapturedLocationText;
            else if (definition.Recipe == AnalysisMetadataRecipe.DownloadsInstallers &&
                (selected.Length != 1 || !roots.Any(root => root.Id == selected[0].Id && root.Kind == AnalysisKind.Directory)))
                problem = DiskUsageDialogsMsg.ChooseDownloadsFolderText;
            else if (thresholds.IsVisible)
            {
                try { minimumBytes = AnalysisFilter.ParseBytes(bytes.Text?.Trim() ?? ""); }
                catch (Exception error) when (error is FormatException or OverflowException) { problem = DiskUsageDialogsMsg.EnterSizeSuchAsText(SizeExample, SmallerSizeExample); }
                if (!int.TryParse(days.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int age) || age is < 1 or > LongestAge)
                    problem = DiskUsageDialogsMsg.EnterWholeDaysText(1, LongestAge);
                else minimumDays = age;
            }
            if (problem is null)
                request = new(definition.Recipe, [.. selected.Select(location => location.Id)], minimumBytes, minimumDays);
            validation.Text = problem ?? LocalizedText.Empty;
            validation.IsVisible = problem is not null;
            preview.IsEnabled = request is not null;
        }
        var closer = new DialogCloser();
        recipe.SelectionChanged += (_, _) => Update();
        scope.SelectionChanged += (_, _) => Update();
        bytes.TextChanged += (_, _) => Update();
        days.TextChanged += (_, _) => Update();
        preview.Click += (_, _) => { if (request is not null) closer.Close(new Choice.BuiltIn(request)); };
        Update();
        using var close = lifetime.Register(() => Dispatcher.UIThread.Post(() => closer.Close(null)));
        lifetime.ThrowIfCancellationRequested();
        var actions = new List<DialogButton> { new(DialogContractsMsg.Close, false, IsDefault: true, IsCancel: true) };
        if (hasPrivateStore) actions.Add(new(DiskUsageDialogsMsg.OpenSavedRecipes, new Choice.Saved()));
        return await dialogs.ShowCustomAsync(DiskUsageDialogsMsg.CandidateRecipes, body, actions,
            initialFocus: recipe, closer: closer, resizable: true, behavior: new DialogBehavior { SizeKey = "analysis.recipes" }) as Choice;
    }

    internal static async Task<ImmutableArray<ulong>> ShowAsync(IDialogService dialogs, AnalysisRecipePreview preview, ImmutableArray<RootBinding> roots,
        Func<ulong, CancellationToken, Task<AnalysisPathMetadata>> readPath, bool canStage, CancellationToken lifetime)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        var locations = roots.ToDictionary(root => root.Id, LocationLabel, StringComparer.Ordinal);
        var shortLocations = preview.RootIds.Select((id, index) => (Id: id, Label: DiskUsageDialogsMsg.LocationNumberText(index + 1)))
            .ToDictionary(location => location.Id, location => location.Label, StringComparer.Ordinal);
        bool multipleLocations = preview.RootIds.Length > 1;
        var body = new StackPanel { Spacing = 8 };
        LocalizedText[] scope = [.. preview.RootIds.Take(8).Select(id => multipleLocations ? DiskUsageDialogsMsg.NumberedLocationText(shortLocations[id], locations[id]) : locations[id])];
        int more = preview.RootIds.Length - scope.Length;
        body.Children.Add(Text(DiskUsageDialogsMsg.CapturedLocations(Fmt.List(scope, more > 0 ? ListKind.And : ListKind.Plain, scope.Length, more))));
        body.Children.Add(Text(DiskUsageDialogsMsg.RecipeObservation(preview.Identity.ObservedUtc.LocalDateTime,
            preview.Identity.Revision, preview.Definition.Version)));
        body.Children.Add(Text(Fmt.Sentences(preview.Definition.Rule, preview.Definition.Limitations)));
        if (preview.MinimumBytes is { } size && preview.MinimumAgeDays is { } age)
            body.Children.Add(Text(DiskUsageDialogsMsg.OldLargeThresholds(Counted(size), age)));
        if (preview.Coverage != NamespaceCoverage.CompleteUnderPolicy)
            body.Children.Add(Text(DiskUsageDialogsMsg.PartialMayChangePreview));
        if (preview.CoverageNote is { } coverageNote)
            body.Children.Add(Text(coverageNote));
        var summary = Summary();
        if (!summary.IsEmpty) body.Children.Add(Text(summary));
        var closer = new DialogCloser();
        var included = new HashSet<ulong>();
        bool includeRows = canStage && preview.Rows.Any(preview.CanInclude);
        if (preview.SupportsStaging && preview.Rows.Length != 0 && !canStage)
            body.Children.Add(Text(DiskUsageDialogsMsg.StagingNeedsLiveAnalysis));
        Task? inspection = null;
        if (preview.Rows.Length > 0)
        {
            var rows = new ListBox { MaxHeight = 270, MinHeight = 90, ItemTemplate = DialogLayout.WrappingListText,
                ItemsSource = RowTexts() };
            ScrollViewer.SetHorizontalScrollBarVisibility(rows, ScrollBarVisibility.Disabled);
            AutomationProperties.SetName(rows, DiskUsageDialogsMsg.CapturedRecipeCandidates);
            body.Children.Add(rows);
            var details = Text("");
            AutomationProperties.SetAutomationId(details, "Recorded candidate evidence");
            AutomationProperties.SetLiveSetting(details, AutomationLiveSetting.Polite);
            var inspect = new Button { Content = DiskUsageDialogsMsg.InspectRecordedCandidate, IsEnabled = false };
            rows.SelectionChanged += (_, _) =>
            {
                details.Text = "";
                inspect.IsEnabled = rows.SelectedIndex >= 0 && (inspection is null || inspection.IsCompleted);
            };
            inspect.Click += (_, _) =>
            {
                if (rows.SelectedIndex < 0 || inspection is { IsCompleted: false }) return;
                int index = rows.SelectedIndex;
                inspect.IsEnabled = false;
                inspection = InspectAsync(index);
            };
            body.Children.Add(inspect);
            body.Children.Add(details);

            if (includeRows)
            {
                var include = new Button { Content = DiskUsageDialogsMsg.IncludeSelectedCandidate };
                var exclude = new Button { Content = DiskUsageDialogsMsg.ExcludeSelectedCandidate };
                var stage = new Button { Content = DiskUsageDialogsMsg.AddIncludedToBasket };
                var count = Text("");
                AutomationProperties.SetLiveSetting(count, AutomationLiveSetting.Polite);
                body.Children.Add(count);
                body.Children.Add(new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Children = { include, exclude, stage } });
                rows.SelectionChanged += (_, _) => UpdateInclusion();
                include.Click += (_, _) => ChangeInclusion(true);
                exclude.Click += (_, _) => ChangeInclusion(false);
                stage.Click += (_, _) =>
                {
                    if (included.Count != 0)
                        closer.Close(preview.Rows.Where(row => included.Contains(row.PathId)).Select(row => row.PathId).ToImmutableArray());
                };
                UpdateInclusion();

                void ChangeInclusion(bool add)
                {
                    int index = rows.SelectedIndex;
                    if (index < 0 || !preview.CanInclude(preview.Rows[index])) return;
                    ulong id = preview.Rows[index].PathId;
                    if (add) included.Add(id);
                    else included.Remove(id);
                    string evidence = details.Text ?? "";
                    rows.ItemsSource = RowTexts();
                    rows.SelectedIndex = index;
                    details.Text = evidence;
                    UpdateInclusion();
                }

                void UpdateInclusion()
                {
                    var row = rows.SelectedIndex >= 0 ? preview.Rows[rows.SelectedIndex] : null;
                    bool eligible = row is not null && preview.CanInclude(row);
                    bool isIncluded = eligible && included.Contains(row!.PathId);
                    include.IsEnabled = eligible && !isIncluded;
                    exclude.IsEnabled = isIncluded;
                    stage.IsEnabled = included.Count != 0;
                    count.Text = DiskUsageDialogsMsg.IncludedCandidates(included.Count);
                }
            }

            async Task InspectAsync(int index)
            {
                var candidate = preview.Rows[index];
                var token = cancellation.Token;
                try
                {
                    var lines = new List<LocalizedText?>();
                    if (candidate.PathId == 0) lines.Add(DiskUsageDialogsMsg.IssueRecordedForText(locations[candidate.RootId]));
                    else
                    {
                        lines.Add(DiskUsageDialogsMsg.RecordedPathText(await PathAsync(candidate.PathId)));
                        if (multipleLocations) lines.Add(DiskUsageDialogsMsg.CapturedLocationText(locations[candidate.RootId]));
                    }
                    var finding = candidate.Finding;
                    if (finding.ContextPath is { } context) lines.Add(DiskUsageDialogsMsg.ContextFolderText(await PathAsync(context)));
                    if (finding.MarkerPath is { } marker) lines.Add(DiskUsageDialogsMsg.ContextRecordText(await PathAsync(marker)));
                    if (finding.AdditionalMarkerPath is { } second) lines.Add(DiskUsageDialogsMsg.ContextRecordText(await PathAsync(second)));
                    if (!token.IsCancellationRequested && rows.SelectedIndex == index) details.Text = Fmt.Lines([.. lines]);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception error) when (error is IOException or InvalidOperationException or ArgumentException)
                {
                    if (!token.IsCancellationRequested && rows.SelectedIndex == index)
                        details.Text = DiskUsageDialogsMsg.RecordedEvidenceUnavailable(ErrorText.ForPeople(error));
                }
                finally
                {
                    if (!token.IsCancellationRequested) inspect.IsEnabled = rows.SelectedIndex >= 0;
                }

                async Task<PathValue> PathAsync(ulong id) => PathValue.Shown(await RecordedPathAsync(id, candidate.RootId, readPath, token));
            }
        }
        using var close = lifetime.Register(() => Dispatcher.UIThread.Post(() => closer.Close(null)));
        lifetime.ThrowIfCancellationRequested();
        try
        {
            var result = await dialogs.ShowCustomAsync(preview.Definition.Title, body,
                [new DialogButton(DiskUsageDialogsMsg.ClosePreview, false, IsDefault: true, IsCancel: true)], closer: closer, resizable: true,
                behavior: new DialogBehavior { SizeKey = "analysis.recipe-preview" });
            return result is ImmutableArray<ulong> paths ? paths : [];
        }
        finally
        {
            cancellation.Cancel();
            if (inspection is not null) await inspection;
        }

        string[] RowTexts() => [.. preview.Rows.Select(row => Fmt.Lines(row.DisplayName, RowEvidence(row)).ToString())];

        LocalizedText RowEvidence(AnalysisRecipeCandidate row) => Fmt.Parts(
            included.Contains(row.PathId) ? DiskUsageDialogsMsg.IncludedForReviewText : null,
            multipleLocations ? shortLocations[row.RootId] : null,
            row.PathId != 0 ? DiskUsageServicesMsg.CapturedEntryText((long)row.PathId) : null,
            DetailAmount(row), row.Finding.Evidence);

        LocalizedText? DetailAmount(AnalysisRecipeCandidate row) => preview.Definition.Recipe switch
        {
            AnalysisMetadataRecipe.UnmeasuredLocations => null,
            AnalysisMetadataRecipe.ManySmallFiles => row.RecordedBytes.Value is { } size ? DiskUsageDialogsMsg.KnownSingleLinkAllocationText(Counted(size)) : null,
            AnalysisMetadataRecipe.AllocationDifference => DiskUsageDialogsMsg.DifferenceOfText(Counted(row.RecordedBytes.Value!.Value)),
            AnalysisMetadataRecipe.LargeExtraData => DiskUsageDialogsMsg.ExtraAllocationOfText(Counted(row.RecordedBytes.Value!.Value)),
            AnalysisMetadataRecipe.LargestFolders when row.RecordedFilePaths is { } count => DiskUsageChartMsg.FilePathsCountText(Counted(count)),
            _ => row.RecordedBytes.Value is { } amount ? DiskSpaceViewModel.Bytes(amount) : DiskUsageDialogsMsg.SizeUnavailableText
        };

        LocalizedText Summary()
        {
            long shown = preview.Rows.Length;
            var unmeasured = DiskUsageDialogsMsg.UnmeasuredCountText(Counted(preview.Unknown));
            var uncertain = DiskUsageDialogsMsg.UncertainCountText(Counted(preview.Unknown));
            var excluded = DiskUsageDialogsMsg.ExcludedCountText(Counted(preview.Excluded));
            long found = Counted(preview.Candidates);
            return preview.Definition.Recipe switch
            {
                AnalysisMetadataRecipe.LargestFolders => Found([DiskUsageDialogsMsg.RankedFoldersText(found), unmeasured, excluded],
                    DiskUsageDialogsMsg.ShowingByMeasureText(preview.Metric, shown)),
                AnalysisMetadataRecipe.AllocationDifference => Found([DiskUsageDialogsMsg.MeasuredDifferencesText(found), uncertain, excluded],
                    DiskUsageDialogsMsg.ShowingByDifferenceText(shown)),
                AnalysisMetadataRecipe.ManySmallFiles => Found([DiskUsageDialogsMsg.FoldersMeetThresholdText(found), DiskUsageDialogsMsg.FoldersNearThresholdText(Counted(preview.Unknown))],
                    DiskUsageDialogsMsg.ShowingBySmallFilesText(shown)),
                AnalysisMetadataRecipe.UnmeasuredLocations => Found([DiskUsageDialogsMsg.IssueRecordsInScopeText(found)], DiskUsageDialogsMsg.ShowingByStateText(shown)),
                AnalysisMetadataRecipe.LargeExtraData when preview.Rows.IsEmpty && preview.Unknown == 0 => LocalizedText.Empty,
                AnalysisMetadataRecipe.LargeExtraData => Found([DiskUsageDialogsMsg.WithExtraAllocationText(found), unmeasured, excluded],
                    DiskUsageDialogsMsg.ShowingByExtraAllocationText(shown), DiskUsageDialogsMsg.SharedFilesMoreNamesText),
                _ when preview.Rows.IsEmpty => Fmt.Sentences(DiskUsageWindowMsg.AsSentenceText(Fmt.Parts(DiskUsageDialogsMsg.CandidatesCountText(found), uncertain, excluded)),
                    DiskUsageDialogsMsg.NoDefiniteCandidatesText),
                _ => Found([DiskUsageDialogsMsg.CandidatesCountText(found), uncertain, excluded],
                    DiskUsageDialogsMsg.ShowingRankedByMeasureText(preview.Metric, shown), DiskUsageDialogsMsg.SharedFilesMoreNamesText)
            };

            LocalizedText Found(LocalizedText?[] counts, params LocalizedText?[] showing) => Fmt.Sentences(
                [DiskUsageWindowMsg.AsSentenceText(Fmt.Parts(counts)), .. preview.Rows.IsEmpty ? [] : showing]);
        }
    }

    internal static async Task<string> RecordedPathAsync(ulong id, string root, Func<ulong, CancellationToken, Task<AnalysisPathMetadata>> readPath,
        CancellationToken cancellation)
    {
        var segments = new Stack<string>();
        int characters = 0;
        for (int depth = 0; depth <= AnalysisLimits.Depth; depth++)
        {
            cancellation.ThrowIfCancellationRequested();
            var path = await readPath(id, cancellation);
            if (path.Id != id || path.RootId != root) throw Fault.New<InvalidDataException>(DiskUsageDialogsMsg.RecordedLocationInconsistentText);
            string name = AnalysisNames.DisplayName(path, 256);
            if (characters + name.Length > 800)
            {
                segments.Push("…");
                return string.Join('/', segments);
            }
            segments.Push(name);
            characters += name.Length + 1;
            if (path.ParentId == 0) return string.Join('/', segments);
            id = path.ParentId;
        }
        throw Fault.New<InvalidDataException>(DiskUsageDialogsMsg.RecordedPathTooDeepText);
    }

    private static TextBlock Text(string value) => new() { Text = value, TextWrapping = TextWrapping.Wrap };
    private static long Counted(UInt128 value) => (long)UInt128.Min(value, long.MaxValue);

    internal static LocalizedText LocationLabel(RootBinding root) => root.Label == root.DisplayLocator
        ? LocalizedText.Of(MessageArg.Name(root.Label, 240))
        : Fmt.Parts(LocalizedText.Of(MessageArg.Name(root.Label, 120)), LocalizedText.Of(MessageArg.Path(PathValue.Shown(root.DisplayLocator), 240)));
}
