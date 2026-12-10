using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using FileCat.App.Controls;
using FileCat.App.ViewModels;
using FileCat.Core.Search;

namespace FileCat.App.Views;

/// <summary>Find's own dialogs (plan §11): advanced criteria, the folders it skips, and saved searches.</summary>
internal static class FindDialogs
{
    private static readonly string[] SizeUnits = ["bytes", "KB", "MB", "GB"];
    private static readonly string[] TimeUnits = ["seconds", "minutes", "hours", "days", "weeks", "months", "years"];

    private static void Name(Control control, string name) => Avalonia.Automation.AutomationProperties.SetName(control, name);

    private static TextBlock Muted(string text) => new() { Text = text, Classes = { "muted", "small" }, TextWrapping = TextWrapping.Wrap };

    private static TextBlock Heading(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 2) };

    /// <summary>
    /// Attributes as three-state boxes (checked: set, empty: not set, filled: either), size bounds with units, and
    /// modification and creation times. Returns the edited criteria, or null when canceled.
    /// </summary>
    public static async Task<AdvancedSearchCriteria?> AdvancedAsync(IDialogService dialogs, AdvancedSearchCriteria current, bool nativeScope = true)
    {
        var attributes = AdvancedSearchCriteria.Attributes.Select(a =>
        {
            var box = new CheckBox { Content = NativeSearchPredicates.Name(a.Attribute), IsThreeState = true,
                IsEnabled = (NativeSearchPredicates.Supported(OperatingSystem.IsWindows(), nativeScope) & a.Attribute) != 0 };
            string help = a.Attribute == FileAttributes.Directory ? "Checked finds folders only, empty finds files only, filled finds both"
                : NativeSearchPredicates.Help(a.Attribute) + " Checked requires the bit; empty requires it clear; filled accepts either.";
            ToolTip.SetTip(box, help);
            Avalonia.Automation.AutomationProperties.SetHelpText(box, help);
            return (a.Attribute, Box: box);
        }).ToList();
        var attributeRow = new WrapPanel { ItemSpacing = 14, LineSpacing = 4 };
        foreach (var (_, box) in attributes) attributeRow.Children.Add(box);
        var unavailableCriteria = new StackPanel { Spacing = 4 };
        FileAttributes offered = attributes.Aggregate((FileAttributes)0, (mask, a) => mask | a.Attribute);
        FileAttributes unmappedSet = 0, unmappedClear = 0, unresolvedConflicts = 0;

        TextBox Number(string name) => new() { Width = 90, HorizontalContentAlignment = HorizontalAlignment.Right, [Avalonia.Automation.AutomationProperties.NameProperty] = name };
        ComboBox Units(string[] units, string name) => new() { ItemsSource = units, Width = 110, [Avalonia.Automation.AutomationProperties.NameProperty] = name };
        var atLeast = Number("Size at least");
        var atLeastUnit = Units(SizeUnits, "Unit of the size at least");
        var atMost = Number("Size at most");
        var atMostUnit = Units(SizeUnits, "Unit of the size at most");
        static Control SizeBound(string label, TextBox value, ComboBox unit) => new WrapPanel
        {
            ItemSpacing = 8, LineSpacing = 4,
            Children = { Word(label), value, unit },
        };
        var sizes = new WrapPanel
        {
            ItemSpacing = 8,
            LineSpacing = 4,
            Children =
            {
                SizeBound("At least", atLeast, atLeastUnit), SizeBound("At most", atMost, atMostUnit),
            },
        };

        // D-55: streams and attributes beside the file (the download mark alone does not count: every download has one).
        var hidden = new CheckBox { Content = Core.HiddenData.HiddenSearch.Label };
        ToolTip.SetTip(hidden, Core.HiddenData.HiddenSearch.Help);
        string? hiddenScope = current.HiddenDataScope;
        var modified = new TimeEditor("Modified");
        var created = new TimeEditor("Created");
        var error = new TextBlock { Classes = { "error" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var reset = new Button { Content = "Clear all criteria", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };

        void Load(AdvancedSearchCriteria c)
        {
            unmappedSet = c.AttributesSet & ~offered;
            unmappedClear = c.AttributesClear & ~offered;
            unresolvedConflicts = c.AttributesSet & c.AttributesClear;
            foreach (var (attribute, box) in attributes)
                box.IsChecked = (c.AttributesSet & attribute) != 0 ? true : (c.AttributesClear & attribute) != 0 ? false : null;
            atLeast.Text = c.SizeAtLeast?.ToString("0.##", CultureInfo.CurrentCulture) ?? string.Empty;
            atLeastUnit.SelectedIndex = (int)c.SizeAtLeastUnit;
            atMost.Text = c.SizeAtMost?.ToString("0.##", CultureInfo.CurrentCulture) ?? string.Empty;
            atMostUnit.SelectedIndex = (int)c.SizeAtMostUnit;
            modified.Load(c.Modified);
            created.Load(c.Created);
            hidden.IsChecked = c.CarriesHiddenData;
            hidden.IsEnabled = nativeScope || c.CarriesHiddenData;
            hiddenScope = c.HiddenDataScope;
            ToolTip.SetTip(hidden, Core.HiddenData.HiddenSearch.Help + (c.CarriesHiddenData && hiddenScope != Core.HiddenData.HiddenSearch.ScopeId
                ? " This saved criterion needs replacement: uncheck it and check it again to select the displayed scope." : ""));
        }

        // The criteria as edited, or the reason they cannot be used.
        AdvancedSearchCriteria? Read(out string? problem)
        {
            problem = null;
            var c = new AdvancedSearchCriteria { CarriesHiddenData = hidden.IsChecked == true, HiddenDataScope = hiddenScope,
                AttributesSet = unmappedSet, AttributesClear = unmappedClear };
            if (unresolvedConflicts != 0)
                problem = "A saved attribute is both required and excluded. Choose one state or use Remove this criterion below.";
            if (c.CarriesHiddenData && hiddenScope != Core.HiddenData.HiddenSearch.ScopeId)
                problem = "This older criterion needs replacement. Uncheck the extra-data criterion and check it again to choose the displayed scope, or leave it cleared.";
            foreach (var (attribute, box) in attributes)
            {
                if (box.IsChecked == true) c.AttributesSet |= attribute;
                else if (box.IsChecked == false) c.AttributesClear |= attribute;
            }
            var unavailable = NativeSearchPredicates.Issues(c.AttributesSet | c.AttributesClear, OperatingSystem.IsWindows(), nativeScope);
            if (!unavailable.IsEmpty) problem = string.Join(" ", unavailable.Select(i => i.Name + ": " + i.Reason)) + " Use Remove this criterion below.";
            if (c.CarriesHiddenData && !nativeScope) problem = "The extra-data criterion is unavailable for archive/provider-only scope; clear it before running.";
            if (!Size(atLeast.Text, out var least)) problem = "At least: enter a number, such as 10 or 1.5.";
            else if (!Size(atMost.Text, out var most)) problem = "At most: enter a number, such as 10 or 1.5.";
            else
            {
                c.SizeAtLeast = least;
                c.SizeAtLeastUnit = (SizeUnit)Math.Max(0, atLeastUnit.SelectedIndex);
                c.SizeAtMost = most;
                c.SizeAtMostUnit = (SizeUnit)Math.Max(0, atMostUnit.SelectedIndex);
                if (least is { } l && most is { } m && AdvancedSearchCriteria.Bytes(l, c.SizeAtLeastUnit) > AdvancedSearchCriteria.Bytes(m, c.SizeAtMostUnit))
                    problem = "The size at least is more than the size at most, so nothing could match.";
            }
            problem ??= modified.Read(c.Modified) ?? created.Read(c.Created);
            return problem is null ? c : null;
        }

        void Validate()
        {
            FileAttributes active = unmappedSet | unmappedClear;
            foreach (var (attribute, box) in attributes) if (box.IsChecked is not null) active |= attribute;
            unavailableCriteria.Children.Clear();
            var issues = NativeSearchPredicates.Issues(active, OperatingSystem.IsWindows(), nativeScope);
            void AddRemoval(FileAttributes attribute, string name, string reason)
            {
                var remove = new Button { Content = "Remove this criterion: " + name, HorizontalAlignment = HorizontalAlignment.Left };
                Avalonia.Automation.AutomationProperties.SetName(remove, "Remove this criterion: " + name);
                remove.Click += (_, _) =>
                {
                    unmappedSet &= ~attribute; unmappedClear &= ~attribute; unresolvedConflicts &= ~attribute;
                    attributes.FirstOrDefault(a => a.Attribute == attribute).Box?.SetCurrentValue(CheckBox.IsCheckedProperty, null);
                    Validate();
                };
                unavailableCriteria.Children.Add(Muted(name + ": " + reason));
                unavailableCriteria.Children.Add(remove);
            }
            foreach (var issue in issues) AddRemoval(issue.Attribute, issue.Name, issue.Reason);
            for (int bit = 0; bit < 32; bit++)
            {
                var attribute = (FileAttributes)(1u << bit);
                if ((unresolvedConflicts & attribute) == 0 || issues.Any(i => i.Attribute == attribute)) continue;
                AddRemoval(attribute, NativeSearchPredicates.Name(attribute),
                    "The saved criterion both requires and excludes this attribute. Choose one state or remove it.");
            }
            Read(out var problem);
            error.Text = problem ?? string.Empty;
            error.IsVisible = problem is not null;
        }

        Load(current);
        hidden.IsCheckedChanged += (_, _) => { hiddenScope = hidden.IsChecked == true ? Core.HiddenData.HiddenSearch.ScopeId : null; hidden.IsEnabled = nativeScope || hidden.IsChecked == true; Validate(); };
        foreach (var (attribute, box) in attributes) box.IsCheckedChanged += (_, _) =>
        {
            unresolvedConflicts &= ~attribute; // A deliberate three-state choice resolves the saved conflict.
            Validate();
        };
        foreach (var box in new[] { atLeast, atMost }) box.TextChanged += (_, _) => Validate();
        foreach (var combo in new[] { atLeastUnit, atMostUnit }) combo.SelectionChanged += (_, _) => Validate();
        modified.Changed += Validate;
        created.Changed += Validate;
        reset.Click += (_, _) =>
        {
            Load(new AdvancedSearchCriteria());
            Validate();
        };

        var body = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                Heading("Attributes"), attributeRow, unavailableCriteria,
                Muted("Checked: the item has it · empty: it does not · filled: either"),
                hidden,
                Heading("Size"), sizes,
                Heading("Modified"), modified.View,
                Heading("Created"), created.View,
                Muted($"Dates such as {DateTime.Today:d} or {DateTime.Now:g}; a date alone covers that whole day."),
                error, reset,
            },
        };
        Validate();
        var answer = await dialogs.ShowCustomAsync("Advanced criteria", body,
            [new DialogButton("Cancel", "cancel", IsCancel: true), new DialogButton("OK", "ok", IsDefault: true)],
            attributes[0].Box, canConfirm: () => Read(out _) is not null, resizable: true,
            behavior: new DialogBehavior { SizeKey = "find.advanced" });
        return answer as string == "ok" ? Read(out _) : null;
    }

    private static TextBlock Word(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center };

    private static bool Size(string? text, out double? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out var v) || v < 0 || double.IsInfinity(v)) return false;
        value = v;
        return true;
    }

    /// <summary>A time criterion's controls: any time, the last N units, or a range whose ends are optional.</summary>
    private sealed class TimeEditor
    {
        private readonly RadioButton _any, _within, _between;
        private readonly TextBox _amount = new() { Width = 70, HorizontalContentAlignment = HorizontalAlignment.Right };
        private readonly ComboBox _unit = new() { ItemsSource = TimeUnits, Width = 110 };
        private readonly TextBox _from = new() { Width = 170 };
        private readonly TextBox _to = new() { Width = 170 };

        public TimeEditor(string what)
        {
            string group = "time-" + what + "-" + Guid.NewGuid().ToString("N");
            _any = new RadioButton { Content = "Any time", GroupName = group };
            _within = new RadioButton { Content = "In the last", GroupName = group };
            _between = new RadioButton { Content = "From", GroupName = group };
            _from.PlaceholderText = "any start";
            _to.PlaceholderText = "any end";
            Name(_amount, what + " in the last");
            Name(_unit, what + " unit");
            Name(_from, what + " from");
            Name(_to, what + " to");
            View = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    _any,
                    new WrapPanel { ItemSpacing = 8, LineSpacing = 4, Children = { _within, _amount, _unit } },
                    new WrapPanel
                    {
                        ItemSpacing = 8, LineSpacing = 4,
                        Children =
                        {
                            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _between, _from } },
                            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Word("to"), _to } },
                        },
                    },
                },
            };
            foreach (var radio in new[] { _any, _within, _between }) radio.IsCheckedChanged += (_, _) => Changed?.Invoke();
            foreach (var box in new[] { _amount, _from, _to })
            {
                box.TextChanged += (_, _) => Changed?.Invoke();
                // Typing in a field chooses its line.
                box.GotFocus += (_, _) =>
                {
                    if (box == _amount) _within.IsChecked = true;
                    else _between.IsChecked = true;
                };
            }
            _unit.SelectionChanged += (_, _) => Changed?.Invoke();
        }

        public Control View { get; }

        public event Action? Changed;

        public void Load(TimeCriterion c)
        {
            _any.IsChecked = c.Mode == TimeFilterMode.Any;
            _within.IsChecked = c.Mode == TimeFilterMode.Within;
            _between.IsChecked = c.Mode == TimeFilterMode.Between;
            _amount.Text = c.Amount.ToString(CultureInfo.CurrentCulture);
            _unit.SelectedIndex = (int)c.Unit;
            _from.Text = TimeText.Format(c.From, end: false);
            _to.Text = TimeText.Format(c.To, end: true);
        }

        /// <summary>Reads the controls into <paramref name="c"/>; returns why they cannot be used, or null.</summary>
        public string? Read(TimeCriterion c)
        {
            c.Unit = (TimeUnit)Math.Max(0, _unit.SelectedIndex);
            if (int.TryParse(_amount.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int amount) && amount > 0) c.Amount = amount;
            else if (_within.IsChecked == true) return "In the last: enter a whole number above zero.";
            c.Mode = _within.IsChecked == true ? TimeFilterMode.Within : _between.IsChecked == true ? TimeFilterMode.Between : TimeFilterMode.Any;
            if (c.Mode != TimeFilterMode.Between) return null;
            if (!TimeText.TryRead(_from.Text, end: false, out var from)) return $"From: \"{_from.Text}\" is not a date (such as {DateTime.Now:d}).";
            if (!TimeText.TryRead(_to.Text, end: true, out var to)) return $"To: \"{_to.Text}\" is not a date (such as {DateTime.Now:d}).";
            c.From = from;
            c.To = to;
            if (from > to) return "The time range ends before it starts, so nothing could match.";
            return null;
        }
    }

    /// <summary>
    /// A time range's ends as Find's dialog writes and reads them: a date alone starts at midnight and, as an end, ends at
    /// the end of that day; a time keeps its seconds. Written and read again, an end stays the same: the end of a day was
    /// written with its minutes only and read back as 23:59:00, so a saved search shown again lost its last minute.
    /// </summary>
    internal static class TimeText
    {
        private static readonly TimeSpan EndOfDay = TimeSpan.FromDays(1) - TimeSpan.FromTicks(1);

        public static string Format(DateTime? time, bool end)
        {
            if (time is not { } t) return string.Empty;
            var culture = CultureInfo.CurrentCulture;
            if (t.TimeOfDay == (end ? EndOfDay : TimeSpan.Zero)) return t.ToString("d", culture);
            return t.ToString(t.Second == 0 && t.Millisecond == 0 ? "g" : "G", culture);
        }

        /// <summary>The text as a local time (null when empty); false when it is not a date.</summary>
        public static bool TryRead(string? text, bool end, out DateTime? value)
        {
            value = null;
            if (string.IsNullOrWhiteSpace(text)) return true;
            var culture = CultureInfo.CurrentCulture;
            if (!DateTime.TryParse(text.Trim(), culture, DateTimeStyles.AssumeLocal | DateTimeStyles.AllowWhiteSpaces, out var t)) return false;
            value = DateTime.SpecifyKind(t, DateTimeKind.Local);
            // A date without a time ends at the end of that day.
            if (end && t.TimeOfDay == TimeSpan.Zero && !text.Contains(':')) value = value.Value.AddDays(1).AddTicks(-1);
            return true;
        }
    }

    /// <summary>The folders Find skips, each switchable (plan §11). Returns the edited list, or null when canceled.</summary>
    public static async Task<List<IgnoredFolderEntry>?> IgnoredFoldersAsync(IDialogService dialogs, IReadOnlyList<IgnoredFolderEntry> current)
    {
        var entries = new Avalonia.Collections.AvaloniaList<IgnoredFolderEntry>(current.Select(e => new IgnoredFolderEntry { Folder = e.Folder, Enabled = e.Enabled }));
        var list = new ListBox
        {
            Classes = { "choices" },
            MinHeight = 120,
            ItemsSource = entries,
            ItemTemplate = new FuncDataTemplate<IgnoredFolderEntry>((entry, _) =>
            {
                var box = new CheckBox { Content = entry?.Folder, IsChecked = entry?.Enabled ?? true };
                box.IsCheckedChanged += (_, _) =>
                {
                    if (entry is not null) entry.Enabled = box.IsChecked == true;
                };
                return box;
            }),
        };
        Name(list, "Ignored folders");
        var add = new TextBox { PlaceholderText = "node_modules, \\build, or a full path" };
        Name(add, "Folder to skip");
        var addButton = new Button { Content = "Add", IsEnabled = false };
        var remove = new Button { Content = "Remove", IsEnabled = false };
        add.TextChanged += (_, _) => addButton.IsEnabled = !string.IsNullOrWhiteSpace(add.Text);
        list.SelectionChanged += (_, _) => remove.IsEnabled = list.SelectedItem is IgnoredFolderEntry;
        void Add()
        {
            var text = (add.Text ?? string.Empty).Trim();
            if (text.Length == 0) return;
            if (!entries.Any(e => string.Equals(e.Folder, text, StringComparison.OrdinalIgnoreCase))) entries.Add(new IgnoredFolderEntry { Folder = text });
            add.Text = string.Empty;
        }
        addButton.Click += (_, _) => Add();
        add.KeyDown += (_, e) =>
        {
            if (e.Key != Avalonia.Input.Key.Enter) return;
            e.Handled = true; // Enter adds the folder here; it does not close the dialog
            Add();
        };
        remove.Click += (_, _) =>
        {
            if (list.SelectedItem is IgnoredFolderEntry selected) entries.Remove(selected);
        };
        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto"), RowSpacing = 6 };
        var guidance = Muted("Find does not search inside these folders; the log lists each one it skipped. A name skips every folder of that name, a path starting with a separator skips that folder in each searched folder, and a full path skips one folder.");
        body.Children.Add(guidance);
        Grid.SetRow(list, 1); body.Children.Add(list);
        Grid.SetRow(add, 2); body.Children.Add(add);
        var actions = DialogLayout.Actions(addButton, remove);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetRow(actions, 3); body.Children.Add(actions);
        var answer = await dialogs.ShowCustomAsync("Ignored folders", body,
            [new DialogButton("Cancel", "cancel", IsCancel: true), new DialogButton("OK", "ok", IsDefault: true)], add, resizable: true,
            behavior: new DialogBehavior { SizeKey = "find.ignored-folders" });
        return answer as string == "ok" ? [.. entries] : null;
    }

    /// <summary>
    /// What makes files duplicates (plan §11): the same name, size, content, or any combination. Returns the choice, or
    /// null when canceled.
    /// </summary>
    public static async Task<DuplicateCriteria?> DuplicatesAsync(IDialogService dialogs)
    {
        var name = new CheckBox { Content = "Same name" };
        var size = new CheckBox { Content = "Same size", IsChecked = true };
        var content = new CheckBox { Content = "Same content", IsChecked = true };
        ToolTip.SetTip(content, "Compares the bytes of files of equal size only: their first 64 KB, then all of them");
        content.IsCheckedChanged += (_, _) =>
        {
            // The same content means the same size.
            if (content.IsChecked == true) size.IsChecked = true;
            size.IsEnabled = content.IsChecked != true;
        };
        size.IsEnabled = false;
        DuplicateCriteria Chosen() =>
            (name.IsChecked == true ? DuplicateCriteria.Name : 0) | (size.IsChecked == true ? DuplicateCriteria.Size : 0)
            | (content.IsChecked == true ? DuplicateCriteria.Content : 0);
        var body = new StackPanel
        {
            Spacing = 6,
            MaxWidth = 560,
            Children =
            {
                Muted("Find searches with the criteria shown, then lists the files that are alike, each group together. Edit → Select all but one in each group marks the extra copies."),
                name, size, content,
            },
        };
        var answer = await dialogs.ShowCustomAsync("Find duplicates", body,
            [new DialogButton("Cancel", "cancel", IsCancel: true), new DialogButton("Find duplicates", "ok", IsDefault: true)],
            content, canConfirm: () => Chosen() != DuplicateCriteria.None);
        return answer as string == "ok" ? Chosen() : null;
    }

    /// <summary>One line describing saved criteria ("*.log in C:\Logs · containing "error" · at least 1 MB").</summary>
    public static string Describe(SearchCriteria c)
    {
        var parts = new List<string> { (string.IsNullOrWhiteSpace(c.Names) ? "*" : c.Names) + (c.LookIn.Length > 0 ? " in " + c.LookIn : string.Empty) };
        if (c.InsideArchives) parts.Add("inside archives too");
        if (c.Text.Length > 0) parts.Add(c.Hex ? "bytes " + c.Text : $"containing \"{c.Text}\"" + (c.Unicode ? " (UTF-16 and UTF-8 too)" : string.Empty));
        if (!c.Advanced.IsEmpty) parts.Add(c.Advanced.Summary());
        return string.Join(" · ", parts);
    }
}
