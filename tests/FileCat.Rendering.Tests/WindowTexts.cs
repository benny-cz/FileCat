using System.Runtime.CompilerServices;
using FileCat.Core.Localization;

namespace FileCat.Rendering.Tests;

/// <summary>What the entry point of the desktop application sets for its process. In a test host it sets nothing, so this does.</summary>
internal static class WindowTexts
{
#pragma warning disable CA2255 // Nothing else runs in a test assembly before its first test.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Use() => Loc.IsolationEnabled = true;
}
