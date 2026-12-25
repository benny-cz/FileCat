extern alias tool;

using FileCat.Core.Localization;
using tool::FileCat.Localization.Tool;
using CompiledEntry = tool::FileCat.Core.Localization.RegistryEntry;
using CompiledFormat = tool::FileCat.Core.Localization.RegistryFormat;
using CompiledState = tool::FileCat.Core.Localization.LanguageState;

namespace FileCat.Localization.Tests.Support;

/// <summary>The languages of the fixture registry, in the states that a test wants them to be in.</summary>
internal static class FixtureLanguages
{
    private static readonly Lazy<CompiledEntry[]> Entries = new(Read);

    /// <summary>English and the eleven languages of the first wave, all of them reviewed.</summary>
    public static IReadOnlyList<UiLanguage> FirstWave { get; } =
        LanguageRegistry.Parse(RegistryWriter.Write([.. Entries.Value.Where(e => e.State != CompiledState.Test).Select(e => In(e, "reviewed"))]));

    /// <param name="states">English and these, in the order of the registry: "de reviewed, cs preview, sk disabled, qps-ploc test".</param>
    public static IReadOnlyList<UiLanguage> Of(string states) => LanguageRegistry.Parse(Registry(states));

    /// <summary>The same as the resource that a build of FileCat with these languages holds.</summary>
    public static byte[] Registry(string states)
    {
        var stateOf = states.Split(", ", StringSplitOptions.RemoveEmptyEntries).Select(s => s.Split(' ')).Append(["en", "source"]).ToDictionary(s => s[0], s => s[1]);
        CompiledEntry[] chosen = [.. Entries.Value.Where(e => stateOf.ContainsKey(e.Id)).Select(e => In(e, stateOf[e.Id]))];
        Assert.Equal(stateOf.Count, chosen.Length);
        return RegistryWriter.Write(chosen);
    }

    private static CompiledEntry In(CompiledEntry entry, string state) => entry with
    {
        State = entry.State == CompiledState.Source ? CompiledState.Source : state == "disabled" ? CompiledState.Reviewed : Enum.Parse<CompiledState>(state, ignoreCase: true),
        Enabled = state != "disabled",
    };

    private static CompiledEntry[] Read()
    {
        using var repository = new FixtureRepository();
        return CompiledFormat.Read(new FixtureCatalogs(repository).File(ComponentCompiler.RegistryName), out _)!;
    }
}
