using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.Core.Localization;

namespace FileCat.Screenshots;

/// <summary>
/// The layout report of a sweep: every text of every picture, where it stands and what is wrong with it. The form of the
/// file and the meaning of each member are in docs/design/localization/TESTS.md §5.1.
/// </summary>
internal sealed record LayoutReport(string Language, string Size, IReadOnlyList<LayoutPicture> Pictures)
{
    private static readonly JsonSerializerOptions Form = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>A reader ignores a member it does not know, so new members leave the version as it is.</summary>
    [JsonPropertyOrder(-1)]
    public int Version { get; init; } = 1;

    public static LayoutReport Read(string file) =>
        JsonSerializer.Deserialize<LayoutReport>(File.ReadAllText(file), Form) ?? throw new InvalidDataException(file + " holds no report.");

    public void Write(string file) => File.WriteAllText(file, JsonSerializer.Serialize(this, Form) + "\n");

    /// <summary>
    /// The flags of this report that the English one lacks for the same control of the same picture. A control without its
    /// English twin counts with every flag it has.
    /// </summary>
    public IReadOnlyList<LayoutFinding> FlagsThatEnglishLacks(LayoutReport english)
    {
        var known = new HashSet<(string, string, string)>();
        foreach (var picture in english.Pictures)
            foreach (var text in picture.Texts)
                foreach (string flag in text.Flags)
                    known.Add((picture.Id, text.Control, flag));
        return
        [
            .. from picture in Pictures
               from text in picture.Texts
               from flag in text.Flags
               where !known.Contains((picture.Id, text.Control, flag))
               select new LayoutFinding(picture.Id, text.Control, LayoutFinding.WordFor(flag), text.Text),
        ];
    }

    /// <summary>The menu items of bound commands that do not show or say their key, and those that leave the key to Avalonia.</summary>
    public IReadOnlyList<LayoutFinding> MenuItemsWithoutKeys() =>
    [
        .. from picture in Pictures
           from item in picture.MenuItems
           let what = item.HasInputGesture ? "input gesture"
               : !item.IsBound ? null
               : string.IsNullOrEmpty(item.KeyText) ? "no key text"
               : string.IsNullOrEmpty(item.AcceleratorKey) ? "no accelerator key"
               : null
           where what is not null
           select new LayoutFinding(picture.Id, item.Control, what, item.Text),
    ];

    /// <summary>
    /// The names with something that only the eye needs: a mark that keeps a value in order, or the marker of an access key.
    /// In the accented test language also a name without its brackets, which nobody has translated.
    /// </summary>
    public IReadOnlyList<LayoutFinding> NamesThatOnlyAnEyeCanRead() =>
    [
        .. from picture in Pictures
           from name in picture.Names
           let what = TextDirection.StripIsolates(name.Name) != name.Name ? "isolate"
               : name.IsData ? null
               : AccessKeys.KeyOf(name.Name) is not null ? "access key"
               : Language == Accented && !name.Name.Contains('[') && name.Name.Any(char.IsLetter) ? "not translated"
               : null
           where what is not null
           select new LayoutFinding(picture.Id, name.Control, what, name.Name),
    ];

    /// <summary>
    /// The menus and dialogs with two equal access keys where English has none. The accented test language marks the letters that
    /// English marks, so there each menu and dialog must have the same keys.
    /// </summary>
    public IReadOnlyList<LayoutFinding> AccessKeysUnlike(LayoutReport english)
    {
        var known = Groups(english);
        var findings = new List<LayoutFinding>();
        foreach (var (group, keys) in Groups(this))
        {
            string own = Keys(keys), expected = known.TryGetValue(group, out var twin) ? Keys(twin) : "";
            if (Language == Accented && own != expected) findings.Add(new LayoutFinding(group.Picture, group.Group, "access keys", $"{own}, English {expected}"));
            foreach (var same in keys.GroupBy(key => key.AccessKey).Where(same => same.Count() > 1 && expected.Count(key => key.ToString() == same.Key) < 2))
                findings.Add(new LayoutFinding(group.Picture, group.Group, "access key twice", string.Join(" | ", same.Select(key => key.Text))));
        }
        return findings;

        static Dictionary<(string Picture, string Group), List<LayoutAccessKey>> Groups(LayoutReport report) => report.Pictures
            .SelectMany(picture => picture.AccessKeys.Select(key => (picture.Id, Key: key))).GroupBy(found => (found.Id, found.Key.AccessKeyGroup))
            .ToDictionary(found => found.Key, found => found.Select(one => one.Key).ToList());

        static string Keys(IEnumerable<LayoutAccessKey> keys) => string.Concat(keys.Select(key => key.AccessKey));
    }

    /// <summary>The shown texts with a mark of a direction written out: a composed message was escaped as a name is.</summary>
    public IReadOnlyList<LayoutFinding> EscapedIsolates() =>
    [
        .. from picture in Pictures
           from text in picture.Texts.Select(text => (text.Control, text.Text)).Concat(picture.Names.Select(name => (name.Control, name.Name)))
           where Enumerable.Range(0x2066, 4).Any(mark => text.Item2.Contains($@"\u{mark:x4}", StringComparison.OrdinalIgnoreCase))
           select new LayoutFinding(picture.Id, text.Item1, "escaped isolate", text.Item2),
    ];

    private const string Accented = "qps-ploc";
}

/// <summary>One picture: a window, with the popups that stood open over it.</summary>
/// <param name="Window">The type of the window.</param>
/// <param name="Fixed">What holds the flagged texts to a width, from the control up to its window.</param>
/// <param name="Names">The accessible names of the controls that show no text themselves, a button with an icon alone among them.</param>
internal sealed record LayoutPicture(string Id, string Window, IReadOnlyList<LayoutText> Texts, IReadOnlyList<LayoutFixedSize> Fixed,
    IReadOnlyList<LayoutName> Names)
{
    public IReadOnlyList<LayoutMenuItem> MenuItems { get; init; } = [];
    public IReadOnlyList<LayoutAccessKey> AccessKeys { get; init; } = [];
}

/// <summary>One text that a picture shows.</summary>
/// <param name="Control">Eight hexadecimal digits that are the same for the same control in every run.</param>
/// <param name="Kind"><c>message</c> for FileCat's wording, <c>data</c> for a name, a path, a number or a value.</param>
/// <param name="Bounds">Left, top, width and height in the window's own units.</param>
/// <param name="Needs">The width of the text on one line.</param>
/// <param name="FullTextInTooltip">Whether the tooltip holds the whole of a trimmed text.</param>
internal sealed record LayoutText(string Control, string Type, string Text, string Kind, IReadOnlyList<double> Bounds, double Needs, int Lines,
    IReadOnlyList<string> Flags, bool FullTextInTooltip, string? Name)
{
    public const string Message = "message", Data = "data";
}

/// <param name="What"><c>Width</c>, <c>MaxWidth</c>, <c>column</c> (a grid column in pixels) or <c>cell</c> (one of equal cells).</param>
internal sealed record LayoutFixedSize(string Control, string What, double Value);

internal sealed record LayoutName(string Control, string Type, string Name, bool IsData = false);

/// <summary>A text with an access key, as a person sees it.</summary>
/// <param name="AccessKey">The marked letter, a capital without its accent.</param>
/// <param name="AccessKeyGroup">The control whose access keys are used together, the same in every run: a menu, a dialog or the window.</param>
internal sealed record LayoutAccessKey(string Control, string Text, string AccessKey, string AccessKeyGroup);

/// <summary>A menu item and its shortcut.</summary>
/// <param name="Command">The command that the item runs, or null where it is not known.</param>
/// <param name="IsBound">Whether a key runs that command.</param>
/// <param name="KeyText">The shortcut as the menu shows it.</param>
/// <param name="AcceleratorKey">The shortcut as a screen reader says it.</param>
/// <param name="HasInputGesture">Whether the item has a gesture, which Avalonia would show with key names of its own.</param>
internal sealed record LayoutMenuItem(string Control, string Text, string? Command, bool IsBound, string? KeyText, string? AcceleratorKey, bool HasInputGesture);

/// <param name="What"><c>truncated</c>, <c>clipped</c>, <c>broken</c>, <c>outside</c> or <c>overlap</c>.</param>
internal sealed record LayoutFinding(string Picture, string Control, string What, string Text)
{
    public static string WordFor(string flag) => flag switch
    {
        LayoutMeasure.Trimmed => "truncated",
        LayoutMeasure.BrokenWord => "broken",
        LayoutMeasure.OffWindow => "outside",
        _ => flag,
    };
}

/// <summary>
/// Walks what a window shows after its layout and says of each text whether it is shortened, cut, broken inside a word,
/// outside its window, or over another control.
/// </summary>
internal static class LayoutMeasure
{
    public const string Trimmed = "trimmed", Clipped = "clipped", BrokenWord = "brokenWord", OffWindow = "offWindow", Overlap = "overlap";

    /// <summary>Less than this is rounding, not a cut.</summary>
    private const double Tolerance = 0.75;

    /// <param name="isData">Whether a text that is no drawn control's is a name, a path, a number or a value.</param>
    /// <param name="commandOf">The command that a menu item runs, and whether it has a key.</param>
    public static LayoutPicture Measure(TopLevel window, string id, Func<string, bool> isData, Func<MenuItem, (string Id, bool IsBound)?>? commandOf = null)
    {
        var walk = new Walk(isData, commandOf ?? (_ => null));
        walk.Surface(window, window.GetType().Name, default);
        var seen = new HashSet<TopLevel> { window };
        Popups(window, seen);
        return walk.Picture(id, window.GetType().Name);

        // A popup is a top level of its own, as on a desktop: its content is judged by the popup's edges, not the window's.
        void Popups(TopLevel owner, HashSet<TopLevel> done)
        {
            foreach (var popup in owner.OpenedPopups.ToList())
            {
                if (popup.Child is not { } content || TopLevel.GetTopLevel(content) is not PopupRoot root || !done.Add(root)) continue;
                var offset = root.PointToScreen(default) - window.PointToScreen(default);
                walk.Surface(root, $"{window.GetType().Name}/Popup[{done.Count - 2}]", new Vector(offset.X, offset.Y) / window.RenderScaling);
                Popups(root, done);
            }
        }
    }

    /// <summary>The first eight hexadecimal digits of the path's SHA-256.</summary>
    public static string IdOf(string path) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..8];

    /// <summary>What may cut a control: the window, a scroll viewport (what it hides can be reached), or another ancestor.</summary>
    private readonly record struct Clip(Rect Rect, bool ScrollsAcross = false, bool ScrollsDown = false)
    {
        public double Left => Rect.Left;
        public double Top => Rect.Top;
        public double Right => Rect.Right;
        public double Bottom => Rect.Bottom;
    }

    /// <summary>A text or a control as it stands in the picture.</summary>
    private sealed class Found
    {
        public required Visual Owner;
        public required string Path;
        public required Rect Bounds;
        /// <summary>The part that is seen, for a text the part that its letters take.</summary>
        public required Rect Seen;
        public required int Surface;
        public string Text = "";
        public bool IsData, FullTextInTooltip;
        public double Needs;
        public int Lines = 1;
        public string? Name;
        /// <summary>What is drawn later lies above.</summary>
        public int Order;
        public readonly HashSet<string> Flags = [];
    }

    private sealed class Walk(Func<string, bool> isData, Func<MenuItem, (string Id, bool IsBound)?> commandOf)
    {
        private readonly List<Found> _texts = [], _controls = [];
        private readonly List<LayoutName> _names = [];
        private readonly List<LayoutMenuItem> _menuItems = [];
        private readonly List<LayoutAccessKey> _accessKeys = [];
        private readonly Dictionary<Visual, string> _paths = [];
        /// <summary>The places of the controls whose own background hides what lies under them.</summary>
        private readonly Dictionary<Visual, Rect> _covers = [];
        private List<Clip> _clips = [];
        private Visual _root = null!;
        private Vector _offset;
        private int _surface, _surfaces, _order;

        public void Surface(TopLevel root, string path, Vector offset)
        {
            _root = root;
            _offset = offset;
            _surface = _surfaces++;
            _clips = [new Clip(new Rect(root.ClientSize).Translate(offset))];
            Visit(root, path, 1);
        }

        public LayoutPicture Picture(string id, string window)
        {
            MarkOverlaps();
            var fixedSizes = new List<LayoutFixedSize>();
            foreach (var text in _texts)
                if (text.Flags.Count > 0)
                    fixedSizes.AddRange(FixedSizes(text.Owner).Select(size => new LayoutFixedSize(IdOf(text.Path), size.What, Round(size.Value))));
            return new LayoutPicture(id, window, [.. _texts.Select(Reported)], fixedSizes, _names) { MenuItems = _menuItems, AccessKeys = _accessKeys };
        }

        private static LayoutText Reported(Found found) => new(IdOf(found.Path), found.Owner.GetType().Name, found.Text,
            found.IsData ? LayoutText.Data : LayoutText.Message,
            [Round(found.Bounds.X), Round(found.Bounds.Y), Round(found.Bounds.Width), Round(found.Bounds.Height)],
            Round(found.Needs), found.Lines,
            [.. new[] { Trimmed, Clipped, BrokenWord, OffWindow, Overlap }.Where(found.Flags.Contains)], found.FullTextInTooltip, found.Name);

        private static double Round(double value) => double.IsFinite(value) ? Math.Round(value, 1) : 0;

        private void Visit(Visual visual, string path, double opacity)
        {
            opacity *= visual.Opacity;
            if (!visual.IsVisible || opacity <= 0.01 || visual is ScrollBar) return;
            if (visual.TransformToVisual(_root) is not { } toRoot) return;
            if (visual is MenuBase or MenuItem or DialogCard || ReferenceEquals(visual, _root)) _paths[visual] = path;
            var bounds = new Rect(visual.Bounds.Size).TransformToAABB(toRoot).Translate(_offset);
            int outer = _surface;
            var outerClips = _clips;
            if (IsFloating(visual)) _surface = _surfaces++;
            // A platform that draws popups into the window: the popup's own edges count here too.
            if (visual is OverlayPopupHost) _clips = [new Clip(bounds)];
            if (BackgroundOf(visual) is ISolidColorBrush { Color.A: 255, Opacity: >= 1 } && opacity >= 1) _covers[visual] = bounds;
            bool clips = visual.ClipToBounds && visual is not TextBlock;
            switch (visual)
            {
                case TextBlock block:
                    Block(block, path, bounds, toRoot);
                    if (block is AccessText marked) AccessKey(marked, path);
                    break;
                case TextPresenter presenter: Typed(presenter, path, bounds); break;
                case ILayoutReportText drawn:
                    // What a control draws beyond its own edge is cut there, too, unless its own scroll bar brings it back.
                    if (clips) _clips.Add(new Clip(bounds, HasScrollBar(visual, Orientation.Horizontal), HasScrollBar(visual, Orientation.Vertical)));
                    Drawn(visual, drawn, path, toRoot);
                    if (clips) _clips.RemoveAt(_clips.Count - 1);
                    break;
                case MenuItem item: Named(item, path, bounds); Menu(item, path); break;
                case Control control: Named(control, path, bounds); break;
            }
            if (clips)
            {
                var viewer = visual is ScrollContentPresenter ? visual.FindAncestorOfType<ScrollViewer>() : null;
                _clips.Add(new Clip(bounds, viewer is { HorizontalScrollBarVisibility: not ScrollBarVisibility.Disabled },
                    viewer is { VerticalScrollBarVisibility: not ScrollBarVisibility.Disabled }));
            }
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var child in visual.GetVisualChildren())
            {
                // The place bar puts what does not fit past its edge and onto the menu of its last button.
                if (visual is PlaceBarPanel && child.Bounds.X >= visual.Bounds.Width) continue;
                string type = child.GetType().Name;
                int index = seen.GetValueOrDefault(type);
                seen[type] = index + 1;
                string segment = child is StyledElement { Name: { Length: > 0 } name } ? $"{type}#{name}" : index == 0 ? type : $"{type}[{index}]";
                Visit(child, path + "/" + segment, opacity);
            }
            if (clips) _clips.RemoveAt(_clips.Count - 1);
            _clips = outerClips;
            _surface = outer;
        }

        private static bool HasScrollBar(Visual visual, Orientation orientation) =>
            visual.GetVisualChildren().OfType<ScrollBar>().Any(bar => bar.IsVisible && bar.Orientation == orientation);

        private static IBrush? BackgroundOf(Visual visual) => visual switch
        {
            Border border => border.Background,
            Panel panel => panel.Background,
            ContentPresenter presenter => presenter.Background,
            _ => null,
        };

        private void Add(List<Found> list, Found found)
        {
            found.Order = _order++;
            list.Add(found);
        }

        /// <summary>Dialogs, notifications and popups lie over the window on purpose: what is under them is not overlapped.</summary>
        private static bool IsFloating(Visual visual) =>
            visual is DialogLayer or OverlayPopupHost || visual is StyledElement element && element.Classes.Contains("notification");

        private void Block(TextBlock block, string path, Rect bounds, Matrix toRoot)
        {
            string text = WordsOf(block);
            if (text.Length == 0) return;
            string shown = block is AccessText ? WithoutMarker(text) : text;
            var padding = block.Padding;
            double width = Math.Max(0, block.Bounds.Width - padding.Left - padding.Right), height = Math.Max(0, block.Bounds.Height - padding.Top - padding.Bottom);
            var layout = block.TextLayout;
            double left = double.PositiveInfinity, widest = 0;
            bool trimmed = false;
            foreach (var line in layout.TextLines)
            {
                trimmed |= line.HasCollapsed;
                left = Math.Min(left, line.Start);
                widest = Math.Max(widest, line.Width);
            }
            var letters = new Rect(padding.Left + (double.IsFinite(left) ? left : 0), padding.Top, widest, layout.Height).TransformToAABB(toRoot).Translate(_offset);
            var found = new Found
            {
                Owner = block, Path = path, Bounds = bounds, Seen = letters, Surface = _surface, Text = text, IsData = isData(text),
                Lines = layout.TextLines.Count, Needs = NaturalWidth(block, shown), Name = NameOf(block) ?? shown,
            };
            if (trimmed)
            {
                found.Flags.Add(Trimmed);
                found.FullTextInTooltip = TooltipHolds(block, shown);
            }
            // A block that is too low leaves out whole lines, without a sign.
            bool isWhole = trimmed || layout.TextLines is [.., var last] && last.FirstTextSourceIndex + last.Length >= shown.Length;
            if (bounds.Width <= 0.5 || bounds.Height <= 0.5 || !isWhole || !trimmed && widest > width + Tolerance || layout.Height > height + Tolerance)
                found.Flags.Add(Clipped);
            if (block.TextWrapping != TextWrapping.NoWrap && BreaksAWord(block, shown, layout)) found.Flags.Add(BrokenWord);
            Cut(found, letters);
            Add(_texts, found);
        }

        /// <summary>
        /// What stands in a text box. It can be scrolled, so nothing of it is cut. In a box that can be edited it is what a
        /// person types, therefore data. What a password box hides stays out of every file.
        /// </summary>
        private void Typed(TextPresenter presenter, string path, Rect bounds)
        {
            if (presenter.Text is not { Length: > 0 } text || presenter.PasswordChar != default) return;
            var box = presenter.FindAncestorOfType<TextBox>();
            Add(_texts, new Found
            {
                Owner = presenter, Path = path, Bounds = bounds, Seen = Visible(bounds), Surface = _surface, Text = text,
                IsData = box is { IsReadOnly: false } || isData(text), Lines = presenter.TextLayout.TextLines.Count,
                Needs = presenter.TextLayout.WidthIncludingTrailingWhitespace, Name = box is null ? null : NameOf(box),
            });
        }

        /// <summary>Titles and messages are judged by what cuts them; a row that is half scrolled away is no finding.</summary>
        private void Drawn(Visual owner, ILayoutReportText drawn, string path, Matrix toRoot)
        {
            int messages = 0, data = 0;
            foreach (var text in drawn.ReportTexts())
            {
                var bounds = text.Bounds.TransformToAABB(toRoot).Translate(_offset);
                var found = new Found
                {
                    Owner = owner, Path = path + (text.IsData ? $"/data[{data++}]" : $"/message[{messages++}]"), Bounds = bounds, Seen = Visible(bounds),
                    Surface = _surface, Text = text.Text, IsData = text.IsData, Needs = text.Trimmed ? NaturalWidth(owner, text.Text) : text.Bounds.Width,
                    Lines = text.Text.Count(c => c == '\n') + 1,
                };
                if (text.Trimmed)
                {
                    found.Flags.Add(Trimmed);
                    found.FullTextInTooltip = TooltipHolds(owner, text.Text);
                }
                if (!text.IsData) Cut(found, bounds);
                Add(_texts, found);
            }
            if (owner is Control control) Named(control, path, default);
        }

        private void Named(Control control, string path, Rect bounds)
        {
            bool isInput = control is Button or TextBox or ComboBox or Slider or NumericUpDown or TabItem or ToggleSwitch;
            // A box whose own text is hidden, as under the links of the path line, is only the frame of what covers it.
            bool isFrame = control is TextBox && control.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault() is { Opacity: <= 0.01 };
            if (isInput && !isFrame)
                Add(_controls, new Found { Owner = control, Path = path, Bounds = bounds, Seen = Visible(bounds), Surface = _surface });
            string? name = isInput || control is MenuItem or ListBoxItem or TreeViewItem ? NameOf(control) : AutomationProperties.GetName(control);
            if (name is { Length: > 0 }) _names.Add(new LayoutName(IdOf(path), control.GetType().Name, name, isData(name)));
        }

        private void AccessKey(AccessText text, string path)
        {
            if (AccessKeys.KeyOf(text.Text ?? "") is not { } key) return;
            // The items of a menu hang in a window of their own; the menu they belong to is their logical parent.
            var group = text.FindAncestorOfType<MenuItem>() is { } item ? item.Parent as Visual : (Visual?)text.FindAncestorOfType<DialogCard>() ?? _root;
            string letter = key.ToString().Normalize(System.Text.NormalizationForm.FormD)[..1].ToUpperInvariant();
            _accessKeys.Add(new LayoutAccessKey(IdOf(path), WithoutMarker(text.Text!), letter, group is null ? "" : IdOf(_paths.GetValueOrDefault(group, group.GetType().Name))));
        }

        private void Menu(MenuItem item, string path)
        {
            var command = commandOf(item);
            _menuItems.Add(new LayoutMenuItem(IdOf(path), item.Header as string ?? NameOf(item) ?? "", command?.Id, command is { IsBound: true },
                MenuKeyText.GetText(item), ControlAutomationPeer.CreatePeerForElement(item).GetAcceleratorKey(), item.InputGesture is not null));
        }

        /// <summary>What a screen reader calls the control.</summary>
        private static string? NameOf(Control control) =>
            AutomationProperties.GetName(control) is { Length: > 0 } name ? name
            : ControlAutomationPeer.CreatePeerForElement(control).GetName() is { Length: > 0 } own ? own : null;

        private Rect Visible(Rect rect)
        {
            foreach (var clip in _clips) rect = rect.Intersect(clip.Rect);
            return rect;
        }

        /// <summary>Goes from the control outwards and says what hides a part of it that no scrolling brings back.</summary>
        private void Cut(Found found, Rect rect)
        {
            var window = _clips[0];
            for (int i = _clips.Count - 1; i >= 0 && rect.Width > 0 && rect.Height > 0; i--)
            {
                var clip = _clips[i];
                if (!clip.ScrollsAcross)
                {
                    Side(clip.Left - rect.Left, clip.Left, window.Left);
                    Side(rect.Right - clip.Right, clip.Right, window.Right);
                }
                if (!clip.ScrollsDown)
                {
                    Side(clip.Top - rect.Top, clip.Top, window.Top);
                    Side(rect.Bottom - clip.Bottom, clip.Bottom, window.Bottom);
                }
                rect = rect.Intersect(clip.Rect);
            }
            found.Seen = rect;

            // Panels that fill the window cut where the window does.
            void Side(double hidden, double edge, double windowEdge)
            {
                if (hidden > Tolerance) found.Flags.Add(Math.Abs(edge - windowEdge) <= Tolerance ? OffWindow : Clipped);
            }
        }

        /// <summary>
        /// A text whose letters stand on those of another text, or on another control, where both are in different children of
        /// one panel. More than one unit in both directions counts: borders and paddings touch by design. A strip with a
        /// background of its own that covers all of the other text shows instead of it, as the quick search does.
        /// </summary>
        private void MarkOverlaps()
        {
            for (int i = 0; i < _texts.Count; i++)
            {
                for (int j = i + 1; j < _texts.Count; j++)
                    if (Overlaps(_texts[i], _texts[j]))
                    {
                        _texts[i].Flags.Add(Overlap);
                        _texts[j].Flags.Add(Overlap);
                    }
                foreach (var control in _controls)
                    if (Overlaps(_texts[i], control)) _texts[i].Flags.Add(Overlap);
            }
        }

        private bool Overlaps(Found a, Found b)
        {
            if (a.Surface != b.Surface || ReferenceEquals(a.Owner, b.Owner)) return false;
            var both = a.Seen.Intersect(b.Seen);
            if (both.Width <= 1 || both.Height <= 1) return false;
            var above = new HashSet<Visual>(a.Owner.GetSelfAndVisualAncestors());
            var common = b.Owner.GetSelfAndVisualAncestors().FirstOrDefault(above.Contains);
            if (common is not Panel || ReferenceEquals(common, a.Owner) || ReferenceEquals(common, b.Owner)) return false;
            var (under, over) = a.Order < b.Order ? (a, b) : (b, a);
            return !over.Owner.GetVisualAncestors().TakeWhile(visual => !ReferenceEquals(visual, common))
                .Any(visual => _covers.TryGetValue(visual, out var cover) && cover.Contains(under.Seen));
        }
    }

    /// <summary>The width of the widest line that the text itself asks for, without any limit.</summary>
    private static double NaturalWidth(Visual owner, string text)
    {
        var face = new Typeface(owner.GetValue(TextElement.FontFamilyProperty), owner.GetValue(TextElement.FontStyleProperty),
            owner.GetValue(TextElement.FontWeightProperty), owner.GetValue(TextElement.FontStretchProperty));
        using var free = new TextLayout(text, face, owner.GetValue(TextElement.FontSizeProperty), Brushes.Black, flowDirection: owner.FlowDirection,
            letterSpacing: owner is TextBlock block ? block.LetterSpacing : 0);
        return free.WidthIncludingTrailingWhitespace;
    }

    /// <summary>
    /// Whether a line ends inside a word that is not wider than the control. A wider word has to break, and a break after a
    /// hyphen, a slash or another mark, or beside a Han character, is where such a text breaks.
    /// </summary>
    private static bool BreaksAWord(TextBlock block, string text, TextLayout layout)
    {
        for (int i = 0; i + 1 < layout.TextLines.Count; i++)
        {
            var line = layout.TextLines[i];
            int end = line.FirstTextSourceIndex + line.Length;
            if (line.NewLineLength > 0 || end <= 0 || end >= text.Length) continue;
            if (!char.IsLetterOrDigit(text[end - 1]) || !char.IsLetterOrDigit(text[end]) || text[end - 1] >= 0x2E80 || text[end] >= 0x2E80) continue;
            int from = end, to = end;
            while (from > 0 && !char.IsWhiteSpace(text[from - 1])) from--;
            while (to < text.Length && !char.IsWhiteSpace(text[to])) to++;
            if (NaturalWidth(block, text[from..to]) <= block.Bounds.Width + Tolerance) return true;
        }
        return false;
    }

    /// <summary>The tooltip that shows over the control: its own, or that of the nearest control around it.</summary>
    private static bool TooltipHolds(Visual owner, string text)
    {
        foreach (var visual in owner.GetSelfAndVisualAncestors())
            if (visual is Control control && ToolTip.GetTip(control) is { } tip) return WordsOf(tip).Contains(text, StringComparison.Ordinal);
        return false;
    }

    private static string WordsOf(object? content) => content switch
    {
        TextBlock block => block.Inlines is { Count: > 0 } inlines ? inlines.Text ?? "" : block.Text ?? "",
        ContentControl { Content: { } inner } => WordsOf(inner),
        Visual visual => string.Join('\n', visual.GetVisualChildren().Select(WordsOf)),
        _ => content?.ToString() ?? "",
    };

    /// <summary>The text of a menu item or a button without the underscore before its access key.</summary>
    private static string WithoutMarker(string text)
    {
        int at = text.IndexOf('_');
        return at < 0 || at + 1 >= text.Length ? text : text.Remove(at, 1);
    }

    /// <summary>What holds the control to a width, from itself up to its window.</summary>
    private static IEnumerable<(string What, double Value)> FixedSizes(Visual from)
    {
        foreach (var layoutable in from.GetSelfAndVisualAncestors().OfType<Layoutable>())
        {
            if (layoutable is TopLevel) yield break;
            if (double.IsFinite(layoutable.Width)) yield return ("Width", layoutable.Width);
            if (double.IsFinite(layoutable.MaxWidth) && layoutable.Bounds.Width >= layoutable.MaxWidth - Tolerance) yield return ("MaxWidth", layoutable.MaxWidth);
            var parent = layoutable.GetVisualParent();
            if (parent is UniformGrid) yield return ("cell", layoutable.Bounds.Width);
            if (parent is not Grid { ColumnDefinitions: { Count: > 0 } columns } || layoutable is not Control control) continue;
            var own = columns.Skip(Grid.GetColumn(control)).Take(Math.Max(1, Grid.GetColumnSpan(control))).ToList();
            if (own.Count > 0 && own.All(column => column.Width.IsAbsolute)) yield return ("column", own.Sum(column => column.Width.Value));
        }
    }
}
