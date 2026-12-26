using System.Runtime.InteropServices;

namespace FileCat.Core.Localization;

/// <summary>
/// Keeps the code of the last failed system call while a text is made. The first text of a process makes locks and opens a
/// catalog, and the runtime reads environment variables for that, which sets the code: a caller that words a failure first and
/// reads the code afterwards would report a wrong one.
/// </summary>
internal readonly ref struct KeptSystemError : IDisposable
{
    private readonly int _code;

    public KeptSystemError() => _code = Marshal.GetLastPInvokeError();

    public void Dispose() => Marshal.SetLastPInvokeError(_code);

    /// <summary>A lock for a static field or a table, both of which can be made by the first text of a process.</summary>
    public static Lock NewLock()
    {
        using var kept = new KeptSystemError();
        return new Lock();
    }
}
