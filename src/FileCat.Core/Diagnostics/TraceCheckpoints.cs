using System.Diagnostics;
using System.Globalization;

namespace FileCat.Core.Diagnostics;

/// <summary>
/// Release-test-only checkpoints for the mixed-version launch-order traces (terminal gate 1): startup before the first
/// profile write, before and after a live-device scan's consent, and before and after the device opens. They exist only in
/// a build made with <c>-p:FileCatTestHooks=true</c> (FILECAT_TEST_HOOKS); an ordinary build has no call to them and no
/// lookup of their environment variable. With FILECAT_TRACE_DIR naming an existing folder, a checkpoint appends to
/// events.log, writes NAME.ready and waits until NAME.go exists, so a trace can start another FileCat at that moment.
/// </summary>
public static class TraceCheckpoints
{
    /// <summary>Pause at <paramref name="name"/> while a trace asks for it; nothing in an ordinary build.</summary>
    [Conditional("FILECAT_TEST_HOOKS")]
    public static void Pass(string name)
    {
#if FILECAT_TEST_HOOKS
        if (Folder() is not { } folder) return;
        Record(name + " ready");
        File.WriteAllText(Path.Join(folder, name + ".ready"), Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        while (!File.Exists(Path.Join(folder, name + ".go"))) Thread.Sleep(20);
        Record(name + " go");
#endif
    }

    /// <summary>A line in the trace's events.log: time, process, what happened; nothing in an ordinary build.</summary>
    [Conditional("FILECAT_TEST_HOOKS")]
    public static void Record(string what)
    {
#if FILECAT_TEST_HOOKS
        if (Folder() is not { } folder) return;
        string line = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture) + " " +
            Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + " " + what.Replace('\n', ' ') + "\n";
        lock (Gate) File.AppendAllText(Path.Join(folder, "events.log"), line);
#endif
    }

#if FILECAT_TEST_HOOKS
    private static readonly object Gate = new();

    /// <summary>
    /// The answer a traced question gets once NAME.go exists: the first line of NAME.answer ("scan" or "cancel");
    /// null when no trace runs.
    /// </summary>
    public static string? Answer(string name)
    {
        if (Folder() is not { } folder) return null;
        Pass(name);
        string file = Path.Join(folder, name + ".answer");
        string answer = File.Exists(file) ? File.ReadLines(file).FirstOrDefault()?.Trim() ?? "" : "";
        Record(name + " answer " + answer);
        return answer;
    }

    /// <summary>The trace's folder, when FILECAT_TRACE_DIR names an existing one.</summary>
    public static string? Folder() =>
        Environment.GetEnvironmentVariable("FILECAT_TRACE_DIR") is { Length: > 0 } folder && Directory.Exists(folder) ? folder : null;
#endif
}
