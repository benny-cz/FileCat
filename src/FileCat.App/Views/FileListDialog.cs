using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FileCat.App.ViewModels;
using FileCat.Core.Localization;
using FileCat.Core.Operations;
using FileCat.Core.Resources;
using FileCat.App.Messages;

namespace FileCat.App.Views;

internal enum FileListDestination { Viewer, Clipboard, TextFile }
internal sealed record FileListDialogResult(FileListRule Rule, bool SelectedOnly, FileListDestination Destination);

/// <summary>The one place where a user composes, previews, saves and runs a metadata-only file-list rule.</summary>
internal static class FileListDialog
{
    private const int MaxNameLength = 80, MaxCustomRules = 50;

    internal static async Task<FileListDialogResult?> ShowAsync(MainViewModel vm, TabViewModel tab)
    {
        var saved = vm.Services.Settings.FileListRules ??= [];
        var allRules = FileListRule.BuiltIns.Concat(saved.Where(r => r is not null &&
            !string.IsNullOrWhiteSpace(r.Name) && r.Name.Length <= MaxNameLength && FileListExport.Validate(r) is null &&
            FileListRule.BuiltInId(r.Name) is null))
            .GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).Take(50).ToList();
        var rules = new ComboBox { ItemsSource = allRules.Select(NameOf).ToArray(), MinWidth = 230 };
        var format = new TextBox { Text = allRules[0].Template, MinWidth = 360,
            PlaceholderText = DialogsMsg.ListFormatHint("{Filename}.{Ext}") };
        AutomationProperties.SetName(format, DialogsMsg.ListFormatName);
        var recursive = new CheckBox { Content = DialogsMsg.ListSubfolders };
        var files = new CheckBox { Content = DialogsMsg.ListFiles, IsChecked = true };
        var folders = new CheckBox { Content = DialogsMsg.ListFolders, IsChecked = true };
        var scope = new ComboBox { ItemsSource = new[] { DialogsMsg.ListAllItems, DialogsMsg.ListSelectedItems },
            SelectedIndex = tab.Listing.HasMarks ? 1 : 0, MinWidth = 230 };
        var destination = new ComboBox { ItemsSource = new[] { DialogsMsg.ListOpenInViewer, DialogsMsg.ListCopyToClipboard, DialogsMsg.ListSaveAsTextFile },
            SelectedIndex = 0, MinWidth = 230 };
        var preview = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            MinHeight = 44, MaxHeight = 64 };
        AutomationProperties.SetName(preview, DialogsMsg.ListExampleName);
        var feedback = new TextBlock { TextWrapping = TextWrapping.Wrap, Classes = { "small" } };
        var save = new Button { Content = DialogsMsg.ListSaveRule };
        var remove = new Button { Content = DialogsMsg.ListRemoveRule };

        // l10n: technical (the name of the rule on screen, which is neither shown nor stored)
        FileListRule Current() => new("Current", format.Text ?? string.Empty,
            recursive.IsChecked == true, files.IsChecked == true, folders.IsChecked == true);

        void Update()
        {
            var rule = Current();
            var error = FileListExport.Validate(rule);
            feedback.Text = error ?? DialogsMsg.ListHelp("{{", "}}");
            preview.Text = error is not null ? DialogsMsg.ListFixFormat : Example(rule, tab, vm);
            remove.IsEnabled = rules.SelectedIndex >= FileListRule.BuiltIns.Length;
        }

        rules.SelectionChanged += (_, _) =>
        {
            if (rules.SelectedIndex < 0 || rules.SelectedIndex >= allRules.Count) return;
            var rule = allRules[rules.SelectedIndex];
            format.Text = rule.Template;
            recursive.IsChecked = rule.Recursive;
            files.IsChecked = rule.IncludeFiles;
            folders.IsChecked = rule.IncludeFolders;
            Update();
        };
        format.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) Update(); };
        recursive.IsCheckedChanged += (_, _) => Update();
        files.IsCheckedChanged += (_, _) => Update();
        folders.IsCheckedChanged += (_, _) => Update();

        save.Click += async (_, _) =>
        {
            if (FileListExport.Validate(Current()) is { } error)
            {
                feedback.Text = error;
                format.Focus();
                return;
            }
            var response = await vm.Dialogs.PromptAsync(new PromptOptions(DialogsMsg.ListSaveRuleTitle, DialogsMsg.ListSaveRulePrompt)
            {
                Text = rules.SelectedIndex >= FileListRule.BuiltIns.Length ? allRules[rules.SelectedIndex].Name : string.Empty,
                Validate = name => string.IsNullOrWhiteSpace(name) || name.Trim().Length > MaxNameLength
                    ? DialogsMsg.ListRuleNameLength(MaxNameLength)
                    : FileListRule.BuiltInId(name.Trim()) is not null || FileListRule.BuiltIns.Any(rule => CatalogNames.Matches(name, BuiltInName(rule)!))
                        ? DialogsMsg.ListRuleNameBuiltIn : null,
            });
            if (response is null) return;
            string name = response.Text.Trim();
            var rule = Current() with { Name = name };
            int existing = saved.FindIndex(r => r is not null && r.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (existing >= 0) saved[existing] = rule;
            else if (saved.Count < MaxCustomRules) saved.Add(rule);
            else { feedback.Text = DialogsMsg.ListRulesFull(MaxCustomRules); return; }
            vm.Services.SaveSettings();
            int slot = allRules.FindIndex(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (slot >= 0) allRules[slot] = rule;
            else { slot = allRules.Count; allRules.Add(rule); }
            rules.ItemsSource = allRules.Select(NameOf).ToArray();
            rules.SelectedIndex = slot;
            feedback.Text = DialogsMsg.ListRuleSaved(name);
        };
        remove.Click += (_, _) =>
        {
            if (rules.SelectedIndex < FileListRule.BuiltIns.Length || rules.SelectedIndex >= allRules.Count) return;
            string name = allRules[rules.SelectedIndex].Name;
            saved.RemoveAll(r => r is not null && r.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            allRules.RemoveAt(rules.SelectedIndex);
            vm.Services.SaveSettings();
            rules.ItemsSource = allRules.Select(NameOf).ToArray();
            rules.SelectedIndex = 0;
        };

        var tokens = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 };
        void AddField([Technical] string token, [DisplayText] string tip)
        {
            var button = new Button { Content = token, Padding = new Thickness(6, 2) };
            ToolTip.SetTip(button, tip);
            button.Click += (_, _) =>
            {
                int a = Math.Min(format.SelectionStart, format.SelectionEnd);
                int b = Math.Max(format.SelectionStart, format.SelectionEnd);
                string text = format.Text ?? string.Empty;
                a = Math.Clamp(a, 0, text.Length); b = Math.Clamp(b, a, text.Length);
                format.Text = text[..a] + token + text[b..];
                format.SelectionStart = format.SelectionEnd = a + token.Length;
                format.Focus();
            };
            tokens.Children.Add(button);
        }
        AddField("{Name}", DialogsMsg.ListNameTip("{Name}"));
        AddField("{Filename}", DialogsMsg.ListFilenameTip("{Filename}"));
        AddField("{Ext}", DialogsMsg.ListExtensionTip("{Ext}"));
        AddField("{Size}", DialogsMsg.ListSizeTip("{Size}"));
        AddField("{Modified}", DialogsMsg.ListModifiedTip("{Modified}", "{Created}"));
        AddField("{Path}", DialogsMsg.ListPathTip("{Path}"));
        AddField("{RelativePath}", DialogsMsg.ListRelativePathTip("{RelativePath}"));
        AddField("{Type}", DialogsMsg.ListTypeTip("{Type}", "File", "Folder"));

        static TextBlock Label([DisplayText] string text) => new() { Text = text, FontWeight = FontWeight.SemiBold };
        static Grid LabeledChoice([DisplayText] string text, ComboBox choice)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("145,*"), ColumnSpacing = 8 };
            row.Children.Add(new TextBlock { Text = text, FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(choice, 1);
            row.Children.Add(choice);
            return row;
        }
        var content = new StackPanel { Spacing = 5, MinWidth = 430, MaxWidth = 600,
            Children =
            {
                LabeledChoice(DialogsMsg.ListWhat, scope),
                new TextBlock { Text = DialogsMsg.ListScopeHelp,
                    TextWrapping = TextWrapping.Wrap, Classes = { "small" } },
                recursive,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { files, folders } },
                LabeledChoice(DialogsMsg.ListFormat, rules), format, tokens,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { save, remove } },
                feedback, Label(DialogsMsg.ListExample), preview,
                LabeledChoice(DialogsMsg.ListSendTo, destination),
                new TextBlock { Text = DialogsMsg.ListMetadataHelp,
                    TextWrapping = TextWrapping.Wrap, Classes = { "small" } },
            } };
        rules.SelectedIndex = 0;
        Update();
        var result = await vm.Dialogs.ShowCustomAsync(DialogsMsg.ListTitle, content,
            [new DialogButton(DialogsMsg.ListCreate, true, IsDefault: true), new DialogButton(DialogContractsMsg.Cancel, false, IsCancel: true)],
            format, () => FileListExport.Validate(Current()) is null &&
                (scope.SelectedIndex != 1 || tab.Listing.HasMarks ||
                 tab.Listing.TryGetFocused(out var focused) && focused.Kind != EntryKind.Parent), resizable: true,
            behavior: new DialogBehavior { DismissOnBackdrop = false, PreferredSize = new Size(700, 520), SizeKey = "file-list.create" });
        return result is true ? new FileListDialogResult(Current(), scope.SelectedIndex == 1,
            (FileListDestination)Math.Max(0, destination.SelectedIndex)) : null;
    }

    /// <summary>What the list of rules shows: a message for a rule that comes with FileCat, else the name that the person gave it.</summary>
    [DisplayText]
    private static string NameOf(FileListRule rule) => BuiltInName(rule) ?? DialogText.WholeName(rule.Name);

    private static LocalizedText? BuiltInName(FileListRule rule) => rule.Id switch
    {
        "names" => DialogsMsg.ListNamesAndFoldersText,
        "all" => DialogsMsg.ListAllInfoText,
        "files" => DialogsMsg.ListFilesOnlyText,
        "paths" => DialogsMsg.ListFullPathsText,
        _ => null,
    };

    /// <summary>One line in the chosen format, or why there is none.</summary>
    [DisplayText]
    private static string Example(FileListRule rule, TabViewModel tab, MainViewModel vm)
    {
        if (tab.Location is not { } root) return DialogsMsg.ListOpenFolder;
        for (int i = 0; i < Math.Min(tab.Listing.VisibleCount, 32); i++)
        {
            var entry = tab.Listing.GetVisible(i);
            if (entry.Kind is not (EntryKind.File or EntryKind.Directory)) continue;
            string path = root.IsFileSystem ? Path.Join(root.Path, entry.Name)
                : vm.Services.Providers.For(root).GetDisplayPath(root).TrimEnd('/', '\\') + "/" + entry.Name;
            return FileListExport.Format(rule.Template, entry, path, entry.Name);
        }
        return DialogsMsg.ListNothingVisible;
    }
}
