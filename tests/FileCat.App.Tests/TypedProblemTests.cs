using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Edit;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Core.Verification;
using FileCat.Platform.Windows;
using FileCat.Tests;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.Tests;

/// <summary>
/// Problems that the desktop app tells apart by a value and not by the words of their message (<c>CONVERSION_RULES.md</c> §5).
/// A decision is made under a pseudo-language: no text that it could read is English there.
/// </summary>
public sealed class TypedProblemTests
{
    private const string Pseudo = "qps-ploc";

    // ---- T-07: a refused copy of an edited file that the person can save by another choice -------------------------------

    [Fact]
    public void T07_Consumer_decides_by_the_value()
    {
        using var language = Loc.UseForTest(Pseudo);

        Assert.True(MainViewModel.SaysHowToSave(EditSaveRefusal.NewNameNeeded()));
        Assert.True(MainViewModel.SaysHowToSave(EditSaveRefusal.NewNameNeeded(new IOException("The file exists."))));
        Assert.True(MainViewModel.SaysHowToSave(EditSaveRefusal.OtherLocationNeeded()));
        // The same words without the value are any other failure.
        Assert.False(MainViewModel.SaysHowToSave(new IOException(EditSaveRefusal.NewNameNeeded().Message)));
        Assert.False(MainViewModel.SaysHowToSave(new NotSupportedException(EditSaveRefusal.OtherLocationNeeded().Message)));
        Assert.False(MainViewModel.SaysHowToSave(new UnauthorizedAccessException()));
    }

    // ---- T-14: which part of a saved filter is wrong ------------------------------------------------------------------

    public static TheoryData<string, string, string, string?> FaultyFilters() => new()
    {
        { "= *.txt", nameof(FilterDefinitionField.Name), "", "“= *.txt”: expected name = mask, with a name of letters, digits, - or _." },
        { "docs = *.txt\nmy docs = *.md", nameof(FilterDefinitionField.Name), "my docs",
            "“my docs = *.md”: expected name = mask, with a name of letters, digits, - or _." },
        { "docs = *.txt\npictures = *.png\nDOCS = *.md", nameof(FilterDefinitionField.Name), "DOCS", "The saved filter “DOCS” is defined twice." },
        // What the mask's own reader says follows the filter's name.
        { "docs = *.txt\nall = @docs;@gone", nameof(FilterDefinitionField.Mask), "all", null },
        { "docs = *.txt\nopen = \"*.md", nameof(FilterDefinitionField.Mask), "open", null },
    };

    [Theory]
    [MemberData(nameof(FaultyFilters))]
    public void T14_Producer_sets_the_value(string text, string field, string filter, string? message)
    {
        SettingsDialog.ParseSavedFilters(text, out var problem);

        Assert.NotNull(problem);
        Assert.Equal((field, filter), (problem.Field.ToString(), problem.Filter));
        if (message is not null) Assert.Equal(message, problem.Text);
        else Assert.StartsWith($"Saved filter “{filter}”: ", problem.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void T14_Producer_reports_no_problem_for_filters_that_can_be_saved()
    {
        var filters = SettingsDialog.ParseSavedFilters("# comment\n\ndocs = *.txt;*.md\nall = @docs;*.png", out var problem);

        Assert.Null(problem);
        Assert.Equal([("docs", "*.txt;*.md"), ("all", "@docs;*.png")], filters.Select(filter => (filter.Name, filter.Mask)));
    }

    [AvaloniaTheory]
    [InlineData("my docs", "*.md", nameof(FilterDefinitionField.Name))]
    [InlineData("KEPT", "*.md", nameof(FilterDefinitionField.Name))]
    [InlineData("open", "@gone", nameof(FilterDefinitionField.Mask))]
    public void T14_Consumer_decides_by_the_value(string name, string mask, string part)
    {
        using var language = Loc.UseForTest(Pseudo);
        var editor = new SavedFiltersEditor([new SavedFilter { Name = "kept", Mask = "*.txt" }, new SavedFilter { Name = name, Mask = mask },
            new SavedFilter { Name = "last", Mask = "*.log" }]);

        Assert.False(editor.TryGet(out _, out LocalizedText? error, out var field));

        Assert.NotNull(error);
        bool isName = part == nameof(FilterDefinitionField.Name);
        Assert.Equal(isName ? SettingsMsg.FilterNameBox : SettingsMsg.FilterMaskBox, AutomationProperties.GetName(field));
        // The faulty filter is the selected one: the box holds its text.
        Assert.Equal(isName ? name : mask, field.Text);
    }

    // ---- T-16: what a verified file's text says beside its outcome ------------------------------------------------------

    [Theory]
    [InlineData(VerificationFindingKind.FolderNotFile, "a folder, not a file", "it is a folder, not a file")]
    [InlineData(VerificationFindingKind.NotThereAnyMore, "missing", "it is not there any more")]
    [InlineData(VerificationFindingKind.OutcomeOnly, "missing", "it is missing")]
    [InlineData(VerificationFindingKind.None, "missing", "it is missing")]
    public void T16_Consumer_decides_by_the_value(VerificationFindingKind kind, string word, string sentence)
    {
        // The words of another result, so that a decision by the text would be wrong.
        var file = new VerifiedFile(null, "it", VerifiedOutcome.Missing, LocalizedText.Rendered("a folder, not a file, not there any more")) { FindingKind = kind };
        using var language = Loc.UseForTest(Pseudo);

        Assert.Equal((word, sentence), (VerificationResultsDialog.Word(file).ToEnglish(), VerificationResultsDialog.Describe(file).ToEnglish()));
    }

    // ---- T-20: what FileCat advises when it cannot save its state -------------------------------------------------------

    [Fact]
    public void T20_Consumer_decides_by_the_value()
    {
        var paths = AppPaths.Resolve(overrideRoot: Path.Combine(Path.GetTempPath(), "filecat-save-advice"));
        using var language = Loc.UseForTest(Pseudo);

        var advice = AppServices.LocalStateVolumeRepairAdvice(paths, StateSaveRefusal.UnverifiedVolume());
        Assert.Equal(advice, AppServices.LocalStateVolumeRepairAdvice(paths, StateSaveRefusal.UnboundEcryptfs()));
        // Only Linux has the choice that the advice names.
        Assert.Equal(OperatingSystem.IsLinux(), advice is not null);
        if (advice is not null)
        {
            Assert.Contains("--data <directory>", advice.ToEnglish(), StringComparison.Ordinal);
            Assert.Contains(paths.SettingsDirectory, advice.ToEnglish(), StringComparison.Ordinal);
        }
        // The same words without the value ask for nothing.
        Assert.Null(AppServices.LocalStateVolumeRepairAdvice(paths, new IOException(StateSaveRefusal.UnverifiedVolume().Message)));
    }

    // ---- T-51 and T-13: which part of a highlight rule is wrong ---------------------------------------------------------

    [AvaloniaTheory]
    [InlineData(nameof(PanelHighlightRule.Name), "a/b")]
    [InlineData(nameof(PanelHighlightRule.Kind), "Drive")]
    [InlineData(nameof(PanelHighlightRule.Attribute), "Sparse")]
    [InlineData(nameof(PanelHighlightRule.Glob), "a/b*")]
    [InlineData(nameof(PanelHighlightRule.Extension), "txt")]
    [InlineData(nameof(PanelHighlightRule.NameColor), "blue")]
    [InlineData(nameof(PanelHighlightRule.IconColor), "blue")]
    [InlineData(nameof(PanelHighlightRule.BackgroundColor), "blue")]
    public void T51_Consumer_decides_by_the_value(string part, string value)
    {
        var good = new PanelHighlightRule { Id = "rule-" + new string('1', 32), Name = "Good", Glob = "*.txt", NameColor = "#1B1B1B" };
        var faulty = new PanelHighlightRule { Id = "rule-" + new string('2', 32), Name = "Faulty", Glob = "*.md", NameColor = "#1B1B1B" };
        Assert.Empty(AppearanceCustomizationPolicy.ValidRule(good).Problem);
        Assert.Empty(AppearanceCustomizationPolicy.ValidRule(faulty).Problem);
        typeof(PanelHighlightRule).GetProperty(part)!.SetValue(faulty, value);
        using var language = Loc.UseForTest(Pseudo);
        var editor = new PanelRulesEditor(new AppearanceCustomization { HighlightRules = [good, faulty] }, () => { });

        Assert.False(editor.TryGet(out LocalizedText problem, out Control field));

        Assert.Equal(AppearanceCustomizationPolicy.ValidRule(faulty).Problem, problem);
        Assert.Equal(part switch
        {
            nameof(PanelHighlightRule.Name) => SettingsMsg.RuleNameBox(faulty.Name),
            nameof(PanelHighlightRule.Kind) => SettingsMsg.RuleKindBox(faulty.Name),
            nameof(PanelHighlightRule.Attribute) => SettingsMsg.RuleAttributeBox(faulty.Name),
            nameof(PanelHighlightRule.Glob) => SettingsMsg.RuleGlobBox(faulty.Name),
            nameof(PanelHighlightRule.Extension) => SettingsMsg.RuleExtensionBox(faulty.Name),
            nameof(PanelHighlightRule.NameColor) => SettingsMsg.RuleNameColorBox(faulty.Name),
            nameof(PanelHighlightRule.IconColor) => SettingsMsg.RuleIconColorBox(faulty.Name),
            _ => SettingsMsg.RuleRowColorBox(faulty.Name),
        }, AutomationProperties.GetName(field));
    }

    // ---- §4.8: whether a listing that failed can be repaired by signing in ----------------------------------------------

    [Fact]
    public void A_share_that_denied_access_is_told_by_the_failure_and_not_by_its_words()
    {
        const string Share = @"\\server\share";
        var folder = Location.FileSystem(Share + @"\folder\deeper");
        using var language = Loc.UseForTest(Pseudo);

        Exception[] denied =
        [
            // Windows words these in its own language.
            new UnauthorizedAccessException("Der Zugriff auf den Pfad wurde verweigert."),
            new IOException("Přístup byl odepřen.", unchecked((int)0x80070005)),
            new NetworkAuthenticationRequiredException(Share, 1326),
        ];
        foreach (var failure in denied)
        {
            Assert.Equal(Share, MainViewModel.DeniedShare(folder, failure));
            Assert.Equal(@"\\server", MainViewModel.DeniedShare(new Location(Schemes.Network, @"\\server"), failure));
            // A folder of this computer has nobody to sign in to.
            Assert.Null(MainViewModel.DeniedShare(Location.FileSystem(Path.GetTempPath()), failure));
        }

        // The word alone decides nothing.
        Assert.Null(MainViewModel.DeniedShare(folder, new IOException("The device denied access to the medium.", unchecked((int)0x80070015))));
        Assert.Null(MainViewModel.DeniedShare(folder, new DirectoryNotFoundException("denied")));
        Assert.Null(MainViewModel.DeniedShare(folder, null));
        Assert.Null(MainViewModel.DeniedShare(null, denied[0]));
    }
}
