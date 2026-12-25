using System.Collections.Concurrent;
using FileCat.Core.Commands;
using Terminal.Gui.Drivers;
using Terminal.Gui.Time;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Keys as the real host delivers them: the bytes a terminal sends go through Terminal.Gui's ANSI input processor, with
/// FileCat's legacy key pattern and X10 report watch installed; the host's key handler drops X10 report bytes and empty
/// keys, and translates each other key through <see cref="TerminalKeyTranslation"/>, as Program.cs does; a swallowed
/// ESC . becomes Alt+. as the host makes it. Tests that send these shapes cannot feed a key the host never produces.
/// </summary>
internal static class HostKeys
{
    /// <summary>The keys and texts the host hands the session for <paramref name="input"/>.</summary>
    internal static IReadOnlyList<(KeyChord Chord, string? Text)> Decode(string input)
    {
        var queue = new ConcurrentQueue<char>();
        var time = new VirtualTimeProvider();
        var processor = new AnsiInputProcessor(queue, time);
        var mouseReports = new X10MouseReportFilter();
        Assert.True(LegacyKeyPattern.Install(processor.GetParser(), mouseReports));
        var keys = new List<(KeyChord Chord, string? Text)>();
        processor.KeyDown += (_, key) =>
        {
            if (!mouseReports.Drops(key)) keys.Add(TerminalKeyTranslation.Translate(key));
        };
        processor.AnsiSequenceSwallowed += (_, swallowed) =>
        {
            if (swallowed == LegacyKeyPattern.AltPeriod) keys.Add((new KeyChord(".", KeyMods.Alt), null));
        };
        foreach (char c in input) queue.Enqueue(c);
        processor.ProcessQueue();
        // A lone Esc is held until the toolkit's wait for a sequence passes.
        for (int i = 0; i < 5; i++)
        {
            time.Advance(TimeSpan.FromMilliseconds(100));
            processor.ProcessQueue();
        }
        return keys;
    }

    /// <summary>Sends <paramref name="input"/> to the session as the host would.</summary>
    internal static void Send(LocalTerminalSession session, string input)
    {
        foreach (var (chord, text) in Decode(input)) session.OnKey(chord, text);
    }
}
