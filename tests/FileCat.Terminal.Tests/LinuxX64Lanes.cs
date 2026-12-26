using System.Runtime.InteropServices;

namespace FileCat.Terminal.Tests;

/// <summary>
/// What FileCat qualifies for Linux x64 only (CG-1), each on the file systems it names: guarded replacement, archive
/// writing, native edit storage and permission editing on ext4, and reviewed cleanup of an interrupted copy on ext4 and,
/// through filecat-tui's held journal directory, Btrfs. Their tests skip on Linux ARM64 with the reason; it runs
/// everything else (the owner's arm64 runner, 18 December 2026).
/// </summary>
internal static class LinuxX64Lanes
{
    internal static bool Qualified => !OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture == Architecture.X64;

    internal static void Require(string route)
    {
        if (!Qualified) Assert.Skip($"{route} is qualified for Linux x64 only.");
    }
}
