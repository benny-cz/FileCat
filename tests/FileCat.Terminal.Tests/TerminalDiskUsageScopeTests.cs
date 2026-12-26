using System.Runtime.InteropServices;
using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

/// <summary>
/// The terminal's disk usage keeps a finished analysis on Esc and discards it only when asked (M-27); its scope line leads
/// with the total and coverage and keeps the path's end (M-28); it counts only the scope's own issues, with the rest as
/// elsewhere (M-29); and a hard-link group sorts by size with its members marked as shared (M-30).
/// </summary>
public sealed class TerminalDiskUsageScopeTests
{
    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int HardLink(string existing, string link);

    private static string Row(string frame, int row) => frame.Split('\n')[row];

    private static void Analyze(TerminalSessionFixture fixture, string shown)
    {
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains(shown, StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("D");
        // Done, and its table drawn: "Done" shows before the table is built, and keys wait for the table.
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done:", StringComparison.Ordinal) &&
            frame.Contains("Share", StringComparison.Ordinal)), fixture.Frame());
    }

    [Fact]
    public void Escape_keeps_the_analysis_for_D_the_issues_list_returns_to_the_table_and_X_discards_after_asking()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("usage-keep");
        File.WriteAllBytes(Path.Join(fixture.Source, "one.bin"), new byte[4000]);
        File.WriteAllBytes(Path.Join(fixture.Source, "two.bin"), new byte[1000]);
        Analyze(fixture, "two.bin");
        string done = Row(fixture.Frame(), 1);

        // Esc returns to the panels, which show their focused item's line and no disk-usage hint (M-31); D shows the same
        // analysis at once, its "Done … in" line unchanged.
        fixture.Key("Escape");
        Assert.Contains("ACTIVE", fixture.Frame(), StringComparison.Ordinal);
        Assert.Equal("", fixture.Session!.StatusForTests);
        fixture.Key("D");
        string again = fixture.Frame();
        Assert.Contains("DISK USAGE", again, StringComparison.Ordinal);
        Assert.Equal(done, Row(again, 1));

        // Esc in the issues list shows the table again, not the panels.
        fixture.Key("I");
        Assert.Contains("not read or not entered", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        string table = fixture.Frame();
        Assert.Contains("Share", table, StringComparison.Ordinal);
        Assert.Contains("one.bin", table, StringComparison.Ordinal);

        // X asks; another key keeps the analysis, Y discards it, and D then reads the folder again.
        fixture.Key("X");
        Assert.Contains("Discard this analysis? Y discards it", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("N");
        Assert.Contains("The analysis is kept.", fixture.Frame(), StringComparison.Ordinal);
        Assert.Equal(done, Row(fixture.Frame(), 1));
        fixture.Key("X");
        fixture.Key("Y");
        string panels = fixture.Frame();
        Assert.Contains("ACTIVE", panels, StringComparison.Ordinal);
        Assert.Contains("The analysis was discarded", panels, StringComparison.Ordinal);
        fixture.Key("D");
        Assert.DoesNotContain("The analysis as it was read", fixture.Frame(), StringComparison.Ordinal);
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done:", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void The_scope_line_keeps_the_folder_name_total_and_coverage_in_a_deep_folder()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        if (Environment.UserName == "root") { Assert.Skip("Root reads any folder."); return; }
        using var fixture = new TerminalSessionFixture("usage-deep");
        string[] chain = ["projects", "alpha-service", "src", "main", "resources", "localized-assets",
            "very-long-folder-name-number-one", "another-quite-long-folder-name", "leaf"];
        string deepest = Path.Join([fixture.Source, .. chain]);
        Directory.CreateDirectory(deepest);
        File.WriteAllBytes(Path.Join(deepest, "data.bin"), new byte[20_000]);
        string locked = Path.Join(fixture.Source, "locked");
        Directory.CreateDirectory(locked);
        File.SetUnixFileMode(locked, UnixFileMode.None);
        try
        {
            Analyze(fixture, "projects");
            foreach (string name in chain)
            {
                fixture.Key("Enter");
                Assert.True(fixture.WaitFor(frame => Row(fixture.Frame(200, 24), 2).EndsWith("/" + name, StringComparison.Ordinal) ||
                    Row(fixture.Frame(200, 24), 2).EndsWith("  " + name, StringComparison.Ordinal)), fixture.Frame(200, 24));
            }
            Assert.Contains("data.bin", fixture.Frame(), StringComparison.Ordinal);
            foreach (var (width, height) in new[] { (60, 18), (80, 24) })
            {
                string scope = Row(fixture.Frame(width, height), 2);
                Assert.EndsWith("/leaf", scope, StringComparison.Ordinal);
                Assert.Contains("KiB", scope, StringComparison.Ordinal);
                Assert.Contains("(+1 elsewhere)", scope, StringComparison.Ordinal);
            }
        }
        finally { File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
    }

    [Fact]
    public void Coverage_counts_the_scopes_own_issues_and_the_rest_as_elsewhere()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        if (Environment.UserName == "root") { Assert.Skip("Root reads any folder."); return; }
        using var fixture = new TerminalSessionFixture("usage-coverage");
        string projects = Path.Join(fixture.Source, "projects");
        Directory.CreateDirectory(projects);
        File.WriteAllBytes(Path.Join(projects, "code.bin"), new byte[50_000]);
        string locked = Path.Join(fixture.Source, "locked");
        Directory.CreateDirectory(locked);
        File.SetUnixFileMode(locked, UnixFileMode.None);
        Directory.CreateSymbolicLink(Path.Join(fixture.Source, "link-a"), fixture.Destination);
        File.CreateSymbolicLink(Path.Join(fixture.Source, "link-b"), Path.Join(projects, "code.bin"));
        try
        {
            Analyze(fixture, "projects");
            Assert.True(fixture.WaitFor(frame => Row(frame, 2).Contains("1 not read  2 not entered", StringComparison.Ordinal)),
                fixture.Frame());
            Assert.DoesNotContain("elsewhere", Row(fixture.Frame(), 2), StringComparison.Ordinal);
            Assert.StartsWith("> ", fixture.Frame().Split('\n').First(line => line.Contains("projects/", StringComparison.Ordinal)),
                StringComparison.Ordinal);
            fixture.Key("Enter");
            Assert.True(fixture.WaitFor(frame => frame.Contains("code.bin", StringComparison.Ordinal)), fixture.Frame());
            string scope = Row(fixture.Frame(120, 24), 2);
            Assert.DoesNotContain("not read", scope, StringComparison.Ordinal);
            Assert.DoesNotContain("not entered", scope, StringComparison.Ordinal);
            Assert.Contains("(+3 elsewhere)", scope, StringComparison.Ordinal);
        }
        finally { File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
    }

    [Fact]
    public void A_hard_link_group_sorts_by_its_size_and_its_members_are_marked_shared()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("usage-hard-links");
        File.WriteAllBytes(Path.Join(fixture.Source, "a-large.bin"), new byte[3 << 20]);
        File.WriteAllBytes(Path.Join(fixture.Source, "hard-a.bin"), new byte[1 << 20]);
        Assert.Equal(0, HardLink(Path.Join(fixture.Source, "hard-a.bin"), Path.Join(fixture.Source, "hard-b.bin")));
        File.WriteAllBytes(Path.Join(fixture.Source, "small.bin"), new byte[10_000]);
        Analyze(fixture, "small.bin");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Shared hard-linked files", StringComparison.Ordinal)), fixture.Frame());
        string frame = fixture.Frame(100, 24);
        int large = frame.IndexOf("a-large.bin", StringComparison.Ordinal), group = frame.IndexOf("(Shared hard-linked files)", StringComparison.Ordinal),
            small = frame.IndexOf("small.bin", StringComparison.Ordinal);
        Assert.True(large >= 0 && large < group && group < small, frame);
        string member = frame.Split('\n').First(line => line.Contains("hard-a.bin", StringComparison.Ordinal));
        Assert.Contains(" H hard-a.bin (1.0 MiB shared)", member, StringComparison.Ordinal);
        Assert.Contains("0 B", member, StringComparison.Ordinal);
        Assert.DoesNotContain(" H ", frame.Split('\n').First(line => line.Contains("small.bin", StringComparison.Ordinal)), StringComparison.Ordinal);
    }
}
