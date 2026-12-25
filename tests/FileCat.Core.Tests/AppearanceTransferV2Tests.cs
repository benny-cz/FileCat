using System.Text.Json.Nodes;
using FileCat.Core.State;

namespace FileCat.Core.Tests;

public sealed class AppearanceTransferV2Tests
{
    private const string Prefix = "FileCat-Appearance-2 ";
    private static readonly string CopyId = "user-" + new string('a', 32);
    private static readonly string RuleId = "rule-" + new string('b', 32);

    [Fact]
    public void V2_carries_the_complete_inert_profile_and_leaves_other_settings_alone()
    {
        var source = Sample();
        string text = AppearanceTransferV2.Export(source);
        Assert.StartsWith(Prefix, text);
        Assert.DoesNotContain("private-editor", text);
        Assert.DoesNotContain("private-host", text);
        Assert.DoesNotContain("CheckForUpdates", text);
        Assert.True(AppearanceTransfer.TryParse(text, ["System", "Classic"], out var packet));
        Assert.IsType<AppearanceTransferV2>(packet);
        var target = new AppSettings { DateFormat = "yyyy-MM-dd HH:mm", CheckForUpdates = false };
        packet!.ApplyTo(target);
        Assert.Equal(CopyId, target.Theme);
        Assert.Equal("DejaVu Sans Mono", target.FontFamily);
        Assert.Equal("Liberation Mono", target.Appearance.ListFontFamily);
        Assert.Equal("Menlo", target.Appearance.ContentFontFamily);
        Assert.Equal("#123456", target.Appearance.PresetOverrides["Classic"]["TextArchive"]);
        Assert.Equal("My review theme", target.Appearance.NamedThemes.Single().Name);
        Assert.Equal("*.log", target.Appearance.HighlightRules.Single().Glob);
        Assert.Equal("yyyy-MM-dd HH:mm", target.DateFormat);
        Assert.Null(target.Editor);
        Assert.Empty(target.RemoteProfiles);
        Assert.False(target.CheckForUpdates);
        target.Appearance.HighlightRules[0].Glob = "*.changed";
        var another = new AppSettings();
        packet.ApplyTo(another);
        Assert.Equal("*.log", another.Appearance.HighlightRules.Single().Glob);
        Assert.Equal("*.log", source.Appearance.HighlightRules.Single().Glob);
    }

    [Fact]
    public void V2_review_lists_the_changed_fonts_colors_copies_and_rule_fields()
    {
        var packet = AppearanceTransferV2.Capture(Sample());
        string text = string.Join('\n', packet.DescribeChanges(new AppSettings()));
        Assert.Contains("Interface font", text);
        Assert.Contains("Panel list font", text);
        Assert.Contains("Content font", text);
        Assert.Contains("TextArchive", text);
        Assert.Contains("My review theme", text);
        Assert.Contains("*.log", text);
        Assert.Contains("#112233", text);
    }

    [Fact]
    public void V2_carries_a_profile_larger_than_v1_without_clipping_any_rule()
    {
        var source = Sample();
        for (int i = 1; i < AppearanceCustomizationPolicy.MaxRules; i++)
            source.Appearance.HighlightRules.Add(new PanelHighlightRule
            {
                Id = "rule-" + i.ToString("x32"), Name = "Rule " + i,
                Glob = "*" + i + ".log", NameColor = "#123456",
            });
        string text = AppearanceTransferV2.Export(source);
        Assert.True(text.Length > AppearanceTransferV1.MaxCharacters);
        Assert.True(AppearanceTransfer.TryParse(text, ["Classic"], out var packet));
        var target = new AppSettings();
        packet!.ApplyTo(target);
        Assert.Equal(AppearanceCustomizationPolicy.MaxRules, target.Appearance.HighlightRules.Count);
        Assert.Equal("*63.log", target.Appearance.HighlightRules[^1].Glob);
    }

    [Fact]
    public void V2_refuses_duplicate_unknown_unsafe_and_oversized_input()
    {
        string valid = AppearanceTransferV2.Export(Sample());
        string Change(Action<JsonObject> edit)
        {
            var root = JsonNode.Parse(valid[Prefix.Length..])!.AsObject();
            edit(root);
            return Prefix + root.ToJsonString();
        }
        string[] invalid =
        [
            valid.Replace(Prefix, "FileCat-Appearance-3 ", StringComparison.Ordinal),
            valid.Replace("\"FontFamily\":", "\"FontFamily\":\"A\",\"FontFamily\":", StringComparison.Ordinal),
            Change(root => root["Unexpected"] = true),
            Change(root => root["Appearance"]!["Unsupported"] = true),
            Change(root => root["FontFamily"] = "file:///tmp/font.ttf"),
            Change(root => root["Appearance"]!["ContentFontFamily"] = "C:/font.ttf"),
            Change(root => root["Appearance"]!["PresetOverrides"]!["Classic"]!["TextArchive"] = "script:bad"),
            Change(root => root["Appearance"]!["HighlightRules"]!.AsArray()[0]!["Glob"] = new string('*', 129)),
            Change(root => root["Display"] = ((string)root["Display"]!).Replace(CopyId, "user-" + new string('c', 32), StringComparison.Ordinal)),
            valid + new string(' ', AppearanceTransferV2.MaxCharacters),
        ];
        foreach (string text in invalid)
        {
            Assert.False(AppearanceTransferV2.TryParse(text, out _));
            Assert.False(AppearanceTransfer.TryParse(text, ["System", "Classic"], out _));
        }
        var source = Sample();
        source.FontFamily = "file:///tmp/font.ttf";
        Assert.Throws<IOException>(() => AppearanceTransferV2.Capture(source));
    }

    [Fact]
    public void V1_remains_readable_without_importing_a_custom_profile()
    {
        var source = Sample();
        source.Theme = "Classic";
        string legacy = AppearanceTransferV1.Export(source, ["Classic"]);
        Assert.True(AppearanceTransfer.TryParse(legacy, ["Classic"], out var packet));
        Assert.IsType<AppearanceTransferV1>(packet);
        var target = new AppSettings();
        target.Appearance.ContentFontFamily = "Consolas";
        packet!.ApplyTo(target);
        Assert.Equal("Classic", target.Theme);
        Assert.Equal("Consolas", target.Appearance.ContentFontFamily);
    }

    private static AppSettings Sample()
    {
        var settings = new AppSettings
        {
            Theme = CopyId,
            FontFamily = "DejaVu Sans Mono",
            FontSize = 17,
            DateFormat = "private date format",
            Editor = new ToolDefinition { Executable = "private-editor" },
            RemoteProfiles = [new RemoteProfile { Host = "private-host" }],
            CheckForUpdates = false,
        };
        settings.Appearance.ListFontFamily = "Liberation Mono";
        settings.Appearance.ContentFontFamily = "Menlo";
        settings.Appearance.PresetOverrides["Classic"] = new() { ["TextArchive"] = "#123456" };
        settings.Appearance.NamedThemes.Add(new NamedThemeCopy
        {
            Id = CopyId, Name = "My review theme", BaseTheme = "Classic",
            Overrides = new() { ["Panel"] = "#FAFAFA" },
        });
        settings.Appearance.HighlightRules.Add(new PanelHighlightRule
        {
            Id = RuleId, Name = "Logs", Glob = "*.log", NameColor = "#112233",
            BackgroundColor = "#FFFFFF",
        });
        return settings;
    }
}
