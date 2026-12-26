using System.Text.Json.Nodes;
using FileCat.Core.Localization;
using FileCat.Core.State;

namespace FileCat.Core.Tests;

/// <summary>
/// A state file is known by its kind, and the reason why nothing was saved by a value: neither by the words of a message
/// (<c>CONVERSION_RULES.md</c> §5, T-20 and T-56).
/// </summary>
public sealed class StateFileKindTests
{
    [Fact]
    public void T56_Producer_sets_the_value()
    {
        (StateFileKind Kind, string Name, string Verb)[] kinds =
        [
            (StateFileKind.Settings, "settings", "have"), (StateFileKind.History, "history", "has"),
            (StateFileKind.WindowLayout, "window layout", "has"), (StateFileKind.WorkingSets, "working sets", "have"),
        ];
        Assert.Equal(Enum.GetValues<StateFileKind>(), kinds.Select(k => k.Kind));

        foreach (var (kind, name, verb) in kinds)
        {
            var saved = new JsonObject { ["Sets"] = "no list" };
            var error = Assert.Throws<IOException>(() => StateJsonMerge.MergeArrayById(saved, saved, saved, saved, "Sets", kind));
            Assert.Equal($"Saved {name} {verb} an incompatible Sets field.", error.Message);
        }
    }

    [Fact]
    public void T20_Producer_sets_the_value()
    {
        Assert.Equal(StateSaveProblem.UnverifiedVolume, Fault.Reason<StateSaveProblem>(StateSaveRefusal.UnverifiedVolume()));
        Assert.Equal(StateSaveProblem.UnverifiedVolume, Fault.Reason<StateSaveProblem>(StateSaveRefusal.UnboundEcryptfs()));

        // The same words without the value are any other failure.
        Assert.Equal(StateSaveProblem.None, Fault.Reason<StateSaveProblem>(new IOException(StateSaveRefusal.UnverifiedVolume().Message)));
    }
}
