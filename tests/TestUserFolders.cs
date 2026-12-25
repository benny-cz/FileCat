using System.Runtime.CompilerServices;
using FileCat.Core.State;

namespace FileCat.Tests;

/// <summary>
/// Keeps a test process's usual FileCat state out of the account's real application-data folders: everything that
/// resolves without --data (named test profiles, instance servers, journals, scratch) goes to a private folder of this
/// process instead, removed when it exits. Before, the tests that start a named profile's usual instance left an empty
/// profile behind on every run, in the account's own %APPDATA%\FileCat and ~/Library/Application Support/FileCat.
/// </summary>
internal static class TestUserFolders
{
    [ModuleInitializer]
    internal static void Isolate()
    {
        if (AppPaths.UserFoldersForTests is not null) return;
        string root = Path.Combine(Path.GetTempPath(), $"filecat-test-user-{Environment.ProcessId}-{Guid.NewGuid():N}"[..48]);
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(root);
        else Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        AppPaths.UserFoldersForTests = root;
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { Directory.Delete(root, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        };
    }
}
