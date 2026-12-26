using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using FileCat.App.Controls;
using FileCat.App.Views;
using FileCat.Screenshots;

namespace FileCat.Rendering.Tests;

/// <summary>The layout report of the screenshot tool: small windows with one fault each, and exactly that fault reported.</summary>
public sealed class LayoutReportTests
{
    private const string Long = "A sentence that is a good deal longer than the place it stands in";

    [AvaloniaFact]
    public void Flags_trimmed_text()
    {
        var bare = new TextBlock { Text = Long, Width = 90, TextTrimming = TextTrimming.CharacterEllipsis };
        var explained = new TextBlock { Text = Long, Width = 90, TextTrimming = TextTrimming.CharacterEllipsis };
        ToolTip.SetTip(explained, "All of it: " + Long);
        var fits = new TextBlock { Text = "Short", Width = 90, TextTrimming = TextTrimming.CharacterEllipsis };
        var picture = Of(new StackPanel { HorizontalAlignment = HorizontalAlignment.Left, Children = { bare, explained, fits } });

        Assert.Equal([["trimmed"], ["trimmed"], []], picture.Texts.Select(text => text.Flags));
        Assert.Equal([false, true, false], picture.Texts.Select(text => text.FullTextInTooltip));
        Assert.All(picture.Texts.Take(2), text => Assert.True(text.Needs > 200 && text.Bounds[2] == 90 && text.Lines == 1));
    }

    [AvaloniaFact]
    public void Flags_text_cut_by_an_ancestor()
    {
        Border Frame(Control inside) => new() { Width = 100, Height = 30, ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Center, Child = inside };
        TextBlock Line() => new() { Text = Long, Width = 500 };
        var cut = Frame(new Canvas { Children = { Line() } });
        // What a scroll viewer hides can be reached; what it cannot scroll to is cut like anywhere else.
        var scrolled = Frame(new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Content = Line() });
        var stuck = Frame(new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = Line() });
        var tall = new TextBlock { Text = "One\nTwo\nThree", Height = 20 };
        var picture = Of(new StackPanel { Children = { cut, scrolled, stuck, tall } });

        // The last block leaves out two of its lines.
        Assert.Equal([["clipped"], [], ["clipped"], ["clipped"]], picture.Texts.Select(text => text.Flags));

        // A title drawn beyond the control's own edge is cut there, unless the control's own scroll bar brings it back.
        Drawing Narrow() => new() { Width = 40, ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Center };
        var scrolling = Narrow();
        scrolling.Add(new ScrollBar { Orientation = Orientation.Horizontal });
        var drawn = Of(new StackPanel { Children = { Narrow(), scrolling } });
        Assert.Equal([["clipped"], []], drawn.Texts.Where(text => text.Kind == LayoutText.Message).Select(text => text.Flags));
    }

    [AvaloniaFact]
    public void Leaves_out_what_a_place_bar_keeps_on_its_menu()
    {
        var bar = new PlaceBarPanel { Width = 200, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (string name in new[] { "First", "Second", "Third", "More" }) bar.Children.Add(new TextBlock { Text = name, Width = 80 });
        var picture = Of(bar);
        Assert.Equal(["First", "More"], picture.Texts.Select(text => text.Text));
        Assert.All(picture.Texts, text => Assert.Empty(text.Flags));
    }

    [AvaloniaFact]
    public void Flags_a_break_inside_a_word()
    {
        double word = Width("international");
        // The control is wide enough for the word, but its padding leaves the line too little room.
        var broken = new TextBlock { Width = word + 10, Padding = new Thickness(10, 0), TextWrapping = TextWrapping.Wrap, Text = "international" };
        var whole = new TextBlock { Width = word + 10, TextWrapping = TextWrapping.Wrap, Inlines = [new Run("Very inter"), new Run("national")] };
        // A word wider than its control has to break, and a hyphen is a place to break at.
        var wide = new TextBlock { Width = word / 2, TextWrapping = TextWrapping.Wrap, Text = "international" };
        var hyphen = new TextBlock { Width = word + 10, TextWrapping = TextWrapping.Wrap, Text = "international-international" };
        var picture = Of(new StackPanel { HorizontalAlignment = HorizontalAlignment.Left, Children = { broken, whole, wide, hyphen } });

        Assert.All(picture.Texts, text => Assert.True(text.Lines > 1, text.Text + " stands on one line."));
        Assert.Equal([["brokenWord"], [], [], []], picture.Texts.Select(text => text.Flags));
    }

    [AvaloniaFact]
    public void Flags_overlapping_text_controls()
    {
        Grid Row(double width) => new()
        {
            Width = width, HorizontalAlignment = HorizontalAlignment.Left,
            Children = { new TextBlock { Text = "At the left end" }, new TextBlock { Text = "At the right end", HorizontalAlignment = HorizontalAlignment.Right } },
        };
        // The second row has room for both, although the first block is as wide as the row.
        var picture = Of(new StackPanel { Children = { Row(Width("At the left end") + 20), Row(400) } });
        Assert.Equal([["overlap"], ["overlap"], [], []], picture.Texts.Select(text => text.Flags));

        // A label over a button without a text of its own, and the same button under a notification, which lies over it on purpose.
        Button Icon() => new() { Width = 40, Height = 30, HorizontalAlignment = HorizontalAlignment.Left };
        var label = Of(new Grid { Height = 30, Children = { Icon(), new TextBlock { Text = "Label" } } });
        Assert.Equal(["overlap"], Assert.Single(label.Texts).Flags);
        var note = Of(new Grid { Height = 30, Children = { Icon(), new Border { Classes = { "notification" }, Child = new TextBlock { Text = "Note" } } } });
        Assert.Empty(Assert.Single(note.Texts).Flags);

        // A strip shows instead of what it covers, if one cannot see through it and nothing of the other text looks out.
        IReadOnlyList<string>[] Strip(IBrush? background, double width) => [.. Of(new Grid
        {
            Children = { new TextBlock { Text = "Status of the list" }, new Border { Background = background, Width = width, HorizontalAlignment = HorizontalAlignment.Left, Child = new TextBlock { Text = "Search" } } },
        }).Texts.Select(text => text.Flags)];
        Assert.Equal([[], []], Strip(Brushes.White, 300));
        Assert.Equal([["overlap"], ["overlap"]], Strip(Brushes.White, 60));
        Assert.Equal([["overlap"], ["overlap"]], Strip(new SolidColorBrush(Colors.White, 0.5), 300));
        Assert.Equal([["overlap"], ["overlap"]], Strip(null, 300));

        // The links of the path line lie over a text box that keeps its own text to itself.
        TextBox Box(double opacity)
        {
            var box = new TextBox { Text = "typed", Height = 30 };
            box.TemplateApplied += (_, e) => e.NameScope.Find<TextPresenter>("PART_TextPresenter")!.Opacity = opacity;
            return box;
        }
        IEnumerable<string> LinkOver(double opacity) => Of(new Grid { Height = 30, Children = { Box(opacity), new TextBlock { Text = "Link" } } }).Texts.Single(text => text.Text == "Link").Flags;
        Assert.Empty(LinkOver(0));
        Assert.Equal(["overlap"], LinkOver(1));
    }

    [AvaloniaFact]
    public void Flags_text_outside_the_window()
    {
        var beside = new TextBlock { Text = "Half out" };
        Canvas.SetLeft(beside, 380);
        var picture = Of(new Canvas { Children = { new TextBlock { Text = "Inside" }, beside } });
        Assert.Equal([[], ["offWindow"]], picture.Texts.Select(text => text.Flags));

        // A popup is a window of its own: its edge cuts, although the window under it would have the room.
        var opener = new Border { Width = 50, Height = 20 };
        var popup = new Popup { PlacementTarget = opener, Child = new Canvas { Width = 60, Height = 20, Children = { new TextBlock { Text = "Wider than its popup", Width = 200 } } } };
        var both = Of(new StackPanel { Children = { opener, popup, new TextBlock { Text = "Under it" } } }, () => popup.IsOpen = true);
        Assert.Equal(["Under it", "Wider than its popup"], both.Texts.Select(text => text.Text));
        Assert.Equal([[], ["offWindow"]], both.Texts.Select(text => text.Flags));
        Assert.Equal([170, 20, 200], both.Texts[1].Bounds.Take(3));
    }

    [AvaloniaFact]
    public void Reports_fixed_sizes_on_the_way_up()
    {
        TextBlock Cut() => new() { Text = Long, TextTrimming = TextTrimming.CharacterEllipsis };
        var column = new Grid { ColumnDefinitions = new ColumnDefinitions("70,*"), Children = { Cut() } };
        var limited = new Border { MaxWidth = 80, Child = Cut() };
        var equal = new UniformGrid { Rows = 1, Width = 120, HorizontalAlignment = HorizontalAlignment.Left, Children = { Cut(), new Border() } };
        var free = new Border { Width = 390, Child = new TextBlock { Text = "Fits" } };
        var picture = Of(new StackPanel { Children = { column, limited, equal, free } });

        Assert.Equal([("column", 70), ("MaxWidth", 80), ("cell", 60), ("Width", 120)], picture.Fixed.Select(size => (size.What, size.Value)));
        Assert.Equal(picture.Texts.Take(3).Select(text => text.Control), picture.Fixed.Select(size => size.Control).Distinct());
    }

    [AvaloniaFact]
    public void Comparison_lists_only_flags_English_lacks()
    {
        Panel Window(string first, string second) => new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Children =
            {
                new TextBlock { Text = first, Width = 120, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = second, Width = 120, TextTrimming = TextTrimming.CharacterEllipsis },
            },
        };
        var english = new LayoutReport("en", "400x300", [Of(Window(Long, "Fits here"), id: "cmd-a")]);
        var other = new LayoutReport("qps-ploc", "400x300", [Of(Window("[" + Long + "]", "[Does not fit here at all]"), id: "cmd-a")]);

        // The first text is trimmed in English too.
        var finding = Assert.Single(other.FlagsThatEnglishLacks(english));
        Assert.Equal(("cmd-a", "truncated", "[Does not fit here at all]"), (finding.Picture, finding.What, finding.Text));
        Assert.Empty(english.FlagsThatEnglishLacks(other));

        // The same from the files, and without an English picture every flag counts.
        string folder = Directory.CreateTempSubdirectory("filecat-layout-").FullName;
        try
        {
            string first = Path.Combine(folder, "en.json"), second = Path.Combine(folder, "ploc.json");
            english.Write(first); other.Write(second);
            Assert.StartsWith("{\"version\":1,\"language\":\"en\",\"size\":\"400x300\",\"pictures\":[{\"id\":\"cmd-a\",\"window\":\"Window\",\"texts\":[{\"control\":\"",
                File.ReadAllText(first), StringComparison.Ordinal);
            Assert.Equal([finding], LayoutReport.Read(second).FlagsThatEnglishLacks(LayoutReport.Read(first)));
            Assert.Equal(2, other.FlagsThatEnglishLacks(english with { Pictures = [] }).Count);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [AvaloniaFact]
    public void Lists_every_visible_text()
    {
        var spoken = new Button { Content = new Border { Width = 10, Height = 10 } };
        AutomationProperties.SetName(spoken, "Only spoken");
        var popup = new Popup { PlacementTarget = spoken, Child = new TextBlock { Text = "popup" } };
        var picture = Of(new StackPanel
        {
            Children =
            {
                new TextBlock { Text = "block" },
                new TextBlock { Inlines = [new Run("two "), new Run("runs")] },
                new Button { Content = "_Button" },
                new TextBox { Text = "typed" },
                new TextBox { Text = "shown", IsReadOnly = true },
                new TextBox { PlaceholderText = "placeholder" },
                new TextBox { Text = "secret", PasswordChar = '•' },
                new Drawing(),
                new TextBlock { Text = "hidden", IsVisible = false },
                new TextBlock { Text = "transparent", Opacity = 0 },
                new TextBlock { Text = "" },
                spoken, popup,
            },
        }, () => popup.IsOpen = true);

        Assert.Equal(["block", "two runs", "_Button", "typed", "shown", "placeholder", "drawn title", "drawn name", "popup"], picture.Texts.Select(text => text.Text));
        Assert.Equal(["message", "message", "message", "data", "message", "message", "message", "data", "message"], picture.Texts.Select(text => text.Kind));
        Assert.Equal(["[]", "[trimmed]"], picture.Texts.Skip(6).Take(2).Select(text => "[" + string.Join(',', text.Flags) + "]"));
        Assert.Equal(picture.Texts.Count, picture.Texts.Select(text => text.Control).Distinct().Count());
        Assert.All(picture.Texts, text => Assert.Matches("^[0-9a-f]{8}$", text.Control));
        Assert.Contains(picture.Names, name => name is { Name: "Only spoken", Type: "Button" });
        // The same window gives the same IDs again.
        Assert.Equal("Button", Assert.Single(picture.Names, name => name.Name == "Only spoken").Type);
    }

    /// <summary>What <c>Invoke-LayoutSweep.ps1</c> asks of the reports with <c>-Check Names</c>, <c>AccessKeys</c> and <c>Isolates</c>.</summary>
    [AvaloniaFact]
    public void Checks_find_names_and_access_keys_that_are_wrong()
    {
        string isolate = ((char)0x2068).ToString(), end = ((char)0x2069).ToString();
        static Button Button(string text, string? name = null)
        {
            var button = new Button { Content = text };
            if (name is not null) AutomationProperties.SetName(button, name);
            return button;
        }
        static Menu Menu(params string[] headers) => new() { ItemsSource = headers.Select(header => new MenuItem { Header = header }).ToList() };
        StackPanel Panel(Menu menu, params Button[] buttons)
        {
            var panel = new StackPanel { Children = { menu } };
            panel.Children.AddRange(buttons);
            return panel;
        }
        LayoutReport Report(string language, Control content) => new(language, "400x300", [Of(content)]);

        // Avalonia takes the marker out of the name of a menu item, and not out of a button's.
        var english = Report("en", Panel(Menu("_File", "_Edit", "_View", "_Extra"), Button("_Copy", "Copy"), Button("Move"), Button("Go", "Go to data")));
        Assert.Equal("FEVE", string.Concat(english.Pictures[0].AccessKeys.Take(4).Select(key => key.AccessKey)));
        Assert.Equal(2, english.Pictures[0].AccessKeys.Select(key => key.AccessKeyGroup).Distinct().Count());
        Assert.Empty(english.AccessKeysUnlike(english));
        Assert.Empty(english.NamesThatOnlyAnEyeCanRead());

        // The same letters with accents are the same keys. English has "E" twice, so it is no finding here.
        var accented = Report("qps-ploc", Panel(Menu("[_Fíle]", "[_Édit]", "[_Víew]", "[_Éxtra]"), Button("[_Çopy]", "[Çopy]"), Button("[Move]"), Button("[Go]", "data")));
        Assert.Empty(accented.AccessKeysUnlike(english));
        Assert.Empty(accented.NamesThatOnlyAnEyeCanRead());

        var wrong = Report("qps-ploc", Panel(Menu("[_File]", "[_Edit]", "[_View]", "[E_xtra]"), Button("[_Copy]"), Button("Move"), Button("[Go]")));
        Assert.Equal(("access keys", "FEVX, English FEVE"), Assert.Single(wrong.AccessKeysUnlike(english).Select(finding => (finding.What, finding.Text))));
        Assert.Equal([("access key", "[_Copy]"), ("not translated", "Move")], wrong.NamesThatOnlyAnEyeCanRead().Select(finding => (finding.What, finding.Text)));
        // The program takes the marks out of every name, so only a report made by hand has one.
        var marked = new LayoutReport("he", "400x300", [new LayoutPicture("picture", "Window", [], [], [new LayoutName("1", "Button", $"Go to {isolate}data{end}"), new LayoutName("2", "Button", "data", IsData: true)])]);
        Assert.Equal("isolate", Assert.Single(marked.NamesThatOnlyAnEyeCanRead()).What);

        // A translation may mark other letters, but no letter twice.
        var german = Report("de", Panel(Menu("_Datei", "_Bearbeiten", "_Ansicht", "_Drucken"), Button("Kopieren"), Button("Move"), Button("_Los", "a_b")));
        Assert.Equal(("access key twice", "Datei | Drucken"), Assert.Single(german.AccessKeysUnlike(english).Select(finding => (finding.What, finding.Text))));
        Assert.Equal(("access key", "a_b"), Assert.Single(german.NamesThatOnlyAnEyeCanRead().Select(finding => (finding.What, finding.Text))));

        Assert.Empty(wrong.EscapedIsolates());
        var escaped = Report("he", Panel(Menu(), Button(@"Copied \u2068data\u2069")));
        Assert.All(escaped.EscapedIsolates(), finding => Assert.Equal((@"Copied \u2068data\u2069", "escaped isolate"), (finding.Text, finding.What)));
        Assert.NotEmpty(escaped.EscapedIsolates());
    }

    [Fact]
    public void Every_control_that_draws_itself_reports_its_texts()
    {
        // These draw no text ("Surface" is the picture view's), but for the canvas, which exists only while a chart is written to a file.
        string[] silent = ["AnalysisChartCanvas", "SpeedGraph", "Surface", "ThemeBackdrop"];
        var drawing = typeof(MainWindow).Assembly.GetTypes()
            .Where(type => type.IsSubclassOf(typeof(Control)) &&
                type.GetMethod(nameof(Visual.Render), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public |
                    System.Reflection.BindingFlags.DeclaredOnly, [typeof(DrawingContext)]) is not null)
            .ToList();
        Assert.True(drawing.Count >= 10);
        Assert.Equal(silent, drawing.Where(type => !type.IsAssignableTo(typeof(ILayoutReportText))).Select(type => type.Name).Order(StringComparer.Ordinal));
    }

    private sealed class Drawing : Control, ILayoutReportText
    {
        public void Add(Control child)
        {
            LogicalChildren.Add(child);
            VisualChildren.Add(child);
        }

        protected override Size MeasureOverride(Size availableSize) => new(100, 40);

        public IEnumerable<LayoutReportedText> ReportTexts() =>
            [new("drawn title", new Rect(0, 0, 60, 16), Trimmed: false, IsData: false), new("drawn name", new Rect(0, 20, 60, 16), Trimmed: true, IsData: true)];
    }

    private static double Width(string text)
    {
        // As wide as in a window, where the theme sets the size of the text.
        var block = new TextBlock { Text = text, FontSize = 14 };
        block.Measure(Size.Infinity);
        return block.DesiredSize.Width;
    }

    /// <summary>What the report says of a window of 400 × 300 with this content.</summary>
    private static LayoutPicture Of(Control content, Action? open = null, string id = "picture")
    {
        var theme = new FluentTheme();
        Avalonia.Application.Current!.Styles.Add(theme);
        var window = new Window { Width = 400, Height = 300, Content = content };
        try
        {
            window.Show();
            open?.Invoke();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
            return LayoutMeasure.Measure(window, id, text => text == "data");
        }
        finally
        {
            window.Close();
            Avalonia.Application.Current!.Styles.Remove(theme);
        }
    }
}
