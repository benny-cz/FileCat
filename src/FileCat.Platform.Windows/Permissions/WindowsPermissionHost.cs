using System.Runtime.InteropServices;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Messages;

namespace FileCat.Platform.Windows.Permissions;

/// <summary>What a process does with Windows permissions; the texts about it are chosen by it.</summary>
internal enum WindowsPermissionRoute { Reader, Propagation, Writer }

/// <summary>
/// The Windows processes whose permission readers and writers have native evidence (G-WIN): native x64, and native Arm64
/// since its smoke passed on Windows 11 on Arm. An x64 copy running emulated on Windows on Arm is neither.
/// </summary>
internal static class WindowsPermissionHost
{
    /// <summary>Why this process cannot use the named Windows permission route, or null when it can.</summary>
    internal static LocalizedText? Refusal(WindowsPermissionRoute route) => Refusal(route, OperatingSystem.IsWindows(), RuntimeInformation.ProcessArchitecture,
        RuntimeInformation.OSArchitecture);

    internal static LocalizedText? Refusal(WindowsPermissionRoute route, bool windows, Architecture process, Architecture os) =>
        !windows ? PermissionsMsg.RouteNeedsWindowsText(route) :
        process == os && process is Architecture.X64 or Architecture.Arm64 ? null :
        os == Architecture.Arm64 ? PermissionsMsg.RouteNeedsArmBuildText(route) :
        PermissionsMsg.RouteNeedsArchitectureText(route);
}
