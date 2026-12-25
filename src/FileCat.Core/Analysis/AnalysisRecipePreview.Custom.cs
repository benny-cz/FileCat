using System.Collections.Immutable;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Analysis;

internal sealed partial class AnalysisRecipePreviews
{
    private readonly AnalysisSavedRecipe.ScopedFilter? _saved;
    private readonly bool _stale;

    internal AnalysisRecipePreviews(AnalysisSavedRecipe recipe, ImmutableArray<RootBinding> roots, SessionIdentity identity,
        AnalysisFreshness freshness)
    {
        _saved = recipe.CompileFor(identity, roots);
        _stale = freshness != AnalysisFreshness.Observed;
        _rootIds = recipe.RootIds;
        Metric = recipe.PresentationMetric == AnalysisMetric.Files ? AnalysisMetric.FileSize : recipe.PresentationMetric;
        string query = AnalysisNames.Display(recipe.Query, 640);
        _definition = new(AnalysisMetadataRecipe.CustomFilter, "custom-filter", 1, AnalysisNames.Value(AnalysisNames.Display(recipe.Name, 120)),
            recipe.CaseSensitive ? AnalysisMsg.SavedFilterCaseSensitiveText(query) : AnalysisMsg.SavedFilterCaseInsensitiveText(query),
            AnalysisMsg.OnlyDefiniteMatchesAppearText);
    }

    private AnalysisRecipeFinding EvaluateSaved(AnalysisNode node, AnalysisObject? obj, AnalysisMeasurement measured,
        AnalysisMeasurement allocation, Func<ulong, AnalysisNode?> readPath)
    {
        if (!node.IncludedByPolicy || node.MetadataState == MeasurementState.Excluded || node.Cloud == true)
            return new(AnalysisRecipeMatch.Excluded);
        var path = NeedsRelativePath ? RelativePath(node, readPath) : "";
        var state = node.MetadataState == MeasurementState.Known ? measured.State : node.MetadataState;
        var item = new AnalysisFilterItem(node, obj, path ?? "", allocation, Stale: _stale,
            Unreadable: node.MetadataState == MeasurementState.Failed || state == MeasurementState.Failed,
            ActiveState: state, RelativePathTextAvailable: path is not null);
        return _saved!.Evaluate(item) switch
        {
            AnalysisTruth.True when node.MetadataState == MeasurementState.Known => new(AnalysisRecipeMatch.Candidate, AnalysisMsg.RecordedMetadataMatchesSavedFilterText),
            AnalysisTruth.False => new(AnalysisRecipeMatch.NoMatch),
            _ => new(AnalysisRecipeMatch.Unknown)
        };
    }

    private static string? RelativePath(AnalysisNode node, Func<ulong, AnalysisNode?> readPath)
    {
        var parts = new Stack<string>();
        int characters = 0;
        while (node.ParentId != 0)
        {
            if (parts.Count >= AnalysisLimits.Depth) throw Fault.New<InvalidDataException>(AnalysisMsg.RecipePathExceedsCapturedDepthLimitText);
            characters += node.Name.Length + 1;
            if (characters > AnalysisLimits.LocatorBytes / 2 || !AnalysisRawNames.HasLosslessText(node)) return null;
            parts.Push(node.Name);
            var parent = readPath(node.ParentId);
            if (parent is null || parent.RootId != node.RootId || parent.Kind != AnalysisKind.Directory || parent.Id != node.ParentId)
                return null;
            node = parent;
        }
        return string.Join('/', parts);
    }
}
