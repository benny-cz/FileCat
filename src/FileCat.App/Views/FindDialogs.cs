using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.App.ViewModels;
using FileCat.Core.Localization;
using FileCat.Core.Search;

namespace FileCat.App.Views;

/// <summary>Find's own dialogs (plan §11): advanced criteria, the folders it skips, and saved searches.</summary>
internal static class FindDialogs
{
    private static string[] SizeUnits => [.. Enum.GetValues<SizeUnit>().Select(FindMsg.SizeUnitName)];
    private static string[] TimeUnits => [.. Enum.GetValues<TimeUnit>().Select(FindMsg.TimeUnitName)];

    private static void Name(Control control, string name) => Avalonia.Automation.AutomationProperties.SetName(control, name);

    private static TextBlock Muted(string text) => new() { Text = text, Classes = { "muted", "small" }, TextWrapping = TextWrapping.Wrap };

    private static TextBlock Heading(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 2) };

    /// <summary>
    /// Attributes as three-state boxes (checked: set, empty: not set, filled: either), size bounds with units, and
    /// modification and creation times. Returns the edited criteria, or null when canceled.
    /// </summary>
    public static async Task<AdvancedSearchCriteria?> AdvancedAsync(IDialogService dialogs, AdvancedSearchCriteria current, bool nativeScope = true)
    {
        var attributes = AdvancedSearchCriteria.Attributes.Select(attribute =>
        {
            var box = new CheckBox { Content = NativeSearchPredicates.Name(attribute).ToString(), IsThreeState = true,
                IsEnabled = (NativeSearchPredicates.Supported(OperatingSystem.IsWindows(), nativeScope) & attribute) != 0 };
            string help = attribute == FileAttributes.Directory ? FindMsg.FoldersHelp
                : Fmt.Sentences(NativeSearchPredicates.Help(attribute), FindMsg.AttributeStatesText);
            ToolTip.SetTip(box, help);
            Avalonia.Automation.AutomationProperties.SetHelpText(box, help);
            return (Attribute: attribute, Box: box);
        }).ToList();
        var attributeRow = new WrapPanel { ItemSpacing = 14, LineSpacing = 4 };
        foreach (var (_, box) in attributes) attributeRow.Children.Add(box);
        var unavailableCriteria = new StackPanel { Spacing = 4 };
        FileAttributes offered = attributes.Aggregate((FileAttributes)0, (mask, a) => mask | a.Attribute);
        FileAttributes unmappedSet = 0, unmappedClear = 0, unresolvedConflicts = 0;

        TextBox Number(string name) => new() { Width = 90, HorizontalContentAlignment = HorizontalAlignment.Right, [Avalonia.Automation.AutomationProperties.NameProperty] = name };
        ComboBox Units(string[] units, string name) => new() { ItemsSource = units, Width = 110, [Avalonia.Automation.AutomationProperties.NameProperty] = name };
        var atLeast = Number(FindMsg.SizeAtLeast);
        var atLeastUnit = Units(SizeUnits, FindMsg.SizeAtLeastUnit);
        var atMost = Number(FindMsg.SizeAtMost);
        var atMostUnit = Units(SizeUnits, FindMsg.SizeAtMostUnit);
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
                SizeBound(FindMsg.AtLeast, atLeast, atLeastUnit), SizeBound(FindMsg.AtMost, atMost, atMostUnit),
            },
        };

        // D-55: streams and attributes beside the file (the download mark alone does not count: every download has one).
        var hidden = new CheckBox { Content = Core.HiddenData.HiddenSearch.Label.ToString() };
        ToolTip.SetTip(hidden, Core.HiddenData.HiddenSearch.Help.ToString());
        string? hiddenScope = current.HiddenDataScope;
        var modified = new TimeEditor(SearchedTime.Modified);
        var created = new TimeEditor(SearchedTime.Created);
        var error = new TextBlock { Classes = { "error" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var reset = new Button { Content = FindMsg.ClearAllCriteria, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };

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
            ToolTip.SetTip(hidden, Fmt.Sentences(Core.HiddenData.HiddenSearch.Help,
                c.CarriesHiddenData && hiddenScope != Core.HiddenData.HiddenSearch.ScopeId ? FindMsg.ReplaceSavedCriterionText : null).ToString());
        }

        // The criteria as edited, or the reason they cannot be used.
        AdvancedSearchCriteria? Read(out string? problem)
        {
            problem = null;
            var c = new AdvancedSearchCriteria { CarriesHiddenData = hidden.IsChecked == true, HiddenDataScope = hiddenScope,
                AttributesSet = unmappedSet, AttributesClear = unmappedClear };
            if (unresolvedConflicts != 0)
                problem = FindMsg.SavedAttributeConflict;
            if (c.CarriesHiddenData && hiddenScope != Core.HiddenData.HiddenSearch.ScopeId)
                problem = FindMsg.OlderCriterion;
            foreach (var (attribute, box) in attributes)
            {
                if (box.IsChecked == true) c.AttributesSet |= attribute;
                else if (box.IsChecked == false) c.AttributesClear |= attribute;
            }
            var unavailable = NativeSearchPredicates.Issues(c.AttributesSet | c.AttributesClear, OperatingSystem.IsWindows(), nativeScope);
            if (!unavailable.IsEmpty) problem = Fmt.Sentences([.. unavailable.Select(i => Fmt.LabelValue(i.Name, i.Reason)), FindMsg.UseRemoveCriterionText]);
            if (c.CarriesHiddenData && !nativeScope) problem = FindMsg.ExtraDataNotForArchives;
            if (!Size(atLeast.Text, out var least)) problem = FindMsg.AtLeastNeedsNumber(1.5);
            else if (!Size(atMost.Text, out var most)) problem = FindMsg.AtMostNeedsNumber(1.5);
            else
            {
                c.SizeAtLeast = least;
                c.SizeAtLeastUnit = (SizeUnit)Math.Max(0, atLeastUnit.SelectedIndex);
                c.SizeAtMost = most;
                c.SizeAtMostUnit = (SizeUnit)Math.Max(0, atMostUnit.SelectedIndex);
                if (least is { } l && most is { } m && AdvancedSearchCriteria.Bytes(l, c.SizeAtLeastUnit) > AdvancedSearchCriteria.Bytes(m, c.SizeAtMostUnit))
                    problem = FindMsg.SizeRangeEmpty;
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
            void AddRemoval(FileAttributes attribute, LocalizedText name, LocalizedText reason)
            {
                string action = Fmt.LabelValue(FindMsg.RemoveCriterionText, name);
                var remove = new Button { Content = action, HorizontalAlignment = HorizontalAlignment.Left };
                Avalonia.Automation.AutomationProperties.SetName(remove, action);
                remove.Click += (_, _) =>
                {
                    unmappedSet &= ~attribute; unmappedClear &= ~attribute; unresolvedConflicts &= ~attribute;
                    attributes.FirstOrDefault(a => a.Attribute == attribute).Box?.SetCurrentValue(CheckBox.IsCheckedProperty, null);
                    Validate();
                };
                unavailableCriteria.Children.Add(Muted(Fmt.LabelValue(name, reason)));
                unavailableCriteria.Children.Add(remove);
            }
            foreach (var issue in issues) AddRemoval(issue.Attribute, issue.Name, issue.Reason);
            for (int bit = 0; bit < 32; bit++)
            {
                var attribute = (FileAttributes)(1u << bit);
                if ((unresolvedConflicts & attribute) == 0 || issues.Any(i => i.Attribute == attribute)) continue;
                AddRemoval(attribute, NativeSearchPredicates.Name(attribute),
                    FindMsg.CriterionBothWaysText);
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
                Heading(FindMsg.AttributesHeading), attributeRow, unavailableCriteria,
                Muted(FindMsg.AttributeLegend),
                hidden,
                Heading(FindMsg.SizeHeading), sizes,
                Heading(FindMsg.TimeHeading(SearchedTime.Modified)), modified.View,
                Heading(FindMsg.TimeHeading(SearchedTime.Created)), created.View,
                Muted(FindMsg.DatesHelp(DateTime.Today, DateTime.Now)),
                error, reset,
            },
        };
        Validate();
        var answer = await dialogs.ShowCustomAsync(FindMsg.AdvancedCriteriaTitle, body,
            [new DialogButton(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new DialogButton(DialogContractsMsg.Ok, "ok", IsDefault: true)],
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

        public TimeEditor(SearchedTime kind)
        {
            string group = Guid.NewGuid().ToString("N");
            _any = new RadioButton { Content = FindMsg.AnyTime, GroupName = group };
            _within = new RadioButton { Content = FindMsg.InTheLast, GroupName = group };
            _between = new RadioButton { Content = FindMsg.FromTime, GroupName = group };
            _from.PlaceholderText = FindMsg.AnyStart;
            _to.PlaceholderText = FindMsg.AnyEnd;
            Name(_amount, FindMsg.TimeAmount(kind));
            Name(_unit, FindMsg.TimeAmountUnit(kind));
            Name(_from, FindMsg.TimeFrom(kind));
            Name(_to, FindMsg.TimeTo(kind));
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
                            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Word(FindMsg.ToTime), _to } },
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
            // l10n: technical (a number that the person edits and Read parses)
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
            else if (_within.IsChecked == true) return FindMsg.AmountNeeded;
            c.Mode = _within.IsChecked == true ? TimeFilterMode.Within : _between.IsChecked == true ? TimeFilterMode.Between : TimeFilterMode.Any;
            if (c.Mode != TimeFilterMode.Between) return null;
            if (!TimeText.TryRead(_from.Text, end: false, out var from)) return FindMsg.FromNotDate(_from.Text!, DateTime.Now);
            if (!TimeText.TryRead(_to.Text, end: true, out var to)) return FindMsg.ToNotDate(_to.Text!, DateTime.Now);
            c.From = from;
            c.To = to;
            if (from > to) return FindMsg.RangeEndsBeforeStart;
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
        Name(list, FindMsg.IgnoredFolders);
        var add = new TextBox { PlaceholderText = FindMsg.IgnoredFolderPlaceholder };
        Name(add, FindMsg.FolderToSkip);
        var addButton = new Button { Content = DialogContractsMsg.Add, IsEnabled = false };
        var remove = new Button { Content = DialogContractsMsg.Remove, IsEnabled = false };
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
        var guidance = Muted(FindMsg.IgnoredFoldersHelp);
        body.Children.Add(guidance);
        Grid.SetRow(list, 1); body.Children.Add(list);
        Grid.SetRow(add, 2); body.Children.Add(add);
        var actions = DialogLayout.Actions(addButton, remove);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetRow(actions, 3); body.Children.Add(actions);
        var answer = await dialogs.ShowCustomAsync(FindMsg.IgnoredFoldersTitle, body,
            [new DialogButton(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new DialogButton(DialogContractsMsg.Ok, "ok", IsDefault: true)], add, resizable: true,
            behavior: new DialogBehavior { SizeKey = "find.ignored-folders" });
        return answer as string == "ok" ? [.. entries] : null;
    }

    /// <summary>
    /// What makes files duplicates (plan §11): the same name, size, content, or any combination. Returns the choice, or
    /// null when canceled.
    /// </summary>
    public static async Task<DuplicateCriteria?> DuplicatesAsync(IDialogService dialogs)
    {
        var name = new CheckBox { Content = FindMsg.SameName };
        var size = new CheckBox { Content = FindMsg.SameSize, IsChecked = true };
        var content = new CheckBox { Content = FindMsg.SameContent, IsChecked = true };
        ToolTip.SetTip(content, FindMsg.SameContentHelp);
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
                Muted(FindMsg.DuplicatesHelp),
                name, size, content,
            },
        };
        var answer = await dialogs.ShowCustomAsync(FindMsg.FindDuplicatesTitle, body,
            [new DialogButton(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new DialogButton(FindMsg.FindDuplicates, "ok", IsDefault: true)],
            content, canConfirm: () => Chosen() != DuplicateCriteria.None);
        return answer as string == "ok" ? Chosen() : null;
    }

    /// <summary>One line describing saved criteria ("*.log in C:\Logs · containing “error” · at least 1 MB").</summary>
    public static LocalizedText Describe(SearchCriteria c)
    {
        string names = string.IsNullOrWhiteSpace(c.Names) ? "*" : c.Names;
        return Fmt.Parts(c.LookIn.Length > 0 ? FindMsg.NamesInFoldersText(names, c.LookIn) : LocalizedText.Of(MessageArg.Code(names)),
            c.InsideArchives ? FindMsg.InsideArchivesTooText : null,
            c.Text.Length == 0 ? null : c.Hex ? FindMsg.ContainingBytesText(c.Text)
                : c.Unicode ? FindMsg.ContainingTextUnicodeText(c.Text) : FindMsg.ContainingTextText(c.Text),
            c.Advanced.IsEmpty ? null : c.Advanced.Summary());
    }
}
