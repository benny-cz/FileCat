using FileCat.Core.Messages;

namespace FileCat.Core.State;

/// <summary>
/// The one "elevated or root" decision (I655; R-M12 made it the shell's): a high-integrity token on Windows, an effective
/// user ID of 0 on Linux and macOS. Such a process keeps out of the saved state of the profile it finds, which the
/// ordinary account can change: it loads the defaults and saves nothing, keeps no log or crash report, and reads, writes
/// and acts on no edit sessions, journals, verification records or trust stores there. Root does so whether HOME is the
/// caller's (sudo -E, or sudo where its configuration keeps HOME) or root's own, as an administrator window does whichever
/// account's profile it opens.
/// </summary>
public static class ProcessAuthority
{
    // Only tests make one, so that no start of FileCat pays for it.
    private static AsyncLocal<bool?>? s_assumed;

    /// <summary>True for a high-integrity token on Windows and for root (an effective user ID of 0) on Linux and macOS.</summary>
    public static bool IsElevatedOrRoot =>
        s_assumed?.Value ?? (OperatingSystem.IsWindows() ? WindowsTokenAuthority.IsHighIntegrity : Environment.IsPrivilegedProcess);

    /// <summary>What such a process runs as on this system: the messages about it have a whole text for each.</summary>
    public static ElevatedAccount Account => AccountOn(OperatingSystem.IsWindows());

    internal static ElevatedAccount AccountOn(bool windows) => windows ? ElevatedAccount.Administrator : ElevatedAccount.Root;

    /// <summary>
    /// Tests: within this asynchronous flow, until disposed, take the process to be elevated or root (or not) whatever its
    /// token or user ID, on any platform. Other tests' flows keep the real answer.
    /// </summary>
    internal static IDisposable Assume(bool elevatedOrRoot)
    {
        var assumed = LazyInitializer.EnsureInitialized(ref s_assumed, () => new AsyncLocal<bool?>());
        bool? previous = assumed.Value;
        assumed.Value = elevatedOrRoot;
        return new Restore(assumed, previous);
    }

    private sealed class Restore(AsyncLocal<bool?> assumed, bool? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            assumed.Value = previous;
        }
    }
}
