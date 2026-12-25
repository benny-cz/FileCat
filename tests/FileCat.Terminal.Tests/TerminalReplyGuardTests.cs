using System.Collections.Concurrent;
using FileCat.Core.Commands;
using Terminal.Gui.Drivers;
using Terminal.Gui.Time;

namespace FileCat.Terminal.Tests;

/// <summary>
/// The reply guard of spec §3.9 (M-66), fed by Terminal.Gui's own ANSI input processor on a virtual clock: every reply,
/// whole or split at every offset with gaps of 100, 300 and 1,500 ms, reaches the session as no key; keys typed meanwhile
/// act at once, and a lone Esc waits only for the next event or the guard's end.
/// </summary>
public sealed class TerminalReplyGuardTests
{
    private static readonly string Esc = ((char)0x1B).ToString();
    private static readonly string Bel = ((char)0x07).ToString();

    /// <summary>FileCat's own replies (DECRPM, the width probe's position), and the toolkit's and the look's.</summary>
    private static readonly string[] Replies =
    [
        Esc + "[?7;1$y", Esc + "[?2027;2$y", Esc + "[2;3R", Esc + "[2;2R", Esc + "[?62;22c", Esc + "[12;40R",
        Esc + "]11;rgb:ffff/ffff/ffff" + Bel, Esc + "]11;rgb:0000/0000/0000" + Esc + "\\",
    ];

    private sealed class Harness
    {
        private readonly VirtualTimeProvider _time = new();
        private readonly DateTime _origin;
        private readonly ConcurrentQueue<char> _queue = new();
        private readonly AnsiInputProcessor _processor;
        internal TerminalReplyGuard Guard { get; }
        internal List<TerminalReplyGuard.Input> Delivered { get; } = [];
        internal List<string> Answers { get; } = [];

        internal Harness()
        {
            _origin = _time.Now;
            _processor = new AnsiInputProcessor(_queue, _time);
            LegacyKeyPattern.Install(_processor.GetParser());
            Guard = new TerminalReplyGuard(() => (long)(_time.Now - _origin).TotalMilliseconds);
            Guard.Answered += Answers.Add;
            _processor.KeyDown += (_, key) =>
            {
                var (chord, text) = TerminalKeyTranslation.Translate(key);
                Delivered.AddRange(Guard.Feed(new TerminalReplyGuard.KeyInput(chord, text)));
            };
            _processor.AnsiSequenceSwallowed += (_, swallowed) => Delivered.AddRange(Guard.Feed(new TerminalReplyGuard.SwallowedInput(swallowed)));
            Guard.Open();
        }

        internal void Type(string text)
        {
            foreach (char c in text) _queue.Enqueue(c);
            _processor.ProcessQueue();
        }

        internal void Wait(int milliseconds)
        {
            _time.Advance(TimeSpan.FromMilliseconds(milliseconds));
            _processor.ProcessQueue();
            Delivered.AddRange(Guard.Tick());
        }

        internal IEnumerable<TerminalReplyGuard.KeyInput> Keys => Delivered.OfType<TerminalReplyGuard.KeyInput>();
    }

    private static string Shown(string text) => text.Replace(Esc, "ESC", StringComparison.Ordinal).Replace(Bel, "BEL", StringComparison.Ordinal);

    [Fact]
    public void A_whole_reply_is_an_answer_and_never_a_key()
    {
        foreach (string reply in Replies)
        {
            var harness = new Harness();
            harness.Type(reply);
            harness.Wait(200);
            harness.Wait(3000);
            Assert.True(!harness.Keys.Any(), Shown(reply) + " typed " + string.Join(" ", harness.Keys.Select(key => key.Chord)));
        }
        var decrpm = new Harness();
        decrpm.Type(Esc + "[?7;1$y");
        Assert.Equal([Esc + "[?7;1$y"], decrpm.Answers);
    }

    [Fact]
    public void A_reply_split_at_any_offset_types_nothing_and_answers_nothing()
    {
        foreach (string reply in Replies)
            for (int cut = 1; cut < reply.Length; cut++)
                foreach (int gap in new[] { 100, 300, 1500 })
                {
                    var harness = new Harness();
                    harness.Type(reply[..cut]);
                    harness.Wait(gap);
                    harness.Type(reply[cut..]);
                    harness.Wait(200);
                    harness.Wait(3000);
                    string where = $"{Shown(reply)} cut at {cut} with {gap} ms";
                    Assert.True(!harness.Keys.Any(), where + " typed " + string.Join(" ", harness.Keys.Select(key => key.Chord)));
                    Assert.True(harness.Answers.Count == 0, where + " answered " + string.Join(" ", harness.Answers.Select(Shown)));
                }
    }

    [Fact]
    public void Keys_typed_while_the_guard_lasts_act_at_once()
    {
        var harness = new Harness();
        harness.Type("a");
        harness.Type(Esc + "[A");
        harness.Type("?");
        Assert.Equal(["A", "Up", "?"], harness.Keys.Select(key => key.Chord.Key));
    }

    [Fact]
    public void An_esc_typed_inside_a_reply_waits_beside_it_and_the_replys_tail_is_still_dropped()
    {
        // Review round 2: the Esc reset the reply in progress, and its real tail then acted as the keys 1, $ and y.
        var harness = new Harness();
        harness.Type(Esc + "[?7;");
        harness.Wait(300);
        harness.Type(Esc);
        harness.Wait(100);
        harness.Type("1$y");
        harness.Wait(100);
        Assert.Equal(["Escape"], harness.Keys.Select(key => key.Chord.Key));
        Assert.Empty(harness.Answers);
        // A key after the Esc, which no reply continues: both act, in order.
        var typed = new Harness();
        typed.Type(Esc + "[?7;");
        typed.Wait(300);
        typed.Type(Esc);
        typed.Wait(100);
        typed.Type("x");
        Assert.Equal(["Escape", "X"], typed.Keys.Select(key => key.Chord.Key));
        // A whole reply after the Esc is still read as an answer, and the Esc acts (review round 3, L8).
        var answered = new Harness();
        answered.Type(Esc + "[?7;");
        answered.Wait(300);
        answered.Type(Esc);
        answered.Wait(100);
        answered.Type(Esc + "[?2027;2$y");
        answered.Wait(100);
        Assert.Equal(["Escape"], answered.Keys.Select(key => key.Chord.Key));
        Assert.Equal([Esc + "[?2027;2$y"], answered.Answers);
        // An Esc still held when the guard ends acts then.
        var late = new Harness();
        late.Type(Esc + "[?7;");
        late.Wait(300);
        late.Type(Esc);
        late.Wait(3500);
        Assert.Equal(["Escape"], late.Keys.Select(key => key.Chord.Key));
    }

    [Fact]
    public void A_lone_esc_waits_for_the_next_key_or_the_guards_end()
    {
        var harness = new Harness();
        harness.Type(Esc);
        harness.Wait(100);
        Assert.Empty(harness.Keys);
        harness.Type("x");
        Assert.Equal(["Escape", "X"], harness.Keys.Select(key => key.Chord.Key));
        var alone = new Harness();
        alone.Type(Esc);
        alone.Wait(100);
        Assert.Empty(alone.Keys);
        alone.Wait(3000);
        Assert.Equal(["Escape"], alone.Keys.Select(key => key.Chord.Key));
    }

    [Fact]
    public void Once_the_guard_ends_input_passes_straight_through()
    {
        var harness = new Harness();
        harness.Wait(3100);
        Assert.False(harness.Guard.Active);
        harness.Type(Esc);
        harness.Wait(100);
        Assert.Equal(["Escape"], harness.Keys.Select(key => key.Chord.Key));
    }

    [Fact]
    public void No_reply_FileCat_asks_for_reads_as_a_key_whole_or_cut()
    {
        var keyboard = new AnsiKeyboardParser();
        LegacyKeyPattern.Install(keyboard);
        var replies = new List<string>();
        for (int value = 0; value <= 4; value++)
        {
            replies.Add(Esc + "[?7;" + value + "$y");
            replies.Add(Esc + "[?2027;" + value + "$y");
        }
        replies.Add(Esc + "[2;2R");
        replies.Add(Esc + "[2;3R");
        foreach (string reply in replies)
            for (int length = 2; length <= reply.Length; length++)
                Assert.True(keyboard.IsKeyboard(reply[..length], false) is null, Shown(reply[..length]) + " reads as a key");
    }

    [Fact]
    public void Stream_text_maps_keys_to_the_bytes_a_reply_would_hold()
    {
        Assert.Equal(Esc, TerminalReplyGuard.StreamText(new TerminalReplyGuard.KeyInput(new KeyChord("Escape", KeyMods.None), null)));
        Assert.Equal(Esc + "P", TerminalReplyGuard.StreamText(new TerminalReplyGuard.KeyInput(new KeyChord("P", KeyMods.Alt | KeyMods.Shift), null)));
        Assert.Equal(Bel, TerminalReplyGuard.StreamText(new TerminalReplyGuard.KeyInput(new KeyChord("G", KeyMods.Ctrl), null)));
        Assert.Null(TerminalReplyGuard.StreamText(new TerminalReplyGuard.KeyInput(new KeyChord("Up", KeyMods.None), null)));
        Assert.True(TerminalReplyGuard.IsReply(Esc + "[?7;1$y"));
        Assert.True(TerminalReplyGuard.IsReplyPrefix(Esc + "[?7;1$"));
        Assert.False(TerminalReplyGuard.IsReplyPrefix(Esc + "x"));
        Assert.True(TerminalReplyGuard.IsReply(Esc + "]11;rgb:1/2/3" + Esc + "\\"));
        Assert.False(TerminalReplyGuard.IsReply(Esc + "]11;rgb:1/2/3" + Esc + "x"));
    }
}
