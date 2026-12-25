using System.Text.Json;
using FileCat.Core.State;

namespace FileCat.Core.Tests;

public sealed class AppearanceCustomizationTests
{
    [Fact]
    public void Old_settings_keep_their_interface_font_and_gain_empty_appearance_defaults()
    {
        var saved = JsonSerializer.Deserialize("""{"SchemaVersion":1,"FontFamily":"Noto Sans"}""",
            StateJsonContext.Default.AppSettings)!;
        Assert.Equal("Noto Sans", saved.FontFamily);
        Assert.Equal(AppearanceValidationResult.Valid,
            AppearanceCustomizationPolicy.Validate(saved.Appearance, out _));
        Assert.Empty(saved.Appearance.PresetOverrides);
        Assert.Empty(saved.Appearance.NamedThemes);
        Assert.Empty(saved.Appearance.HighlightRules);
    }

    [Fact]
    public void Bounded_inert_appearance_round_trips_without_rewriting_built_in_palettes()
    {
        var appearance = new AppearanceCustomization
        {
            PresetOverrides = new() { ["ClassicDark"] = new() { ["TextArchive"] = "#FFBF00" } },
            NamedThemes = [new NamedThemeCopy
            {
                Id = "user-" + new string('a', 32), Name = "Reading", BaseTheme = "ClassicDark",
                Overrides = new() { ["Panel"] = "#CC202020" },
            }],
            HighlightRules = [new PanelHighlightRule
            {
                Id = "rule-" + new string('b', 32), Name = "Encrypted archives", Kind = "File",
                Glob = "*.zip", Attribute = "Encrypted", NameColor = "#00FF00",
                BackgroundColor = "#FF111111",
            }],
            ListFontFamily = "Noto Sans", ContentFontFamily = "DejaVu Sans Mono",
        };
        Assert.Equal(AppearanceValidationResult.Valid, AppearanceCustomizationPolicy.Validate(appearance, out _));
        var bytes = JsonSerializer.SerializeToUtf8Bytes(appearance, StateJsonContext.Default.AppearanceCustomization);
        var loaded = JsonSerializer.Deserialize(bytes, StateJsonContext.Default.AppearanceCustomization)!;
        Assert.Equal(AppearanceValidationResult.Valid, AppearanceCustomizationPolicy.Validate(loaded, out _));
        Assert.Equal("#FFBF00", loaded.PresetOverrides["ClassicDark"]["TextArchive"]);
        Assert.Equal("Reading", Assert.Single(loaded.NamedThemes).Name);
        Assert.Equal("*.zip", Assert.Single(loaded.HighlightRules).Glob);
    }

    [Theory]
    [InlineData("#FFF", false)]
    [InlineData("#001122", true)]
    [InlineData("#80001122", true)]
    [InlineData("#GG1122", false)]
    [InlineData("red", false)]
    public void Colors_have_one_bounded_literal_format(string color, bool valid) =>
        Assert.Equal(valid, AppearanceCustomizationPolicy.ValidColor(color));

    [Fact]
    public void Unknown_tokens_duplicate_names_unbounded_rules_and_paths_are_rejected()
    {
        var appearance = new AppearanceCustomization();
        appearance.PresetOverrides["Classic"] = new() { ["Unknown"] = "#001122" };
        Assert.Equal(AppearanceValidationResult.Invalid, AppearanceCustomizationPolicy.Validate(appearance, out _));
        appearance.PresetOverrides["Classic"].Clear();
        appearance.NamedThemes.Add(new NamedThemeCopy
        {
            Id = "user-" + new string('a', 32), Name = "Classic", BaseTheme = "Classic",
        });
        Assert.Equal(AppearanceValidationResult.Invalid, AppearanceCustomizationPolicy.Validate(appearance, out _));
        appearance.NamedThemes.Clear();
        appearance.HighlightRules.Add(new PanelHighlightRule
        {
            Id = "rule-" + new string('a', 32), Name = "Huge", Glob = new string('*', 129),
        });
        Assert.Equal(AppearanceValidationResult.Invalid, AppearanceCustomizationPolicy.Validate(appearance, out _));
        appearance.HighlightRules.Clear();
        appearance.ContentFontFamily = "file:///tmp/font.ttf";
        Assert.Equal(AppearanceValidationResult.Invalid, AppearanceCustomizationPolicy.Validate(appearance, out _));
    }

    [Fact]
    public void Newer_appearance_schema_stays_read_only_and_unknown_fields_refuse_deserialization()
    {
        var appearance = new AppearanceCustomization { SchemaVersion = 2 };
        Assert.Equal(AppearanceValidationResult.NewerSchema,
            AppearanceCustomizationPolicy.Validate(appearance, out _));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"SchemaVersion":1,"Unknown":"script"}""",
            StateJsonContext.Default.AppearanceCustomization));
    }

    [Fact]
    public void Unicode_rule_names_and_globs_are_preserved_but_unpaired_surrogates_refuse()
    {
        var appearance = new AppearanceCustomization
        {
            HighlightRules = [new PanelHighlightRule
            {
                Id = "rule-" + new string('c', 32), Name = "Café 😀", Glob = "*😀*.txt",
            }],
        };
        Assert.Equal(AppearanceValidationResult.Valid, AppearanceCustomizationPolicy.Validate(appearance, out _));
        appearance.HighlightRules[0].Glob = "*\uD800.txt";
        Assert.Equal(AppearanceValidationResult.Invalid, AppearanceCustomizationPolicy.Validate(appearance, out _));
    }
}
