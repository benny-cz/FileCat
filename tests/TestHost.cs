using System.Runtime.CompilerServices;
using FileCat.Core.Localization;

namespace FileCat.Tests;

/// <summary>
/// Tests call FileCat's entry points in their own process, several at a time and many times over. There an entry point works
/// out a language and applies nothing, so that every test starts with the texts in English.
/// </summary>
internal static class TestHost
{
#pragma warning disable CA2255 // Nothing else runs in a test assembly before its first test.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Mark() => Loc.TestHost = true;
}
