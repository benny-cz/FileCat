namespace FileCat.Core.Localization;

/// <summary>
/// The languages that a person has put into an order in the settings of the operating system. .NET tells only the first one,
/// and on Linux not even that.
/// </summary>
internal static partial class SystemLanguages
{
    /// <summary>Language tags, the most preferred first; none when the system names none or cannot say.</summary>
    public static IReadOnlyList<string> Read()
    {
        try
        {
            return OperatingSystem.IsWindows() ? ReadWindows()
                : OperatingSystem.IsMacOS() ? ReadMacOS()
                : OfVariables(Environment.GetEnvironmentVariable);
        }
        catch (Exception) // A preference that cannot be read never keeps FileCat from starting.
        {
            return [];
        }
    }
}
