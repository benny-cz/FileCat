using System.Reflection;
using FileCat.Core.Localization;

namespace FileCat.Tests;

/// <summary>
/// The tables of a program's messages: the one of its own assembly and those of the assemblies of FileCat that it refers to,
/// directly or through another.
/// </summary>
internal static class ComponentCatalogs
{
    public static List<MessageTable> Of(Assembly program)
    {
        var tables = new List<MessageTable>();
        var seen = new HashSet<string> { program.GetName().Name! };
        var waiting = new Queue<Assembly>([program]);
        while (waiting.TryDequeue(out var assembly))
        {
            tables.AddRange(assembly.GetTypes().Where(t => t.Name.EndsWith("Catalog", StringComparison.Ordinal) && t.Namespace?.EndsWith(".Messages", StringComparison.Ordinal) == true)
                .Select(t => t.GetProperty("Table", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)).OfType<MessageTable>());
            foreach (var name in assembly.GetReferencedAssemblies())
                if (name.Name is { } simple && (simple == "FileCat" || simple.StartsWith("FileCat.", StringComparison.Ordinal)) && seen.Add(simple))
                    waiting.Enqueue(Assembly.Load(name));
        }
        return tables;
    }

    /// <summary>The list that an entry point gives to <see cref="Loc.Start"/> has every table once, and nothing else.</summary>
    public static void AssertAre(MessageTable[] listed, Assembly program) =>
        Xunit.Assert.Equal(Of(program).Select(t => t.Component).Order(StringComparer.Ordinal), listed.Select(t => t.Component).Order(StringComparer.Ordinal));
}
