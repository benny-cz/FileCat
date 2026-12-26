using FileCat.Core.Compare;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.Core.Tests;

public sealed class PanelHighlightMatcherTests
{
    private static PanelHighlightRule Rule(string name, string glob = "", string kind = "Any", string attribute = "None") =>
        new()
        {
            Id = "rule-" + Guid.NewGuid().ToString("N"), Name = name, Kind = kind, Glob = glob,
            Attribute = attribute, NameColor = "#123456",
        };

    [Fact]
    public void First_enabled_rule_wins_and_parent_rows_never_match()
    {
        var disabled = Rule("disabled", "*.zip"); disabled.Enabled = false;
        var first = Rule("archives", "*.zip", "File");
        var later = Rule("compressed", attribute: "Compressed");
        var matcher = new PanelHighlightMatcher([disabled, first, later], NameKey.Exact);
        Assert.Same(first, matcher.FirstMatch(new EntryData("backup.zip", EntryKind.File) { Flags = EntryFlags.Compressed }));
        Assert.Same(later, matcher.FirstMatch(new EntryData("notes.txt", EntryKind.File) { Flags = EntryFlags.Compressed }));
        Assert.Null(matcher.FirstMatch(new EntryData("..", EntryKind.Parent) { Flags = EntryFlags.Compressed }));
    }

    [Fact]
    public void Unknown_name_rule_skips_name_conditions_but_known_positive_attributes_can_match()
    {
        var byName = Rule("name", "*.zip");
        var byAttribute = Rule("compressed", attribute: "Compressed");
        var matcher = new PanelHighlightMatcher([byName, byAttribute], nameKey: null);
        Assert.Null(matcher.FirstMatch(new EntryData("backup.zip", EntryKind.File)));
        Assert.Same(byAttribute, matcher.FirstMatch(new EntryData("backup.zip", EntryKind.File)
            { Flags = EntryFlags.Compressed }));
    }

    [Fact]
    public void Glob_uses_folder_name_rules_and_question_matches_one_Unicode_scalar()
    {
        var folding = Rule("folded", "STRASSE-?.TXT");
        var exact = new PanelHighlightMatcher([folding], NameKey.Exact);
        var wide = new PanelHighlightMatcher([folding], NameKey.Wide);
        var item = new EntryData("straße-😀.txt", EntryKind.File);
        Assert.Null(exact.FirstMatch(item));
        Assert.Same(folding, wide.FirstMatch(item));
        Assert.Null(wide.FirstMatch(new EntryData("straße-😀😀.txt", EntryKind.File)));
    }

    [Fact]
    public void Extension_and_kind_require_a_file_and_follow_folder_case_rule()
    {
        var rule = Rule("logs", kind: "File"); rule.Extension = ".LOG";
        Assert.Null(new PanelHighlightMatcher([rule], NameKey.Exact)
            .FirstMatch(new EntryData("today.log", EntryKind.File)));
        Assert.Same(rule, new PanelHighlightMatcher([rule], NameKey.Wide)
            .FirstMatch(new EntryData("today.log", EntryKind.File)));
        Assert.Null(new PanelHighlightMatcher([rule], NameKey.Wide)
            .FirstMatch(new EntryData("today.log", EntryKind.Directory)));
    }

    [Fact]
    public void Names_above_the_render_bound_do_not_run_a_user_pattern()
    {
        var rule = Rule("all", "*");
        Assert.Null(new PanelHighlightMatcher([rule], NameKey.Exact)
            .FirstMatch(new EntryData(new string('a', 1025), EntryKind.File)));
    }
}
