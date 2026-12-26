using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Operations;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal.Tests;

/// <summary>
/// L-59 and L-65: the server transfer review and Bulk Rename show their choices in words, never as enum names.
/// </summary>
public sealed class TerminalLabelsP3Tests
{
    [Theory]
    [InlineData(ConflictPolicy.Ask, "Ask")]
    [InlineData(ConflictPolicy.Skip, "Skip")]
    [InlineData(ConflictPolicy.Replace, "Replace")]
    [InlineData(ConflictPolicy.ReplaceIfNewer, "Replace if newer")]
    [InlineData(ConflictPolicy.KeepBothRenameIncoming, "Keep both, rename incoming")]
    [InlineData(ConflictPolicy.KeepBothRenameExisting, "Keep both, rename existing")]
    public void Conflict_rules_read_as_words(ConflictPolicy policy, string label) =>
        Assert.Equal(label, RemoteMsg.ConflictRule(policy));

    [Fact]
    public void Every_conflict_rule_and_case_choice_has_a_label_of_its_own()
    {
        var rules = Enum.GetValues<ConflictPolicy>().Select(RemoteMsg.ConflictRule).ToArray();
        Assert.Equal(rules.Length, rules.Distinct().Count());
        // No label is an enum name run together, such as "KeepBothRenameIncoming".
        Assert.All(rules, label => Assert.False(!label.Contains(' ') && label.Skip(1).Any(char.IsUpper), label));
        var cases = Enum.GetValues<RenameCase>().Select(value => LocalTerminalSession.CaseLabel(value).ToString()).ToArray();
        Assert.Equal(cases.Length, cases.Distinct().Count());
        Assert.DoesNotContain("FirstUpper", cases);
        Assert.Equal("First letter upper", LocalTerminalSession.CaseLabel(RenameCase.FirstUpper).ToString());
    }

    [Fact]
    public void Bulk_rename_shows_the_case_choice_in_words()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("bulk-rename-case-label");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "A");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
        fixture.Key("End");
        fixture.Session!.OnKey(new KeyChord("Space", KeyMods.None), " ");
        fixture.Key("M");
        Assert.True(fixture.WaitFor(frame => frame.Contains("BULK RENAME", StringComparison.Ordinal)), fixture.Frame());
        string frame = fixture.Frame(100, 30);
        Assert.Contains("As typed", frame, StringComparison.Ordinal);
        Assert.DoesNotContain("Unchanged", frame, StringComparison.Ordinal);
        // Down and Up move between the fields, as Tab and Shift+Tab do (L-65): typing after Down lands in Extension.
        fixture.Key("Down");
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("md");
        Assert.True(fixture.WaitFor(text => text.Contains("a.md", StringComparison.Ordinal)), fixture.Frame(100, 30));
        fixture.Key("Up");
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("b");
        Assert.True(fixture.WaitFor(text => text.Contains("b.md", StringComparison.Ordinal)), fixture.Frame(100, 30));
        fixture.Key("Escape");
    }

    [Fact]
    public void A_conflicts_keys_keep_cancel_named_at_sixty_columns()
    {
        LinuxX64Lanes.Require("Replacing an existing file");
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("decision-keys-60");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "source");
        File.WriteAllText(Path.Join(fixture.Destination, "a.txt"), "target");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        fixture.Key("F12");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Waiting for your decision", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.Equal("Panels > Operations > Decision", fixture.Stack);
        // Every key the conflict takes is named at 60 columns, Cancel job last (L-57).
        string row = fixture.Frame(60, 18).Split('\n').Single(line => line.StartsWith("Enter Skip", StringComparison.Ordinal));
        Assert.EndsWith("C Cancel job", row.TrimEnd(), StringComparison.Ordinal);
        Assert.Contains("R Replace", row, StringComparison.Ordinal);
        fixture.Key("S");
    }

    [Fact]
    public void Below_60_by_18_key_capture_names_its_own_way_back()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("capture-small");
        File.WriteAllText(Path.Join(fixture.Source, "a.bin"), "a");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.bin"), fixture.Frame());
        fixture.Key("F1");
        fixture.Key("K");
        Assert.True(fixture.WaitFor(frame => frame.Contains("KEY CAPTURE", StringComparison.Ordinal)), fixture.Frame());
        // Key capture records Esc and F10 as keys and leaves on a second Esc: the notice says that, not "F10 Exit" (L-64).
        string small = fixture.Frame(50, 14);
        Assert.Contains("Esc twice Back", small, StringComparison.Ordinal);
        Assert.DoesNotContain("F10 Exit", small, StringComparison.Ordinal);
        fixture.Key("Escape");
        fixture.Key("Escape");
        Assert.True(fixture.WaitFor(frame => frame.Contains("KEY ATLAS", StringComparison.Ordinal)), fixture.Frame());
        // Elsewhere Esc goes back and F10 exits, as the notice says: Operations waits behind it below 60 x 18.
        fixture.Key("Escape");
        fixture.Key("F12");
        Assert.Equal("Panels > Operations", fixture.Stack);
        Assert.Contains("Esc Back   F10 Exit", fixture.Frame(50, 14), StringComparison.Ordinal);
    }

    [Fact]
    public void A_status_that_names_a_path_shows_each_escape_once()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("status-once");
        string folder = Path.Join(fixture.Source, "back\\slash");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Join(folder, "inner.txt"), "x");
        fixture.Start();
        Assert.True(fixture.WaitListed("slash"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("inner.txt", StringComparison.Ordinal)), fixture.Frame());
        // A tab of its own: the status names the folder as the location row does, the name's '\' escaped once (H-17),
        // where the message was escaped again as it was drawn and read back\\\\slash.
        fixture.Key("T", KeyMods.Ctrl);
        Assert.StartsWith("Opened tab 2/2", fixture.Session!.StatusForTests, StringComparison.Ordinal);
        string status = Assert.Single(fixture.Frame(220, 24).Split('\n'), row => row.Contains("Opened tab 2/2", StringComparison.Ordinal));
        Assert.Contains(@"back\\slash", status, StringComparison.Ordinal);
        Assert.DoesNotContain(@"back\\\\slash", status, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(70)]
    [InlineData(120)]
    public void The_ACL_key_row_says_what_each_remove_key_removes(int width)
    {
        foreach (bool folder in new[] { false, true })
        foreach (bool defaults in new[] { false, true })
        foreach (bool access in new[] { false, true })
        {
            string row = LocalTerminalSession.LinuxAclKeyRow(width, captured: true, folder, folder && defaults, access);
            Assert.True(TerminalText.Width(row) <= width, row);
            // "Remove" is always "Remove access" or "Remove default" (L-64).
            Assert.DoesNotMatch(@"\bRemove\b(?! (access|default))", row);
            if (access) Assert.Contains("U Remove access", row, StringComparison.Ordinal);
            if (folder && defaults) Assert.Contains("X Remove default", row, StringComparison.Ordinal);
        }
        Assert.True(TerminalText.Width(LocalTerminalSession.LinuxAclKeyRow(width, captured: false, true, true, true)) <= width);
    }
}
