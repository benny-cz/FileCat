using System.IO.Compression;
using FileCat.Core.Commands;
using FileCat.Core.Resources;

namespace FileCat.Terminal.Tests;

public sealed class TerminalActionsTests
{
    [Fact]
    public void Plain_C_lists_local_actions_and_Enter_uses_the_existing_properties_route()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("actions-local");
        File.WriteAllText(Path.Join(fixture.Source, "one.txt"), "one");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("one.txt", StringComparison.Ordinal)));
        fixture.Key("End");
        fixture.Key("C");
        string menu = fixture.Frame();
        Assert.Contains("FILECAT / ACTIONS", menu, StringComparison.Ordinal);
        Assert.Contains("Read local entry properties", menu, StringComparison.Ordinal);
        // What A opens here, not another system's review (L-64).
        Assert.Contains("Read local entry properties / mode and ACLs", menu, StringComparison.Ordinal);
        Assert.DoesNotContain("Linux mode review", menu, StringComparison.Ordinal);
        Assert.Contains("Review copy to TARGET", menu, StringComparison.Ordinal);
        // F3, F4, X, H, I, A; Enter dispatches the same A route as the panel key.
        for (int i = 0; i < 5; i++) fixture.Key("Down");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("PROPERTIES / LOCAL ENTRY", StringComparison.Ordinal) &&
            frame.Contains("3 bytes", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        Assert.Contains("ACTIVE", fixture.Frame(), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void Archive_actions_offer_extraction_and_hide_local_Trash()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("actions-archive");
        string archive = Path.Join(fixture.Source, "pack.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("inside.txt");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("inside");
        }
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("pack.zip", StringComparison.Ordinal)));
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("inside.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("C");
        string menu = fixture.Frame();
        Assert.Contains("Review extraction to TARGET", menu, StringComparison.Ordinal);
        Assert.DoesNotContain("Review move to Trash", menu, StringComparison.Ordinal);
        Assert.DoesNotContain("Read local entry properties", menu, StringComparison.Ordinal);
        // The archive's own plain keys, which type while the command line stays open.
        var entries = fixture.Session!.ActionsForTests;
        Assert.Contains(entries, entry => entry.Key == "F" && entry.Title.Contains("Find", StringComparison.Ordinal));
        Assert.Contains(entries, entry => entry.Key == "I");
        Assert.Contains(entries, entry => entry.Key == "W");
        Assert.DoesNotContain(entries, entry => entry.Key is "T" or "M" or "=" or "V");
        fixture.Key("Escape");
        Assert.Empty(fixture.Journals());
    }

    /// <summary>A session over a folder with one item of every kind a plain key is for, a name search, two tabs and history.</summary>
    private static TerminalPanelHarness Everything()
    {
        var harness = new TerminalPanelHarness();
        string sub = Path.Join(harness.Source, "sub");
        Directory.CreateDirectory(sub);
        File.WriteAllBytes(Path.Join(sub, "disk.img"), new byte[4096]);
        File.WriteAllText(Path.Join(sub, "one.txt"), "one");
        File.WriteAllText(Path.Join(sub, "two.txt"), "two");
        File.WriteAllText(Path.Join(sub, "SHA256SUMS"), "");
        harness.Start();
        harness.Session.CanSuspend = () => true;
        harness.Session.HomeForTests = harness.Destination;
        // Into sub and back, so there is a way forward; in it, back and forward: history on both sides of a third folder.
        Directory.CreateDirectory(Path.Join(sub, "deeper"));
        harness.Focus("sub");
        harness.Key("Enter");
        harness.Focus("deeper");
        harness.Key("Enter");
        Assert.True(harness.Wait(_ => harness.Session.PanelLocationForTests(0)?.Path.EndsWith("deeper", StringComparison.Ordinal) == true &&
            harness.Session.ActiveListingReady), harness.Frame());
        // A second tab of this folder; the first one, stepped back into sub, has a folder before it and one after it.
        harness.Key("T", KeyMods.Ctrl);
        Assert.True(harness.Wait(frame => frame.Contains("2/2", StringComparison.Ordinal)), harness.Frame());
        harness.Type(",[");
        harness.Focus("one.txt");
        harness.Type("Sone");
        harness.Key("Enter");
        Assert.Equal("Panels", harness.Stack);
        return harness;
    }

    private static IReadOnlyList<(string Key, string Title)> Menu(TerminalPanelHarness harness)
    {
        harness.Key("G", KeyMods.Ctrl);
        Assert.Equal("Panels > Actions", harness.Stack);
        var entries = harness.Session.ActionsForTests;
        harness.Key("Escape");
        Assert.Equal("Panels", harness.Stack);
        return entries;
    }

    [Fact]
    public void Ctrl_G_opens_the_menu_on_the_panels_and_Key_capture_says_so()
    {
        using var harness = new TerminalPanelHarness();
        File.WriteAllText(Path.Join(harness.Source, "one.txt"), "one");
        harness.Start();
        Assert.True(harness.Wait(frame => frame.Contains("one.txt", StringComparison.Ordinal)), harness.Frame());
        harness.Key("G", KeyMods.Ctrl);
        Assert.Equal("Panels > Actions", harness.Stack);
        Assert.Contains("FILECAT / ACTIONS", harness.Frame(), StringComparison.Ordinal);
        harness.Type("key capture");
        harness.Key("Enter");
        harness.Key("G", KeyMods.Ctrl);
        Assert.Contains("panel: " + CommandIds.ContextMenu, harness.Frame(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_key_file_that_gives_Ctrl_G_to_another_command_keeps_that_command()
    {
        using var harness = new TerminalPanelHarness();
        File.WriteAllText(Path.Join(harness.Source, "one.txt"), "one");
        // The chord's shared command gives it up first, as for any chord a key file moves.
        File.WriteAllText(Path.Join(harness.Settings, TerminalKeyOverrides.FileName),
            "{ \"" + CommandIds.ApplyCommand + "\": [], \"" + CommandIds.NewTab + "\": [\"Ctrl+G\"] }");
        harness.Start();
        Assert.True(harness.Wait(frame => frame.Contains("one.txt", StringComparison.Ordinal)), harness.Frame());
        harness.Key("G", KeyMods.Ctrl);
        Assert.Equal("Panels", harness.Stack);
        Assert.True(harness.Wait(frame => frame.Contains("2/2", StringComparison.Ordinal)), harness.Frame());
    }

    [Fact]
    public void Every_plain_key_that_acts_on_the_panels_has_an_entry_in_the_menu()
    {
        using var harness = Everything();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        // With something to paste and to unmark, on each kind of file; the entries a file does not have are the others'.
        harness.Key("C", KeyMods.Ctrl);
        harness.Key("Insert");
        foreach (string name in new[] { "one.txt", "disk.img", "SHA256SUMS" })
        {
            harness.Focus(name);
            keys.UnionWith(Menu(harness).Select(entry => entry.Key));
        }
        int suspends = 0;
        harness.Session.SuspendRequested += () => suspends++;
        // What a panel key can change; not the whole screen, where file details and the free space arrive on their own.
        (string, string, Location?, string?, int, string?) State() => (harness.Stack, harness.Session.StatusForTests,
            harness.Session.PanelLocationForTests(0), harness.Session.FocusedNameForTests, suspends,
            string.Join("   ", (harness.Frame().Split('\n').FirstOrDefault(line => line.Contains(" marked", StringComparison.Ordinal)) ?? "")
                .Split("   ").Take(2)));
        var missing = new List<string>();
        for (char c = '!'; c <= '~'; c++)
        {
            // A capital is its letter's command, and C is this menu.
            if (char.IsAsciiLetterUpper(c) || c == 'c') continue;
            harness.Focus("two.txt");
            var before = State();
            harness.Type(c.ToString());
            var after = State();
            // An action that needs its path allowed runs when that was read, off the loop, and the hex editor opens when it has read
            // the file; on a busy machine after the next key.
            Assert.True(harness.Wait(_ => !harness.Session.StatusForTests.StartsWith("Checking", StringComparison.Ordinal) &&
                !harness.Session.StatusForTests.StartsWith("Opening", StringComparison.Ordinal)), harness.Frame());
            if (after == before) after = State();
            string key = char.ToUpperInvariant(c).ToString();
            // Windows answers E and Z with why they are not available there.
            if (after != before && !keys.Contains(key) && !(OperatingSystem.IsWindows() && c is 'e' or 'z'))
                missing.Add($"{key}: {before} -> {after}");
            for (int i = 0; i < 4 && harness.Stack != "Panels"; i++) { harness.Frame(); harness.Key("Escape"); }
            Assert.Equal("Panels", harness.Stack);
            // Esc also closes the quick view; a key that showed another tab or folder is taken back by its opposite.
            harness.Key("Escape");
            if (c is ',' or '.' or '[' or ']' or '~')
                harness.Type(c switch { ',' => ".", '.' => ",", ']' or '~' => "[", _ => "]" });
        }
        Assert.True(missing.Count == 0, "No menu entry for: " + string.Join(Environment.NewLine, missing));
    }

    [Theory]
    [InlineData("next tab", "Tab 2/2")]
    [InlineData("previous tab", "Tab 2/2")]
    [InlineData("back in this", "Back to ")]
    [InlineData("forward in this", "Forward to ")]
    [InlineData("invert the marks", "Inverted the marks of the files")]
    [InlineData("scan this disk image", "Reading the volumes of", "disk.img")]
    [InlineData("suspend", "")]
    public void An_entry_without_a_key_of_its_own_runs_its_command(string filter, string status, string focus = "one.txt")
    {
        using var harness = Everything();
        bool suspended = false;
        harness.Session.SuspendRequested += () => suspended = true;
        harness.Focus(focus);
        harness.Key("G", KeyMods.Ctrl);
        harness.Type(filter);
        harness.Key("Enter");
        Assert.Equal("Panels", harness.Stack);
        Assert.Equal(filter == "suspend", suspended);
        Assert.Contains(status, harness.Session.StatusForTests, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("mark files by", "MarkMask", "Mark files >")]
    [InlineData("unmark files by", "MarkMask", "Unmark files >")]
    [InlineData("sort by name", "Sort", "ORDER / ACTIVE PANEL")]
    [InlineData("compare the active and", "CompareForm", "COMPARE")]
    [InlineData("new empty file", "CreateItem", "FILE")]
    [InlineData("selection by rules", "BulkRename", "RENAME")]
    [InlineData("interrupted hex", "HexRecoveryList", "HEX")]
    public void An_entry_opens_its_page(string filter, string page, string shown)
    {
        using var harness = Everything();
        harness.Key("G", KeyMods.Ctrl);
        harness.Type(filter);
        harness.Key("Enter");
        Assert.Equal(page, harness.Stack);
        Assert.Contains(shown, harness.Frame(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_registry_menu_opens_with_Ctrl_G_and_reads_the_key_again()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Registry browsing requires Windows."); return; }
        using var harness = new TerminalPanelHarness();
        harness.Start();
        harness.Key("L", KeyMods.Ctrl);
        harness.Key("U", KeyMods.Ctrl);
        harness.Session.OnPaste("reg:HKCU");
        harness.Key("Enter");
        Assert.True(harness.Wait(_ => harness.Session.PanelLocationForTests(0)?.Scheme == Schemes.Registry &&
            harness.Session.ActiveListingReady), harness.Frame());
        var entries = Menu(harness);
        Assert.Contains(entries, entry => entry.Key == "O");
        Assert.Contains(entries, entry => entry.Key == "*");
        Assert.DoesNotContain(entries, entry => entry.Key is "Y" or "W" or "F" or "M" or "=");
        harness.Key("G", KeyMods.Ctrl);
        harness.Type("key again");
        harness.Key("Enter");
        Assert.Contains("Reading this Registry key again", harness.Session.StatusForTests, StringComparison.Ordinal);
    }
}
