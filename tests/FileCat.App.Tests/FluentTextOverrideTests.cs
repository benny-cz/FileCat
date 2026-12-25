using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.Core.Localization;

namespace FileCat.App.Tests;

/// <summary>The texts of Avalonia's theme come from FileCat's catalog (<c>UI_AND_PLATFORMS.md</c> §4.3). An Avalonia that brings another text or rewords one fails here.</summary>
public sealed class FluentTextOverrideTests
{
    [AvaloniaFact]
    public void List_equals_the_string_keys_of_the_Fluent_theme()
    {
        var own = TextsOfTheTheme();
        Assert.Equal(33, own.Count);
        Assert.Equal(own.Keys.Order(StringComparer.Ordinal), TextsOf(Localized()).Keys.Order(StringComparer.Ordinal));
    }

    [AvaloniaFact]
    public void English_catalog_equals_the_themes_own_texts()
    {
        var (own, set) = (TextsOfTheTheme(), TextsOf(Localized()));
        Assert.Equal(own.OrderBy(text => text.Key, StringComparer.Ordinal), set.OrderBy(text => text.Key, StringComparer.Ordinal));
    }

    [AvaloniaFact]
    public void Every_listed_key_resolves_to_the_catalog_text_under_a_pseudo_language()
    {
        var own = TextsOfTheTheme();
        using var language = Loc.UseForTest("qps-ploc");
        var box = new TextBox();
        var window = Localized(box);
        try
        {
            window.Show();
            foreach (var (key, text) in own)
            {
                Assert.True(box.TryFindResource(key, out object? found), key);
                string shown = Assert.IsType<string>(found);
                Assert.Equal(MessageOf(key), shown);
                Assert.True(shown != text && shown[0] == '[' && shown[^1] == ']', $"{key}: {shown}");
            }
            // The name of a file is filled in by the theme.
            Assert.Contains("{0}", MessageOf("StringManagedFileChooserOverwritePromptFileAlreadyExistsText"), StringComparison.Ordinal);
            // Another window keeps the texts of the application.
            var other = new Window();
            Assert.True(other.TryFindResource("StringTextFlyoutCutText", out object? cut));
            Assert.Equal("Cut", cut);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Message_names_are_the_keys_without_their_prefix()
    {
        const BindingFlags All = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        var names = typeof(FluentMsg).GetProperties(All).Where(property => property.PropertyType == typeof(string)).Select(property => property.Name);
        Assert.Equal(TextsOf(Localized()).Keys.Select(NameOf).Order(StringComparer.Ordinal), names.Order(StringComparer.Ordinal));
    }

    private static Window Localized(Control? content = null)
    {
        var window = new Window { Content = content };
        LocalizedApplication.ApplyTo(window);
        return window;
    }

    private static string? MessageOf(string key) =>
        (string?)typeof(FluentMsg).GetProperty(NameOf(key), BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(null);

    /// <summary>One key is longer than the name of a message may be.</summary>
    private static string NameOf(string key) => key == "StringManagedFileChooserOverwritePromptFileAlreadyExistsText"
        ? "ManagedFileChooserOverwritePromptQuestionText" : key["String".Length..];

    private static Dictionary<string, string> TextsOf(StyledElement element) => element.Resources.Where(resource => resource.Key is string key && key.StartsWith("String", StringComparison.Ordinal))
        .ToDictionary(resource => (string)resource.Key, resource => Assert.IsType<string>(resource.Value), StringComparer.Ordinal);

    /// <summary>Read from an instance of the theme: its package holds compiled styles and no file with the texts.</summary>
    private static Dictionary<string, string> TextsOfTheTheme()
    {
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        Read(new FluentTheme());
        return texts;

        void Read(object? part)
        {
            switch (part)
            {
                case ResourceInclude include: Read(include.Loaded); break;
                case StyleInclude include: Read(include.Loaded); break;
                case IResourceDictionary dictionary:
                    foreach (object key in dictionary.Keys)
                        if (key is string name && name.StartsWith("String", StringComparison.Ordinal) && dictionary[key] is string text) texts.TryAdd(name, text);
                    foreach (var merged in dictionary.MergedDictionaries) Read(merged);
                    break;
                case Styles styles:
                    Read(styles.Resources);
                    foreach (var style in styles) Read(style);
                    break;
                case StyleBase style: Read(style.Resources); break;
            }
        }
    }
}
