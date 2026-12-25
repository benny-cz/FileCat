using Avalonia.Automation;
using Avalonia.Controls;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.Core.Analysis;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    [Technical]
    private const string GrowthRecipeQuery = "change:growing AND delta>0";
    private static readonly AnalysisRecipeDefinition GrowthRecipe = new(AnalysisMetadataRecipe.GrowthSinceAnalysis, "growth-since-analysis", 1,
        DiskUsageWindowMsg.GrowthSinceSavedText, DiskUsageWindowMsg.GrowthRuleText,
        DiskUsageWindowMsg.GrowthLimitationsText);

    private static Border CreateGrowthInsight()
    {
        var action = new Button { Content = DiskUsageWindowMsg.ViewObservedGrowth };
        var host = new Border { Child = action };
        AutomationProperties.SetName(host, GrowthRecipe.Title);
        return host;
    }

    private static void SetGrowthInsightAvailability(Border host, AnalysisComparisonCompatibility? compatibility, bool ready)
    {
        bool comparable = compatibility?.ComparableValues == true;
        ((Button)host.Child!).IsEnabled = comparable && ready;
        host.Focusable = !comparable || !ready;
        // The frame's tag keeps which of the three helps it shows, so an unchanged one is not set again.
        int shown = !ready ? 0 : !comparable ? 1 : 2;
        if (Equals(host.Tag, shown)) return;
        host.Tag = shown;
        string detail = !ready ? DiskUsageWindowMsg.WaitCapturedComparisonToFinish : !comparable
            ? DiskUsageWindowMsg.GrowthNeedsCompatibleRecordedScopesPolicies
            : Fmt.Sentences(GrowthRecipe.Rule, GrowthRecipe.Limitations);
        AutomationProperties.SetHelpText(host, detail);
        AutomationProperties.SetHelpText((Button)host.Child, detail);
        ToolTip.SetTip(host, new RichTip(GrowthRecipe.Title, detail: detail));
    }
}
