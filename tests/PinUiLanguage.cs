using System.Globalization;
using System.Runtime.CompilerServices;

namespace FileCat.Tests;

/// <summary>
/// Texts in English, numbers and dates of the United States: in this process, and the language in every program it starts,
/// whatever the machine and the account use. A test that needs something else gives it to the child's environment or to its
/// own thread.
/// </summary>
internal static class PinUiLanguage
{
#pragma warning disable CA2255 // Nothing else runs in these programs before their first line.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Pin()
    {
        Environment.SetEnvironmentVariable("FILECAT_UI_LANGUAGE", "en");
        if (!IsGlobalizationInvariant())
            CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
    }

    /// <summary>
    /// The runtime then has one culture, and asking for another one throws. A sandboxed worker is started so, and
    /// FileCat.WorkerProbe is built so. .NET looks in this order.
    /// </summary>
    private static bool IsGlobalizationInvariant()
    {
        string? variable = Environment.GetEnvironmentVariable("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT");
        if (variable == "1" || string.Equals(variable, "true", StringComparison.OrdinalIgnoreCase)) return true;
        if (variable == "0" || string.Equals(variable, "false", StringComparison.OrdinalIgnoreCase)) return false;
        return AppContext.TryGetSwitch("System.Globalization.Invariant", out bool isInvariant) && isInvariant;
    }
}
