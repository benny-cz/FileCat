using System.Collections.Immutable;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Avalonia.Threading;
using FileCat.App.Messages;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

internal static class AnalysisSavedRecipeDialog
{
    /// <summary>A filter as a person types it; the filter language is the same in every language.</summary>
    [Technical] private const string FilterExample = "ext=zip size>=500MiB";

    internal sealed record Choice(AnalysisSavedRecipe? Recipe)
    {
        internal bool Create => Recipe is null;
    }

    internal static async Task<Choice?> ChooseAsync(IDialogService dialogs, ImmutableArray<AnalysisSavedRecipe> recipes,
        CancellationToken cancellation)
    {
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(Text(recipes.IsEmpty ? DiskUsageDialogsMsg.NoSavedFilters : DiskUsageDialogsMsg.ChooseSavedFilter));
        var closer = new DialogCloser();
        if (!recipes.IsEmpty)
        {
            var choices = new ListBox { ItemsSource = recipes, MaxHeight = 220,
                ItemTemplate = new FuncDataTemplate<AnalysisSavedRecipe>((recipe, _) => Text(recipe is null ? "" :
                    Fmt.Parts(LocalizedText.Of(MessageArg.Name(recipe.Name, 120)), LocalizedText.Of(MessageArg.Text(recipe.Query, 400))))) };
            ScrollViewer.SetHorizontalScrollBarVisibility(choices, ScrollBarVisibility.Disabled);
            AutomationProperties.SetName(choices, DiskUsageDialogsMsg.SavedFiltersList);
            var preview = new Button { Content = DiskUsageDialogsMsg.PreviewSavedFilter, IsEnabled = false };
            choices.SelectionChanged += (_, _) => preview.IsEnabled = choices.SelectedItem is AnalysisSavedRecipe;
            preview.Click += (_, _) =>
            {
                if (choices.SelectedItem is AnalysisSavedRecipe selected) closer.Close(new Choice(selected));
            };
            body.Children.Add(choices);
            body.Children.Add(preview);
        }
        using var close = cancellation.Register(() => Dispatcher.UIThread.Post(() => closer.Close(null)));
        cancellation.ThrowIfCancellationRequested();
        return await dialogs.ShowCustomAsync(DiskUsageDialogsMsg.SavedRecipes, body,
            [new(DialogContractsMsg.Close, false, IsDefault: true, IsCancel: true), new(DiskUsageDialogsMsg.CreateSavedFilter, new Choice(Recipe: null))], closer: closer) as Choice;
    }

    internal static async Task<AnalysisSavedRecipe?> CreateAsync(IDialogService dialogs, SessionIdentity identity,
        ImmutableArray<RootBinding> roots, AnalysisMetric metric, string queryText, CancellationToken cancellation)
    {
        var name = new TextBox { MaxLength = 120, PlaceholderText = DiskUsageDialogsMsg.RecipeName };
        var query = new TextBox { MaxLength = AnalysisLimits.QueryBytes, Text = queryText, PlaceholderText = DiskUsageDialogsMsg.ExampleFilter(FilterExample) };
        var caseSensitive = new CheckBox { Content = DiskUsageWindow2Msg.CaseSensitive };
        var locations = new ListBox { ItemsSource = roots.Where(root => root.Disposition == AnalysisRootDisposition.Active).ToArray(),
            SelectionMode = SelectionMode.Multiple, MaxHeight = 160,
            ItemTemplate = new FuncDataTemplate<RootBinding>((root, _) => Text(root is null ? "" : AnalysisRecipeDialog.LocationLabel(root))) };
        ScrollViewer.SetHorizontalScrollBarVisibility(locations, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(name, DiskUsageDialogsMsg.SavedRecipeName);
        AutomationProperties.SetName(query, DiskUsageDialogsMsg.SavedRecipeFilter);
        AutomationProperties.SetName(locations, DiskUsageDialogsMsg.LocationsForSavedRecipe);
        var error = Text("");
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Polite);
        var save = new Button { Content = DiskUsageDialogsMsg.SaveAndPreviewFilter, IsEnabled = false };
        var body = new StackPanel { Spacing = 8, Children =
        {
            Text(DiskUsageDialogsMsg.SaveFilterExplanation),
            name, query, caseSensitive, Text(DiskUsageDialogsMsg.ChooseCapturedLocations), locations, error, save
        } };
        var closer = new DialogCloser();
        void Ready()
        {
            save.IsEnabled = !string.IsNullOrWhiteSpace(name.Text) && !string.IsNullOrWhiteSpace(query.Text) && locations.SelectedItems?.Count > 0;
            error.Text = "";
        }
        name.TextChanged += (_, _) => Ready();
        query.TextChanged += (_, _) => Ready();
        locations.SelectionChanged += (_, _) => Ready();
        save.Click += (_, _) =>
        {
            if (!save.IsEnabled) return;
            var selected = locations.SelectedItems!.Cast<RootBinding>().Select(root => root.Id).ToImmutableArray();
            try
            {
                var recipe = AnalysisSavedRecipe.Create(Guid.NewGuid(), name.Text!.Trim(), identity, roots,
                    selected, query.Text!.Trim(), caseSensitive.IsChecked == true, metric);
                closer.Close(recipe);
            }
            catch (Exception failure) when (failure is FormatException or OverflowException or InvalidDataException)
            { error.Text = ErrorText.ForPeople(failure); }
        };
        using var close = cancellation.Register(() => Dispatcher.UIThread.Post(() => closer.Close(null)));
        cancellation.ThrowIfCancellationRequested();
        return await dialogs.ShowCustomAsync(DiskUsageDialogsMsg.SaveCustomRecipe, body, [new(DialogContractsMsg.Close, false, IsDefault: true, IsCancel: true)],
            initialFocus: name, closer: closer, resizable: true,
            behavior: new DialogBehavior { SizeKey = "analysis.saved-recipe" }) as AnalysisSavedRecipe;
    }

    private static TextBlock Text(string value) => new() { Text = value, TextWrapping = TextWrapping.Wrap };
}
