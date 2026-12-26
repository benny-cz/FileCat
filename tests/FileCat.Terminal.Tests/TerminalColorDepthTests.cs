using FileCat.Core.Localization;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal.Tests;

/// <summary>
/// The color-depth ladder of M-40 (spec §3.5): each signal on its own, the order between them, and the probes it reads
/// (compiled terminfo entries made with ncurses' tic 6.4, tmux's client features, the Windows console table order).
/// </summary>
public sealed class TerminalColorDepthTests
{
    private sealed class Probes(bool console = false, bool? terminfo = null, bool? tmux = null) : IColorDepthProbes
    {
        internal int TmuxAsked, TerminfoAsked, ConsoleAsked;

        public bool WindowsConsoleTrueColor(out LocalizedText detail)
        {
            ConsoleAsked++;
            detail = TerminalMsg.ConsoleWithVtProcessingText(26100);
            return console;
        }

        public bool? TerminfoDirectColor(string term, out LocalizedText detail)
        {
            TerminfoAsked++;
            detail = TerminalMsg.TerminfoHasCapabilityText("RGB", TerminalEvidence.OutsideText(term));
            return terminfo;
        }

        public bool? TmuxClientRgb()
        {
            TmuxAsked++;
            return tmux;
        }
    }

    private static Func<string, string?> Env(params string[] pairs)
    {
        var values = pairs.Select(pair => pair.Split('=', 2)).ToDictionary(parts => parts[0], parts => parts[1], StringComparer.Ordinal);
        return name => values.TryGetValue(name, out string? value) ? value : null;
    }

    private static ColorDepthDetection Detect(Func<string, string?> env, string? option = null, Probes? probes = null, bool windows = false) =>
        ColorDepthDetector.Detect(env, option, probes ?? new Probes(), windows);

    [Theory]
    [InlineData("none", 0)]
    [InlineData("16", 1)]
    [InlineData("256", 2)]
    [InlineData("TrueColor", 3)]
    public void Step_1_an_explicit_choice_wins_over_every_other_signal(string value, int depth)
    {
        var expected = (TerminalColorDepth)depth;
        var env = Env("NO_COLOR=1", "COLORTERM=truecolor", "WT_SESSION=x", "TERM=xterm-256color");
        var option = Detect(env, value);
        Assert.Equal(expected, option.Depth);
        Assert.Equal(1, option.Step);
        Assert.Equal("--colors=" + ColorDepthDetection.Name(expected), option.Signal);
        var variable = Detect(Env("FILECAT_COLORS=" + value, "NO_COLOR=1", "COLORTERM=truecolor"));
        Assert.Equal(expected, variable.Depth);
        Assert.Equal("FILECAT_COLORS=" + ColorDepthDetection.Name(expected), variable.Signal);
        // The option comes before the variable.
        Assert.Equal(TerminalColorDepth.Colors16, Detect(Env("FILECAT_COLORS=" + value), "16").Depth);
    }

    [Fact]
    public void An_unknown_choice_is_reported_and_the_ladder_goes_on()
    {
        var detection = Detect(Env("TERM=xterm-256color"), "lots");
        Assert.Equal(TerminalColorDepth.Colors256, detection.Depth);
        Assert.Equal(9, detection.Step);
        Assert.Contains("--colors=lots is not none, 16, 256 or truecolor", detection.Problem, StringComparison.Ordinal);
        Assert.Contains("--colors=lots", detection.Describe(), StringComparison.Ordinal);
        var variable = Detect(Env("FILECAT_COLORS=24bit", "COLORTERM=truecolor"));
        Assert.Equal(TerminalColorDepth.TrueColor, variable.Depth);
        Assert.Equal(4, variable.Step);
        Assert.Contains("FILECAT_COLORS=24bit", variable.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Step_2_NO_COLOR_set_and_not_empty_is_monochrome()
    {
        var detection = Detect(Env("NO_COLOR=1", "COLORTERM=truecolor", "WT_SESSION=x"));
        Assert.Equal(TerminalColorDepth.Monochrome, detection.Depth);
        Assert.Equal(2, detection.Step);
        Assert.NotEqual(TerminalColorDepth.Monochrome, Detect(Env("NO_COLOR=", "COLORTERM=truecolor")).Depth);
    }

    [Theory]
    [InlineData("FORCE_COLOR=1", "FORCE_COLOR")]
    [InlineData("FORCE_COLOR=3", "FORCE_COLOR")]
    [InlineData("CLICOLOR_FORCE=yes", "CLICOLOR_FORCE")]
    [InlineData("FORCE_COLOR=", null)]
    [InlineData("FORCE_COLOR=0", null)]
    [InlineData("FORCE_COLOR=false", null)]
    [InlineData("CLICOLOR_FORCE=FALSE", null)]
    public void Step_3_force_color_is_noted_and_never_changes_the_depth(string variable, string? noted)
    {
        var detection = Detect(Env(variable, "TERM=xterm"));
        Assert.Equal(TerminalColorDepth.Colors16, detection.Depth);
        Assert.Equal(noted, detection.ForceColor);
        if (noted is not null) Assert.Contains("cannot raise the depth", detection.Describe(), StringComparison.Ordinal);
        // Under NO_COLOR it stays monochrome.
        Assert.Equal(TerminalColorDepth.Monochrome, Detect(Env(variable, "NO_COLOR=1")).Depth);
    }

    [Theory]
    [InlineData("truecolor")]
    [InlineData("24bit")]
    public void Step_4_COLORTERM_is_truecolor_outside_multiplexers(string value)
    {
        var detection = Detect(Env("COLORTERM=" + value, "TERM=xterm-256color"));
        Assert.Equal(TerminalColorDepth.TrueColor, detection.Depth);
        Assert.Equal(4, detection.Step);
        Assert.Equal(TerminalColorDepth.Colors256, Detect(Env("COLORTERM=yes", "TERM=xterm-256color")).Depth);
    }

    [Theory]
    [InlineData("TMUX=/tmp/tmux-1000/default,1,0", "TERM=tmux-256color")]
    [InlineData("STY=1234.pts-0.host", "TERM=screen-256color")]
    [InlineData("TERM=screen-256color", "LANG=C.UTF-8")]
    [InlineData("TERM=tmux-256color", "LANG=C.UTF-8")]
    public void Steps_4_and_5_are_skipped_inside_tmux_and_GNU_screen(string first, string second)
    {
        var detection = Detect(Env(first, second, "COLORTERM=truecolor", "WT_SESSION=x"), probes: new Probes(terminfo: false, tmux: false));
        Assert.Equal(TerminalColorDepth.Colors256, detection.Depth);
        Assert.Equal(9, detection.Step);
    }

    [Fact]
    public void Step_5_WT_SESSION_is_truecolor()
    {
        var detection = Detect(Env("WT_SESSION=0b6b2b5c", "TERM=xterm-256color"));
        Assert.Equal(TerminalColorDepth.TrueColor, detection.Depth);
        Assert.Equal(5, detection.Step);
        Assert.Equal("WT_SESSION", detection.Signal);
    }

    [Fact]
    public void Step_7_a_local_Windows_console_with_VT_is_truecolor_and_SSH_skips_it()
    {
        var probes = new Probes(console: true);
        var local = Detect(Env(), probes: probes, windows: true);
        Assert.Equal(TerminalColorDepth.TrueColor, local.Depth);
        Assert.Equal(7, local.Step);
        Assert.Contains("build 26100", local.Signal, StringComparison.Ordinal);
        foreach (string ssh in new[] { "SSH_CONNECTION=10.0.0.2 50000 10.0.0.1 22", "SSH_CLIENT=10.0.0.2 50000 22", "SSH_TTY=/dev/pts/0" })
        {
            var remote = Detect(Env(ssh), probes: probes, windows: true);
            Assert.Equal(TerminalColorDepth.Colors16, remote.Depth);
            Assert.Equal(11, remote.Step);
            Assert.Equal("SSH session, no other signal", remote.Signal);
        }
        // Off Windows the console is never asked.
        var unix = new Probes(console: true);
        Assert.Equal(TerminalColorDepth.Colors16, Detect(Env("TERM=xterm"), probes: unix).Depth);
        Assert.Equal(0, unix.ConsoleAsked);
        // An older console (before build 15063) goes on to the later steps.
        Assert.Equal(TerminalColorDepth.Colors256, Detect(Env("TERM=xterm-256color"), probes: new Probes(console: false), windows: true).Depth);
    }

    [Fact]
    public void Step_8_terminfo_RGB_or_Tc_tmux_features_or_a_direct_TERM_is_truecolor()
    {
        var direct = Detect(Env("TERM=xterm-direct"), probes: new Probes(terminfo: false));
        Assert.Equal(TerminalColorDepth.TrueColor, direct.Depth);
        Assert.Equal(8, direct.Step);
        var terminfo = Detect(Env("TERM=xterm-256color"), probes: new Probes(terminfo: true));
        Assert.Equal(TerminalColorDepth.TrueColor, terminfo.Depth);
        Assert.Equal("terminfo RGB (xterm-256color)", terminfo.Signal);
        var tmuxProbes = new Probes(terminfo: false, tmux: true);
        var tmux = Detect(Env("TMUX=/tmp/tmux-1000/default,1,0", "TERM=tmux-256color", "COLORTERM=truecolor"), probes: tmuxProbes);
        Assert.Equal(TerminalColorDepth.TrueColor, tmux.Depth);
        Assert.Equal("tmux client features list RGB", tmux.Signal);
        // tmux is asked only inside tmux.
        var outside = new Probes(terminfo: false, tmux: true);
        Assert.Equal(TerminalColorDepth.Colors256, Detect(Env("TERM=xterm-256color"), probes: outside).Depth);
        Assert.Equal(0, outside.TmuxAsked);
    }

    [Fact]
    public void Step_9_a_256color_TERM_and_step_11_the_rest_may_still_ask_XTGETTCAP_except_in_GNU_screen()
    {
        var xterm = Detect(Env("TERM=xterm-256color"), probes: new Probes(terminfo: false));
        Assert.Equal(TerminalColorDepth.Colors256, xterm.Depth);
        Assert.True(xterm.AskRgb);
        var screen = Detect(Env("TERM=screen-256color", "STY=1.pts-0.host"), probes: new Probes(terminfo: false));
        Assert.Equal(TerminalColorDepth.Colors256, screen.Depth);
        Assert.False(screen.AskRgb);
        var plain = Detect(Env("TERM=xterm"), probes: new Probes(terminfo: null));
        Assert.Equal(TerminalColorDepth.Colors16, plain.Depth);
        Assert.Equal(11, plain.Step);
        Assert.True(plain.AskRgb);
        Assert.Equal("no signal", Detect(Env()).Signal);
        // An explicit choice and NO_COLOR never ask.
        Assert.False(Detect(Env("TERM=xterm"), "16").AskRgb);
        Assert.False(Detect(Env("TERM=xterm", "NO_COLOR=1")).AskRgb);
    }

    [Fact]
    public void Describe_names_the_depth_step_and_signal()
    {
        Assert.Equal("Colors: truecolor (step 5: WT_SESSION)", Detect(Env("WT_SESSION=1")).Describe());
        Assert.Equal("Colors: none (step 2: NO_COLOR)", Detect(Env("NO_COLOR=1")).Describe());
    }

    [Fact]
    public void Tmux_features_are_read_from_its_comma_list()
    {
        Assert.True(SystemColorDepthProbes.TmuxFeaturesListRgb("256,RGB,bpaste,clipboard,mouse,strikethrough,title\n"));
        Assert.False(SystemColorDepthProbes.TmuxFeaturesListRgb("256,bpaste,clipboard,title\n"));
        Assert.False(SystemColorDepthProbes.TmuxFeaturesListRgb("RGBA,256"));
        Assert.False(SystemColorDepthProbes.TmuxFeaturesListRgb(""));
    }

    // Entries compiled by ncurses 6.4's tic -x from FileCat's own test sources: RGB as a boolean (with Tc@ cancelled), Tc,
    // RGB as a number, RGB as a string, neither, and RGB in the 32-bit number format (colors#0x1000000).
    private const string RgbBoolean = "1a013500020003000300040066632d7267622d626f6f6c7c46696c65436174207465737420656e747279207769746820524742206173206120626f6f6c65616e000001005000ffff1800ffff0000020007000d0002000000020005001f0001010000feff0000040007000a001b5d35323b25703125733b25703225730700524742005854004d7300546300";
    private const string TcBoolean = "1a012100020001000200020066632d74637c46696c65436174207465737420656e7472792077697468205463000001005000ffff000007000100000001000300140001000000000003001b5b343a25703125646d00546300536d756c7800";
    private const string RgbNumber = "1a013300020001000200020066632d7267622d6e756d7c46696c65436174207465737420656e7472792077697468205247422061732061206e756d626572000001005000ffff00000700010001000100040010000100080000000000030007001b5b4900415800524742006b78494e00";
    private const string RgbString = "1a013300020001000200020066632d7267622d7374727c46696c65436174207465737420656e747279207769746820524742206173206120737472696e67000001005000ffff00000700000000000200040013000000060000000400382f382f38001b5b3220710052474200536500";
    private const string Neither = "1a012e0002000f000200020066632d706c61696e7c46696c65436174207465737420656e74727920776974686f757420524742206f722054630000015000ffff1800ffffffffffffffffffffffffffffffffffffffff0001ff7fffff0000070002000000010004000f00010100000000030006001b5b32207100415800585400536500";
    // Its header and names, 13 absent 32-bit numbers, colors#0x1000000, then the extended section (RGB and XT).
    private static readonly string DirectEntry = "1e02270000000e000000000066632d6469726563747c46696c654361742033322d626974206e756d62657220666f726d61740000" +
        string.Concat(Enumerable.Repeat("ffffffff", 13)) + "000000010200000000000200070001010000040052474200585400";

    [Fact]
    public void Terminfo_extended_capabilities_are_read_from_compiled_entries()
    {
        var boolean = Terminfo.Parse(Convert.FromHexString(RgbBoolean))!;
        Assert.True(boolean.Has("RGB"));
        Assert.True(boolean.Has("XT"));
        Assert.True(boolean.Has("Ms"));
        Assert.False(boolean.Has("Tc"));
        var tc = Terminfo.Parse(Convert.FromHexString(TcBoolean))!;
        Assert.True(tc.Has("Tc"));
        Assert.True(tc.Has("Smulx"));
        Assert.False(tc.Has("RGB"));
        var number = Terminfo.Parse(Convert.FromHexString(RgbNumber))!;
        Assert.True(number.Has("RGB"));
        Assert.True(number.Has("AX"));
        Assert.True(number.Has("kxIN"));
        var text = Terminfo.Parse(Convert.FromHexString(RgbString))!;
        Assert.True(text.Has("RGB"));
        Assert.True(text.Has("Se"));
        var neither = Terminfo.Parse(Convert.FromHexString(Neither))!;
        Assert.False(neither.Has("RGB"));
        Assert.False(neither.Has("Tc"));
        Assert.True(neither.Has("AX"));
        Assert.True(neither.Has("Se"));
        Assert.Null(Terminfo.Parse([0x1a]));
        Assert.Null(Terminfo.Parse(new byte[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 }));
    }

    [Fact]
    public void Terminfo_in_the_32_bit_number_format_is_read()
    {
        // fc-direct|...: colors#0x1000000, RGB, XT, which tic writes in the 32-bit number format (magic 01036).
        byte[] bytes = Convert.FromHexString(DirectEntry);
        Assert.Equal(0x1E, bytes[0]);
        Assert.Equal(0x02, bytes[1]);
        var entry = Terminfo.Parse(bytes)!;
        Assert.True(entry.Has("RGB"));
        Assert.True(entry.Has("XT"));
        Assert.False(entry.Has("Tc"));
    }

    [Fact]
    public void Terminfo_is_found_under_TERMINFO_by_first_letter_or_its_hex_code()
    {
        string root = Path.Join(Path.GetTempPath(), "filecat-terminfo-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Join(root, "f"));
            File.WriteAllBytes(Path.Join(root, "f", "fc-direct"), Convert.FromHexString(DirectEntry));
            Directory.CreateDirectory(Path.Join(root, "66"));
            File.WriteAllBytes(Path.Join(root, "66", "fc-tc"), Convert.FromHexString(TcBoolean));
            string? Variable(string name) => name == "TERMINFO" ? root : null;
            Assert.True(Terminfo.Find("fc-direct", Variable)!.Has("RGB"));
            Assert.True(Terminfo.Find("fc-tc", Variable)!.Has("Tc"));
            Assert.Null(Terminfo.Find("fc-missing", Variable));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Terminfo_search_refuses_names_that_leave_its_folders()
    {
        Assert.Null(Terminfo.Find("../../etc/passwd", _ => null));
        Assert.Null(Terminfo.Find("", _ => null));
        Assert.Null(Terminfo.Find("x\\y", _ => null));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 4)]
    [InlineData(2, 2)]
    [InlineData(3, 6)]
    [InlineData(4, 1)]
    [InlineData(5, 5)]
    [InlineData(6, 3)]
    [InlineData(7, 7)]
    [InlineData(9, 12)]
    [InlineData(11, 14)]
    [InlineData(12, 9)]
    [InlineData(14, 11)]
    public void The_Windows_console_table_is_mapped_to_ANSI_order(int ansi, int console) =>
        Assert.Equal(console, WindowsConsole.ConsoleIndex(ansi));
}
