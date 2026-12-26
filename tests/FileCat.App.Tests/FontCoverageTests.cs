using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Localization;

namespace FileCat.App.Tests;

public sealed class FontCoverageTests
{
    [Theory]
    [InlineData(".LastResort", true)]
    [InlineData("LastResort", true)]
    [InlineData("Lucida Grande", false)]
    [InlineData("", false)]
    public void Font_of_boxes_shows_nothing(string family, bool isLastResort) => Assert.Equal(isLastResort, FontCoverage.IsLastResort(family));

    private static readonly UiLanguage s_chinese = LanguageFixture.Make("zh-Hans", "Chinese (Simplified)", "简体中文", LanguageState.Reviewed, script: "Hans", sample: "文𠮷件");
    private static readonly UiLanguage s_hebrew = LanguageFixture.Make("he", "Hebrew", "עברית", LanguageState.Reviewed, script: "Hebr", sample: "עברית");
    private static readonly UiLanguage s_russian = LanguageFixture.Make("ru", "Russian", "Русский", LanguageState.Reviewed, script: "Cyrl", sample: "Файл");
    private static readonly IReadOnlyList<UiLanguage> s_languages = [LanguageRegistry.English, s_chinese, s_hebrew, s_russian];

    [Fact]
    public void Covered_when_every_sample_character_has_a_face()
    {
        var asked = new List<int>();
        Assert.True(FontCoverage.Covers(s_chinese, character => { asked.Add(character); return true; }));
        Assert.Equal([0x6587, 0x20BB7, 0x4EF6], asked); // The second one takes two code units.
        foreach (int missing in asked) Assert.False(FontCoverage.Covers(s_chinese, character => character != missing));
    }

    [Fact]
    public void Empty_sample_is_covered_without_a_question()
    {
        Assert.True(FontCoverage.Covers(LanguageFixture.Czech, _ => throw new InvalidOperationException("Nobody asks for it.")));
        Assert.True(FontCoverage.Covers(LanguageFixture.Czech)); // No application runs here that could be asked.
        Assert.Null(FontCoverage.NoticeFor(LanguageFixture.Czech));
        Assert.Equal("Čeština", FontCoverage.NameOf(LanguageFixture.Czech));
    }

    [AvaloniaFact]
    public void Notice_at_start_once_per_language_and_recorded()
    {
        using var fixture = new LanguageFixture(stored: "zh-Hans", languages: s_languages, covers: HasLatinLetters);
        Start(fixture);
        Assert.StartsWith("No installed font can show 简体中文 (Chinese (Simplified)). Install the ", fixture.Vm.Notification, StringComparison.Ordinal);
        Assert.False(fixture.Vm.NotificationIsError);
        Assert.Equal(["zh-Hans"], fixture.Stored.FontNoticeShown);

        var before = fixture.Vm.RecentNotifications;
        Start(fixture);
        Assert.Equal(before, fixture.Vm.RecentNotifications);

        // Another language has a notice of its own.
        Assert.True(LanguageChoiceFile.Update(fixture.Services.Paths.SettingsDirectory, edit => edit.Language = "he"));
        Start(fixture);
        Assert.Contains("Hebrew", fixture.Vm.Notification, StringComparison.Ordinal);
        Assert.Equal(["zh-Hans", "he"], fixture.Stored.FontNoticeShown);

        // Every system has a font for Cyrillic letters, so there is nothing to name.
        Assert.True(LanguageChoiceFile.Update(fixture.Services.Paths.SettingsDirectory, edit => edit.Language = "ru"));
        before = fixture.Vm.RecentNotifications;
        Start(fixture);
        Assert.Equal(before, fixture.Vm.RecentNotifications);
        Assert.Equal(["zh-Hans", "he"], fixture.Stored.FontNoticeShown);
    }

    [AvaloniaFact]
    public void Notice_at_start_when_an_argument_names_the_language()
    {
        using var fixture = new LanguageFixture(argument: "he", languages: s_languages, covers: HasLatinLetters);
        LanguageOfferPresenter.Present(fixture.Vm.LanguageSetting.Decision, fixture.Vm);
        Assert.Contains("No installed font can show ", fixture.Vm.Notification, StringComparison.Ordinal);
        Assert.Equal(["he"], fixture.Stored.FontNoticeShown);
    }

    [AvaloniaFact]
    public async Task Notice_is_the_first_paragraph_of_the_restart_prompt()
    {
        using var fixture = new LanguageFixture(languages: s_languages, covers: HasLatinLetters);
        string notice = FontCoverage.NoticeFor(s_chinese)!.ToString();
        for (int round = 0; round < 2; round++) // Every time, although it is recorded the first time.
        {
            await Asked(s_chinese, [notice, "FileCat uses Chinese (Simplified) after a restart."]);
            Assert.Equal(["zh-Hans"], fixture.Stored.FontNoticeShown);
        }
        // Without a font to name, the question is the only paragraph.
        await Asked(s_russian, ["FileCat uses Russian after a restart."]);
        Assert.Equal(["zh-Hans"], fixture.Stored.FontNoticeShown);

        async Task Asked(UiLanguage language, string[] paragraphs)
        {
            var asking = fixture.Vm.OfferRestartAsync(language);
            var card = await fixture.CardWith("Restart now"); // in the language of the windows
            var texts = card.GetVisualDescendants().OfType<TextBlock>().Where(text => paragraphs.Contains(text.Text)).ToList();
            Assert.Equal(paragraphs, texts.Select(text => text.Text));
            Assert.All(texts, text => Assert.Equal(FlowDirection.LeftToRight, text.FlowDirection));
            var buttons = LanguageFixture.ButtonsOf(card);
            Assert.Equal(["Later", "Restart now"], buttons.Select(button => button.Content as string));
            Assert.All(buttons, button => Assert.Equal(FlowDirection.LeftToRight, button.FlowDirection));
            Assert.Equal(string.Join(' ', paragraphs), AutomationProperties.GetHelpText(buttons[1]));
            fixture.Press("Later");
            await asking;
        }
    }

    [Theory]
    [InlineData(HostSystem.Linux, "ubuntu debian", "Install the package fonts-noto-cjk.", "Install the package fonts-noto-core.")]
    [InlineData(HostSystem.Linux, "debian", "Install the package fonts-noto-cjk.", "Install the package fonts-noto-core.")]
    [InlineData(HostSystem.Linux, "fedora", "Install the package google-noto-sans-cjk-vf-fonts.", "Install the package google-noto-sans-hebrew-vf-fonts.")]
    [InlineData(HostSystem.Linux, "rocky rhel centos fedora", "Install the package google-noto-sans-cjk-vf-fonts.", "Install the package google-noto-sans-hebrew-vf-fonts.")]
    [InlineData(HostSystem.Linux, "arch", "Install the package noto-fonts-cjk.", "Install the package noto-fonts.")]
    [InlineData(HostSystem.Linux, "opensuse-tumbleweed opensuse suse", "Install the font Noto Sans CJK SC.", "Install the font Noto Sans Hebrew.")]
    [InlineData(HostSystem.Linux, "", "Install the font Noto Sans CJK SC.", "Install the font Noto Sans Hebrew.")]
    [InlineData(HostSystem.Windows, "", "Install the font Microsoft YaHei UI.", "Install the font Segoe UI.")]
    [InlineData(HostSystem.MacOS, "", "Install the font PingFang SC.", "Install the font Arial Hebrew.")]
    public void Notice_names_the_English_name_and_the_package_or_font_of_the_system(HostSystem system, string distribution, string han, string hebrew)
    {
        string[] words = distribution.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("No installed font can show 简体中文 (Chinese (Simplified)). " + han, Text(s_chinese));
        Assert.Equal("No installed font can show עברית (Hebrew). " + hebrew, Text(s_hebrew));
        Assert.Null(FontCoverage.Notice(s_russian, system, words));

        string Text(UiLanguage language) => TextDirection.StripIsolates(FontCoverage.Notice(language, system, words)!.ToString());
    }

    [Fact]
    public void Distribution_is_read_from_two_keys_of_os_release()
    {
        Assert.Equal(["ubuntu", "debian"], FontCoverage.DistributionOf("PRETTY_NAME=\"Ubuntu 24.04.3 LTS\"\nVERSION_ID=\"24.04\"\nID=ubuntu\nID_LIKE=debian\nUBUNTU_CODENAME=noble\n"));
        Assert.Equal(["rocky", "rhel", "centos", "fedora"], FontCoverage.DistributionOf("ID=\"rocky\"\r\nID_LIKE='rhel  centos fedora'\r\n"));
        Assert.Empty(FontCoverage.DistributionOf("# ID=arch\n=arch\nVARIANT_ID=arch\nID\nID_LIKE=\"\"\n"));
    }

    private static bool HasLatinLetters(UiLanguage language) => language.Sample.Length == 0;

    private static void Start(LanguageFixture fixture) => LanguageOfferPresenter.Present(LanguageFixture.Decide([], fixture.Stored), fixture.Vm);
}
