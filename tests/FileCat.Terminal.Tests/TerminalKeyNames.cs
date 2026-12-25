using System.Runtime.CompilerServices;
using FileCat.Core.Localization;

namespace FileCat.Terminal.Tests;

/// <summary>What an entry point of filecat-tui sets for its process. In a test host it sets nothing, so this does.</summary>
internal static class TerminalKeyNames
{
#pragma warning disable CA2255 // Nothing else runs in a test assembly before its first test.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Use() => KeyNames.DefaultUse = KeyNameUse.Terminal;
}
