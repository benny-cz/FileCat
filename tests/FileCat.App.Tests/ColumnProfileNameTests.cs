using FileCat.App.Controls;
using FileCat.Core.Localization;
using FileCat.Core.Metadata;
using FileCat.Core.State;

namespace FileCat.App.Tests;

/// <summary>
/// The names of the built-in column profiles are fixed words in the settings and messages on the screen, until the user makes
/// a profile their own (rule R8 of the plan's §4.12.2).
/// </summary>
public sealed class ColumnProfileNameTests
{
    private const string Pseudo = "qps-ploc";

    private static bool IsPseudo(string text) => text.StartsWith('[') && text.EndsWith(']');

    [Fact]
    public void Built_in_profiles_are_shown_in_the_language_of_the_window()
    {
        var set = new ColumnProfileSet(null);
        Assert.Equal(["Details", "Brief", "Full", "Media", "Links"], set.Profiles.Select(profile => profile.Name));
        Assert.Equal(["Details", "Brief", "Full", "Media", "Links"], Enumerable.Range(0, set.Count).Select(i => set.NameOf(i).ToString()));

        using var scope = Loc.UseForTest(Pseudo);
        Assert.All(Enumerable.Range(0, set.Count), i => Assert.True(IsPseudo(set.NameOf(i).ToString()), set.NameOf(i)));
        // What the settings keep does not follow the language.
        Assert.Equal(["Details", "Brief", "Full", "Media", "Links"], set.ToSettings().Select(profile => profile.Name));
    }

    [Fact]
    public void Another_width_leaves_a_built_in_profile_what_it_is()
    {
        var set = new ColumnProfileSet(null);
        set.SetWidth(0, 1, 90);
        var again = new ColumnProfileSet(set.ToSettings());

        using var scope = Loc.UseForTest(Pseudo);
        Assert.True(IsPseudo(set.NameOf(0).ToString()), set.NameOf(0));
        Assert.True(IsPseudo(again.NameOf(0).ToString()), again.NameOf(0));
    }

    [Fact]
    public void A_profile_that_the_user_changed_keeps_its_own_name()
    {
        var set = new ColumnProfileSet(null);
        var (name, columns) = set.Profiles[0];
        set.Replace([(name, columns[..^1]), ("Mine", columns), ("Brief", columns)]);

        using var scope = Loc.UseForTest(Pseudo);
        Assert.Equal(["Details", "Mine", "Brief"], Enumerable.Range(0, set.Count).Select(i => set.NameOf(i).ToString()));
    }

    [Fact]
    public void The_columns_to_choose_from_follow_the_language_whoever_asked_first()
    {
        static ColumnChoice LinkTarget() => ColumnProfileSet.Choices.Single(choice => choice.Key == "meta:" + BuiltInFields.LinkTarget.Id);
        using (Loc.UseForTest(Pseudo)) Assert.True(IsPseudo(LinkTarget().Title), LinkTarget().Title);
        Assert.Equal("Link target", LinkTarget().Title);
    }
}
