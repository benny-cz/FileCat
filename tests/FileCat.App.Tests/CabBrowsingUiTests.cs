using System.Collections;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Archives;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Tests;
using Fixture = FileCat.App.Tests.ArchiveCreationWorkflowTests.Fixture;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.App.Tests;

/// <summary>
/// TESTS.md §4.1: the consumers of the archive read API as the user meets them in the main window, on cabinets. Each
/// consumer is the existing one; a cabinet needs no code of its own there (D-R12).
/// </summary>
public sealed partial class CabBrowsingUiTests
{
    private const string CompareRefusal = "Compare needs two complete listings without read errors. Reread both folders first.";

    [AvaloniaFact]
    public async Task A_control_character_in_a_name_is_shown_as_an_escape()
    {
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        string path = Path.Combine(f.Files, "control.cab");
        File.WriteAllBytes(path, CabFixtures.ControlNames());
        var tab = f.Vm.ActiveTab!;
        await ListingNotesUiTests.Navigate(tab, ArchiveProvider.ForFile(path));
        var list = ListingNotesUiTests.ListOf(f, tab);
        // B:control-names: the bytes 7F and 81 of an unmarked name decode to U+007F and U+0081 (FORMAT.md A.6). The two files
        // hold the first two bytes of the CAB folder of B0.
        byte[] data = CabFixtureInputs.Lines(40000);
        foreach (var (control, content) in new[] { ((char)0x7F, data[0]), ((char)0x81, data[1]) })
        {
            string name = "c" + control + ".txt";
            string escaped = "c" + (char)92 + "u" + ((int)control).ToString("X4", System.Globalization.CultureInfo.InvariantCulture) + ".txt";
            int index = tab.Listing.FindStoreIndex(name);
            Assert.True(index >= 0, name + " is not listed.");
            var row = tab.Listing.Store[index];
            Assert.Equal(name, row.Name);
            Assert.False(row.Has(EntryFlags.Unavailable));

            // The row as drawn: its name through the existing safe-name formatting, the control character as an escape.
            var drawn = Drawn(f, list, index);
            string shown = drawn[ColumnField.Name] + (drawn.TryGetValue(ColumnField.Extension, out var extension) ? "." + extension : "");
            Assert.Equal(escaped, shown);
            Assert.All(drawn.Values, text => Assert.DoesNotContain(control, text));
            // The row as spoken: the same escape, and nothing says it is unavailable.
            string spoken = list.DescribeItem(index);
            Assert.StartsWith(escaped + ", ", spoken, StringComparison.Ordinal);
            Assert.DoesNotContain(control, spoken);
            Assert.DoesNotContain("unavailable", spoken, StringComparison.Ordinal);

            // F3 shows its content.
            var before = ViewerWindow.OpenWindows.ToHashSet();
            try
            {
                Assert.True(tab.Listing.FocusName(name));
                await f.Vm.ExecuteAsync(CommandIds.View);
                await CabUi.Wait(() => ViewerWindow.OpenWindows.Any(view => !before.Contains(view) && view.ReadyForRefresh),
                    () => "No viewer: " + f.Vm.Notification);
                var viewer = Assert.Single(ViewerWindow.OpenWindows, view => !before.Contains(view));
                string text = Encoding.ASCII.GetString([content]);
                await CabUi.Wait(() =>
                {
                    viewer.CaptureRenderedFrame()?.Dispose();
                    return viewer.GetVisualDescendants().OfType<TextViewer>().Any(view => view.IsEffectivelyVisible &&
                        view.GetSelectedOrVisibleText() == text);
                }, () => "Viewer text: " + string.Join(" | ", viewer.GetVisualDescendants().OfType<TextViewer>()
                    .Select(view => view.IsEffectivelyVisible + ":" + view.GetSelectedOrVisibleText())));
            }
            finally
            {
                foreach (var view in ViewerWindow.OpenWindows.Where(view => !before.Contains(view)).ToArray()) view.Close();
            }
        }
    }

    [AvaloniaFact]
    public async Task Quick_view_shows_the_focused_member()
    {
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        var cabinet = ListingNotesUiTests.CopyFixture(f, "Mszip");
        var source = f.Vm.Workspace.Panels[0].ActiveTab!;
        var target = f.Vm.Workspace.Panels[1];
        f.Vm.Workspace.Activate(source.Panel);
        await ListingNotesUiTests.Navigate(source, cabinet);
        Assert.True(source.Listing.FocusName("small.txt"));
        await f.Vm.ExecuteAsync(CommandIds.QuickView);
        Assert.Same(source.Panel, target.QuickViewSource);
        // The target panel's quick view pane: the member's name and its text.
        string expected = Encoding.ASCII.GetString(CabFixtureInputs.Small).TrimEnd('\r', '\n');
        QuickViewPane? pane = null;
        TextViewer? text = null;
        await CabUi.Wait(() =>
        {
            f.Window.CaptureRenderedFrame()?.Dispose();
            pane = f.Window.GetVisualDescendants().OfType<QuickViewPane>().SingleOrDefault(value => value.IsEffectivelyVisible);
            text = pane?.GetVisualDescendants().OfType<TextViewer>().SingleOrDefault(value => value.IsEffectivelyVisible);
            return Title(pane) == "small.txt" && text?.GetSelectedOrVisibleText().TrimEnd('\r', '\n') == expected;
        }, () => $"Quick view: {Title(pane)} | {text?.GetSelectedOrVisibleText()} | " +
            string.Join(" | ", pane?.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text) ?? []));
        Assert.Same(target, pane!.FindAncestorOfType<PanelView>()?.DataContext);

        static string? Title(QuickViewPane? pane) => pane is null ? null
            : ((TextBlock)typeof(QuickViewPane).GetField("_title", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(pane)!).Text;
    }

    [AvaloniaFact]
    public async Task F6_out_of_a_cabinet_is_refused_with_the_existing_text()
    {
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        var cabinet = ListingNotesUiTests.CopyFixture(f, "Mszip");
        byte[] original = File.ReadAllBytes(cabinet.Container!.Path);
        var tab = f.Vm.ActiveTab!;
        // The provider's existing text, with the existing suffix of the Move command (F6).
        const string Expected = "Moving members out of this archive is not supported here. Copy (extract) them with F5. Use F5 to copy instead.";
        await ListingNotesUiTests.Navigate(tab, cabinet);
        Assert.True(tab.Listing.FocusName("small.txt"));
        await Refused();
        // Marked members in a folder of the cabinet: the same.
        await ListingNotesUiTests.Navigate(tab, cabinet.WithPath("bin"));
        tab.Listing.MarkNames(["code.bin", "random.bin"], true);
        await Refused();
        Assert.Equal(original, File.ReadAllBytes(cabinet.Container.Path));

        async Task Refused()
        {
            f.Vm.ClearNotification();
            var availability = f.Vm.GetAvailability(CommandIds.Move);
            Assert.False(availability.Enabled);
            Assert.Equal(Expected, availability.Reason);
            CabUi.Press(f, Key.F6, PhysicalKey.F6);
            await CabUi.Wait(() => f.Vm.Notification is not null, () => CabUi.Screen(f));
            Assert.Equal(Expected, f.Vm.Notification);
            Assert.False(f.Vm.Dialogs.IsOpen);
            Assert.Empty(f.Services.Jobs.Jobs);
        }
    }

    [AvaloniaFact]
    public async Task Unpack_extracts_the_cabinet_under_the_cursor()
    {
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        string cabinet = ListingNotesUiTests.CopyFixture(f, "Mszip").Container!.Path;
        var tab = f.Vm.ActiveTab!;
        await Focus(f, tab, "Mszip.cab");
        Assert.Equal(0, tab.Listing.MarkedCount);
        var (run, output) = await StartUnpack(f);
        await f.Complete(run);
        var job = Assert.Single(f.Services.Jobs.Jobs);
        Assert.Equal(JobKind.Extract, job.Kind);
        Assert.All(job.Request.Sources, item => Assert.Equal(cabinet, item.Parent.Container?.Path));
        await CabUi.Wait(() => job.State.IsFinished(), () => CabUi.Describe(job));
        Assert.Equal(JobState.Completed, job.State);
        Assert.Empty(job.Issues);
        // Every file of M:Mszip, with the bytes of its input (TESTS.md §3.1).
        AssertFiles(MszipFiles(), output);
    }

    [AvaloniaFact]
    public async Task Unpack_asks_before_extracting_a_cabinet_with_a_listing_warning()
    {
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        File.WriteAllBytes(Path.Combine(f.Files, "cut.cab"), CabFixtures.TableCut());
        var tab = f.Vm.ActiveTab!;
        await Focus(f, tab, "cut.cab");
        var (run, output) = await StartUnpack(f);
        // B:table-cut: the existing "Archive warnings" question, with CAB-N-07, before anything is extracted.
        await CabUi.Wait(() => CabUi.Title(f) == "Archive warnings", () => CabUi.Screen(f));
        string warning = CabUiText.Fill("CAB-N-07", [new("detail", "an entry lies outside the file")]);
        Assert.Equal(["“cut.cab” reported these warnings:", warning,
            "Extraction can only use the listed members. Extract them anyway?"], CabUi.Lines(f));
        Assert.Empty(f.Services.Jobs.Jobs);
        f.Click("Extract listed members");
        await f.Complete(run);
        var job = Assert.Single(f.Services.Jobs.Jobs);
        Assert.Equal(JobKind.Extract, job.Kind);
        Assert.StartsWith("Extract listed members of “cut.cab”", job.Request.Description, StringComparison.Ordinal);
        await CabUi.Wait(() => job.State.IsFinished(), () => CabUi.Describe(job));
        Assert.Equal(JobState.Completed, job.State);
        byte[] data = CabFixtureInputs.Lines(40000);
        AssertFiles(new(StringComparer.Ordinal) { ["a.txt"] = data, ["b.txt"] = "bravo"u8.ToArray() }, output);
    }

    [AvaloniaFact]
    public async Task Compare_directories_runs_between_a_cabinet_and_a_folder()
    {
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        await CompareWithExtractedCopy(f, ListingNotesUiTests.CopyFixture(f, "Mszip"), notes: false);
    }

    [AvaloniaFact]
    public async Task Ctrl_PgDn_opens_a_cabinet_under_another_extension()
    {
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        string path = CopyAs(f, "Mszip", "x.bin");
        var tab = f.Vm.ActiveTab!;
        var opened = await OpenBySignature(f, tab, "x.bin");
        Assert.Equal(ArchiveProvider.ForFile(path, ArchiveKind.Cab), opened);
        Assert.Equal(opened, tab.Location);
        Assert.Equal("Cab", tab.Location!.Session);
        Assert.Equal(["bin", "deep", "empty.txt", "exact.bin", "odd.bin", "small.txt", "sparse.bin", "text.txt"], Names(tab));
    }

    [AvaloniaFact]
    public async Task A_restored_tab_and_a_history_entry_inside_a_cabinet_reopen_it()
    {
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        string path = CopyAs(f, "Mszip", "x.bin");
        var tab = f.Vm.ActiveTab!;
        var cabinet = await OpenBySignature(f, tab, "x.bin");
        await ListingNotesUiTests.Navigate(tab, cabinet.WithPath("bin"));
        await ListingNotesUiTests.Navigate(tab, cabinet.WithPath("deep/d1"));

        // The workspace as FileCat saves it: the tab and its history entry hold the session "Cab".
        string json = JsonSerializer.Serialize(f.Vm.Workspace.ToState(null), StateJsonContext.Default.WorkspaceState);
        using (var document = JsonDocument.Parse(json))
        {
            var saved = Assert.Single(document.RootElement.GetProperty("Panels").EnumerateArray()
                .SelectMany(panel => panel.GetProperty("Tabs").EnumerateArray()),
                state => state.GetProperty("Location").GetProperty("p").GetString() == "deep/d1");
            AssertCab(saved.GetProperty("Location"));
            AssertCab(Assert.Single(saved.GetProperty("BackHistory").EnumerateArray(),
                entry => entry.GetProperty("p").GetString() == "bin"));

            void AssertCab(JsonElement location)
            {
                Assert.Equal("Cab", location.GetProperty("v").GetString());
                Assert.Equal(path, location.GetProperty("c").GetProperty("p").GetString());
            }
        }

        // Loaded again, with nothing of the cabinet kept open: the tab lists the same directory, and Back reopens the other.
        f.Services.Archives.Release(path);
        f.Vm.Workspace.LoadState(JsonSerializer.Deserialize(json, StateJsonContext.Default.WorkspaceState));
        tab = f.Vm.ActiveTab!;
        await CabUi.Wait(() => tab.Location == cabinet.WithPath("deep/d1") && tab.Listing.State == ListingState.Complete,
            () => $"{tab.Location} {tab.Listing.State} {tab.Banner}");
        Assert.Equal(["d2"], Names(tab));
        f.Services.Archives.Release(path);
        Assert.True(tab.CanGoBack);
        tab.GoBack();
        await CabUi.Wait(() => tab.Location == cabinet.WithPath("bin") && tab.Listing.State == ListingState.Complete,
            () => $"{tab.Location} {tab.Listing.State} {tab.Banner}");
        Assert.Equal(["code.bin", "random.bin"], Names(tab));
        Assert.Equal("Cab", tab.Location!.Session);
    }

    // ---- A note reaches the panel, and Unpack only to say why an archive has no members (D-R12, D-R16) ----------------

    [AvaloniaTheory]
    [InlineData("notes-all")]
    [InlineData("set-notes")]
    public async Task Unpack_of_a_cabinet_with_notes_asks_nothing(string fixture)
    {
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        string cabinet = WriteWithNotes(f, fixture);
        // The cabinet has its notes and no warning.
        var shown = f.Vm.Workspace.Panels[1].ActiveTab!;
        await ListingNotesUiTests.Navigate(shown, ArchiveProvider.ForFile(cabinet));
        Assert.NotEmpty(shown.Listing.Notes);
        Assert.Empty(shown.Listing.Issues);

        var tab = f.Vm.Workspace.Panels[0].ActiveTab!;
        await Focus(f, tab, Path.GetFileName(cabinet));
        var (run, output) = await StartUnpack(f);
        // No question follows the prompt: the command ends without another answer.
        await f.Complete(run);
        Assert.Null(CabUi.Title(f));
        var job = Assert.Single(f.Services.Jobs.Jobs);
        Assert.Equal(JobKind.Extract, job.Kind);
        await CabUi.Handled(f, job);
        Assert.Equal(JobState.Completed, job.State);
        Assert.Empty(job.Issues);
        AssertFiles(NotesFiles(), output);
        // No notice shows a note.
        string[] notes = NoteTexts();
        Assert.DoesNotContain(f.Vm.RecentNotifications, notice => notes.Any(note => notice.Message.Contains(note, StringComparison.Ordinal)));
    }

    [AvaloniaTheory]
    [InlineData("notes-all")]
    [InlineData("set-notes")]
    public async Task Compare_directories_accepts_a_listing_with_notes(string fixture)
    {
        using var f = await Fixture.Open(nativeWindowsOriginMarks: true);
        await CompareWithExtractedCopy(f, ArchiveProvider.ForFile(WriteWithNotes(f, fixture)), notes: true);
    }

    // ---- Helpers ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// Ctrl+PgDn on <paramref name="name"/> in the tab's folder: "Enter folder or archive", which opens a file whose name is
    /// not an archive's by its content. Returns the location it opened, a cabinet with the session "Cab".
    /// </summary>
    internal static async Task<Location> OpenBySignature(Fixture f, TabViewModel tab, string name)
    {
        await Focus(f, tab, name);
        var expected = ArchiveProvider.ForFile(Path.Combine(tab.Location!.Path, name), ArchiveKind.Cab);
        CabUi.Press(f, Key.PageDown, PhysicalKey.PageDown, RawInputModifiers.Control);
        await CabUi.Wait(() => tab.Location == expected && tab.Listing.State == ListingState.Complete,
            () => $"{tab.Location} {tab.Listing.State} {f.Vm.Notification}");
        return expected;
    }

    /// <summary>Lists the tab's folder again and puts the cursor on <paramref name="name"/>.</summary>
    internal static async Task Focus(Fixture f, TabViewModel tab, string name)
    {
        f.Vm.Workspace.Activate(tab.Panel);
        tab.Listing.Refresh();
        await CabUi.Wait(() => tab.Listing.State == ListingState.Complete && !tab.Listing.IsRefreshing &&
            tab.Listing.FindStoreIndex(name) >= 0, () => $"{tab.Location} {tab.Listing.State}");
        Assert.True(tab.Listing.FocusName(name));
    }

    private static string CopyAs(Fixture f, string fixture, string name)
    {
        string target = Path.Combine(f.Files, name);
        File.Copy(Path.Combine(CabUiText.RepositoryRoot, "tests", "FileCat.Core.Tests", "TestData", "Archives",
            $"FileCat.Cab.{fixture}.cab"), target);
        return target;
    }

    private static string[] Names(TabViewModel tab) => Enumerable.Range(0, tab.Listing.VisibleCount).Select(tab.Listing.GetVisible)
        .Where(row => row.Kind != EntryKind.Parent).Select(row => row.Name).Order(StringComparer.Ordinal).ToArray();

    /// <summary>
    /// B:notes-all (TESTS.md §4.1, WP-R3), or from WP-R4 B:set-notes, whose first cabinet is the one returned: signed, with
    /// legacy names, notes CAB-N-03, CAB-N-05 and CAB-N-06, for the set first CAB-N-01, and no warning.
    /// </summary>
    private static string WriteWithNotes(Fixture f, string fixture)
    {
        if (fixture == "notes-all")
        {
            string path = Path.Combine(f.Files, "notes.cab");
            File.WriteAllBytes(path, CabFixtures.NotesAll());
            return path;
        }
        byte[][] set = CabFixtures.SetNotes(fixture);
        for (int part = 0; part < set.Length; part++) File.WriteAllBytes(Path.Combine(f.Files, $"{fixture}.{part + 1}.cab"), set[part]);
        return Path.Combine(f.Files, $"{fixture}.1.cab");
    }

    /// <summary>The files of B:notes-all and of B:set-notes, the same names (cafe with U+00E9; U+00C0 U+00AF) and bytes.</summary>
    private static Dictionary<string, byte[]> NotesFiles() => new(StringComparer.Ordinal)
    {
        ["caf" + (char)0xE9 + ".txt"] = [5], [(char)0xC0 + "" + (char)0xAF + ".txt"] = [6], ["d/one"] = [7], ["d/two"] = [8],
    };

    /// <summary>Every note these fixtures can report (CAB-N-06w where a route for cabinets is composed).</summary>
    private static string[] NoteTexts() =>
    [
        CabUiText.Fill("CAB-N-01", [new("count", 2)]), CabUiText.Text("CAB-N-03"), CabUiText.Text("CAB-N-05"),
        CabUiText.Text("CAB-N-06"), CabUiText.Text("CAB-N-06w"),
    ];

    /// <summary>The files of M:Mszip and the bytes of their inputs (TESTS.md §3.1, recipe "Mszip").</summary>
    private static Dictionary<string, byte[]> MszipFiles()
    {
        var inputs = CabFixtureInputs.All().ToDictionary(input => input.Name, input => input.Bytes, StringComparer.Ordinal);
        return new(StringComparer.Ordinal)
        {
            ["text.txt"] = inputs["text.txt"], ["small.txt"] = inputs["small.txt"], ["bin/code.bin"] = inputs["code.bin"],
            ["bin/random.bin"] = inputs["random.bin"], ["deep/d1/d2/d3/keep.txt"] = inputs["repeat.txt"],
            ["sparse.bin"] = inputs["sparse.bin"], ["empty.txt"] = inputs["empty.txt"], ["exact.bin"] = inputs["exact.bin"],
            ["odd.bin"] = inputs["odd.bin"],
        };
    }

    private static void AssertFiles(Dictionary<string, byte[]> expected, string folder)
    {
        var actual = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(
            file => Path.GetRelativePath(folder, file).Replace(Path.DirectorySeparatorChar, '/'), File.ReadAllBytes, StringComparer.Ordinal);
        Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), actual.Keys.Order(StringComparer.Ordinal));
        foreach (var (name, bytes) in expected) Assert.True(bytes.AsSpan().SequenceEqual(actual[name]), name + " differs.");
    }

    /// <summary>Unpack (Alt+F9) of the archive under the cursor, into a new folder; returns the command and that folder.</summary>
    private static async Task<(Task Run, string Output)> StartUnpack(Fixture f)
    {
        string output = Path.Combine(f.Root, "unpacked");
        var run = f.Vm.ExecuteAsync(CommandIds.Unpack);
        await CabUi.Wait(() => f.Button("Unpack") is not null, () => CabUi.Screen(f));
        f.Window.UpdateLayout();
        Assert.Single(f.Window.GetVisualDescendants().OfType<TextBox>(),
            control => AutomationProperties.GetName(control)?.StartsWith("Unpack ", StringComparison.Ordinal) == true).Text = output;
        // One archive: not into a folder of its own.
        Assert.False(Assert.Single(f.Window.GetVisualDescendants().OfType<CheckBox>(),
            control => (control.Content as string)?.StartsWith("Separate folder", StringComparison.Ordinal) == true).IsChecked);
        f.Click("Unpack");
        return (run, output);
    }

    /// <summary>
    /// The cabinet in the first panel, its root extracted (as F5 copies it) into a folder shown in the second panel, and
    /// "Compare directories" (Ctrl+F10 without subfolders) from the first: it runs and marks nothing.
    /// </summary>
    private static async Task CompareWithExtractedCopy(Fixture f, Location cabinet, bool notes)
    {
        var left = f.Vm.Workspace.Panels[0].ActiveTab!;
        var right = f.Vm.Workspace.Panels[1].ActiveTab!;
        await ListingNotesUiTests.Navigate(left, cabinet);
        Assert.Empty(left.Listing.Issues);
        Assert.Equal(notes, left.Listing.Notes.Count > 0);
        string copy = Directory.CreateDirectory(Path.Combine(f.Root, "copy")).FullName;
        var sources = Enumerable.Range(0, left.Listing.Store.Count).Select(left.Listing.GetItemRef)
            .Where(item => item.Kind != EntryKind.Parent).ToArray();
        var extract = f.Services.Jobs.Submit(new JobRequest { Kind = JobKind.Extract, Sources = sources, Destination = Location.FileSystem(copy) });
        await CabUi.Handled(f, extract, left, right);
        Assert.Equal(JobState.Completed, extract.State);
        await ListingNotesUiTests.Navigate(right, Location.FileSystem(copy));
        Assert.Empty(right.Listing.Issues);

        f.Vm.Workspace.Activate(left.Panel);
        f.Vm.ClearNotification();
        var run = f.Vm.ExecuteAsync(CommandIds.CompareDirectories);
        await CabUi.Wait(() => f.Button("Compare") is not null || run.IsCompleted, () => CabUi.Screen(f));
        Assert.NotEqual(CompareRefusal, f.Vm.Notification);
        Assert.Equal("Compare directories", CabUi.Title(f));
        f.Click("Compare");
        await f.Complete(run);
        Assert.Equal("The folders match.", f.Vm.Notification);
        Assert.DoesNotContain(f.Vm.RecentNotifications, notice => notice.Message == CompareRefusal);
        Assert.Equal(0, left.Listing.MarkedCount);
        Assert.Equal(0, right.Listing.MarkedCount);
        Assert.Contains(": 0 differ · 0 only left · 0 only right · ", left.ComparisonLabel, StringComparison.Ordinal);
        Assert.DoesNotContain("could not be compared", left.ComparisonLabel, StringComparison.Ordinal);
        Assert.Equal(left.ComparisonLabel, right.ComparisonLabel);
    }

    /// <summary>The texts the list drew in the row of <paramref name="storeIndex"/> in its last frame, by column.</summary>
    private static Dictionary<ColumnField, string> Drawn(Fixture f, FileListControl list, int storeIndex)
    {
        f.Window.CaptureRenderedFrame()?.Dispose();
        const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var columns = (ColumnSpec[])typeof(FileListControl).GetField("_columns", Fields)!.GetValue(list)!;
        var cells = (IDictionary)typeof(FileListControl).GetField("_renderedCells", Fields)!.GetValue(list)!;
        var drawn = new Dictionary<ColumnField, string>();
        foreach (DictionaryEntry pair in cells)
        {
            var (_, column) = ((int, int))pair.Key;
            var cell = pair.Value!;
            if ((int)cell.GetType().GetProperty("StoreIndex")!.GetValue(cell)! != storeIndex) continue;
            drawn[columns[column].Field] = (string)cell.GetType().GetProperty("Text")!.GetValue(cell)!;
        }
        Assert.True(drawn.ContainsKey(ColumnField.Name), "The row was not drawn.");
        return drawn;
    }
}
