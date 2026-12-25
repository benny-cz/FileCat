using System.Runtime.InteropServices;
using FileCat.Archives.Writing;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Terminal.Messages;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using Attribute = Terminal.Gui.Drawing.Attribute;

namespace FileCat.Terminal;

/// <summary>One terminal lifetime shared by the private host and a separately packaged compatibility launcher.</summary>
public static class TerminalEntry
{
    /// <summary>The isolated SSH experiment has its own private fixture and never represents an installed build.</summary>
    public static int RunPrivate(string[] args)
    {
        try
        {
            return PrototypeEntry.Run(TerminalShellIntegration.TakeOptions(TerminalLookHost.TakeOptions(StartLanguage(args))),
                Toolkit, RunSession);
        }
        finally { RestoreTerminalKeyboard(); }
    }

    /// <summary>
    /// The legacy-recognizable apphost takes installed Linux admission before the real local session.
    /// The private disposable fixture remains exclusive to the separate prototype host.
    /// </summary>
    public static int RunPaired(string[] args)
    {
        // The root census pkexec runs for a live-device scan (terminal gate 1), before anything else: it writes nothing
        // but its one-line reply.
        if (OperatingSystem.IsLinux() && args is [Core.State.LinuxRecoveryCensus.Argument, ..])
        {
            Loc.Start(null, StartKind.Worker);
            return Core.State.LinuxRecoveryCensus.RunHelper(args, Console.Out);
        }
        try { return RunPairedCore(args); }
        finally { RestoreTerminalKeyboard(); }
    }

    /// <summary>
    /// The Windows console apphost (also bound to FileCat.dll): the Windows launch marker, paired census and account owner,
    /// then the same local session with the Windows file operations and listing the host supplies.
    /// </summary>
    public static int RunPairedWindows(string[] args, WindowsTerminalServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        // --theme and --colors (spec §3.5 and §3.7) are the look's, --choosedir the shell integration's (I-06); the entry
        // parses the rest.
        args = TerminalShellIntegration.TakeOptions(TerminalLookHost.TakeOptions(StartLanguage(args)));
        if (CommonArguments(args) is { } code) return code;
#if FILECAT_HUMAN_CHECK
        return HumanCheckEntry.RunWindows(args is ["--human-check", ..] ? args[1..] : args, services, RunSession);
#else
        return WindowsTerminalEntry.Run(args, services, RunSession);
#endif
    }

    private static int RunPairedCore(string[] args)
    {
        // Worker arguments are consumed before profile, launch guard, Terminal.Gui or any writable startup root.
        if (args.Length > 0 && (ArchiveWorkerEntry.IsLinuxArgument(args[0]) || ArchiveWorkerEntry.IsMacArgument(args[0])))
        {
            Loc.Start(null, StartKind.Worker);
            return ArchiveWorkerEntry.IsMacArgument(args[0]) ? ArchiveWorkerEntry.RunMac(args) : ArchiveWorkerEntry.RunLinux(args);
        }
        // --theme and --colors (spec §3.5 and §3.7) are the look's, --choosedir the shell integration's (I-06); the entry
        // parses the rest.
        args = TerminalShellIntegration.TakeOptions(TerminalLookHost.TakeOptions(StartLanguage(args)));
        if (CommonArguments(args) is { } code) return code;
#if FILECAT_HUMAN_CHECK
        return HumanCheckEntry.Run(args is ["--human-check", ..] ? args[1..] : args, RunSession);
#else
        return InstalledTerminalEntry.Run(args, RunSession);
#endif
    }

    /// <summary>
    /// Takes off --ui-language, which stands before every other option, and starts the texts in that language. One without its
    /// value stays for the entry's own parser to refuse.
    /// </summary>
    internal static string[] StartLanguage(string[] args)
    {
        var (language, remaining, isInvalid) = LanguageArguments.Take(args, 0);
        Loc.Start(language, StartKind.Terminal, ProcessCatalogs.All);
        return isInvalid ? args : remaining;
    }

    /// <summary>--version, --help and the refused private fixture: the answer, or null for a session's arguments.</summary>
    private static int? CommonArguments(string[] args)
    {
        if (args.Contains("--version"))
        {
            Console.WriteLine(VersionLine());
            return 0;
        }
        if (args.Contains("--help") || args.Contains("-h"))
        {
#if FILECAT_HUMAN_CHECK
            Console.WriteLine(HumanCheckEntry.Help);
#else
            ConsoleText.WriteLine(ConsoleText.Target.Out, InstalledTerminalEntry.Help);
#endif
            return 0;
        }
        if (args is ["--fixture", _])
        {
            InstalledTerminalEntry.Refuse(EntryMsg.FixtureOnlyInTestHostText);
            return 65;
        }
        return null;
    }

    /// <summary>The answer to --version, which programs read: the same in every language.</summary>
    [return: Technical]
    private static string VersionLine()
    {
        string? version = (System.Reflection.Assembly.GetEntryAssembly() ?? typeof(TerminalEntry).Assembly)
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion;
#if FILECAT_HUMAN_CHECK
        return $"filecat-tui {version ?? "unknown"} ({Toolkit}) - human-check build, not a release";
#else
        return $"filecat-tui {version ?? "unknown"} ({Toolkit})";
#endif
    }

    // .NET's Unix console initialization emits smkx (application cursor/keypad mode) on a PTY even for
    // --version and an early guard refusal. Its process exit does not emit rmkx. Restore the shell's normal
    // keyboard mode after the toolkit has disposed, and never put controls into redirected output.
    private static void RestoreTerminalKeyboard()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;
        if (Environment.GetEnvironmentVariable("TERM") is null or "" or "dumb") return;
        const string normalKeyboard = "\u001b[?1l\u001b>";
        try
        {
            if (!Console.IsErrorRedirected) Console.Error.Write(normalKeyboard);
            else if (!Console.IsOutputRedirected) Console.Out.Write(normalKeyboard);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        { /* A severed PTY has no terminal state left to restore. */ }
    }

    private static void RunSession(ITerminalSessionPaths paths)
    {
        // The session outlives each Terminal.Gui application: an editor or shell handoff closes the screen, runs the
        // child in the foreground and opens a fresh application for the same panels, jobs and Operations.
        IApplication? current = null;
        var detached = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        var owner = new OwnerDispatcher(action =>
        {
            if (Volatile.Read(ref current) is { } application) application.Invoke(action);
            else detached.Enqueue(action);
        });
        LocalTerminalSession? session = null;
        Timer? endpointMonitor = null;
        long lostEndpointAt = 0;
        try
        {
            // A terminal whose locale is not UTF-8 (LANG=C) gets ASCII symbols and escaped non-ASCII names.
            TerminalText.AsciiOnly = !TerminalText.LocaleIsUtf8();
            // The color depth (M-40), the theme, the terminal's background guess, the glyph tier and LS_COLORS (spec §3).
            TerminalLookHost.Start(paths);
            TerminalText.NoColor = TerminalLookHost.Depth.Depth == TerminalColorDepth.Monochrome;
            // The look knows now what the terminal can draw. What the terminal answers later comes too late for the language.
            Loc.OpenProfile(paths.SettingsDirectory, TerminalLanguage.CanShow);
            session = new LocalTerminalSession(paths, owner);
            Loc.CommandKeys = session.CommandKeys;
            var live = session;
            using var hangup = PosixSignalRegistration.Create(PosixSignal.SIGHUP, signal =>
            {
                signal.Cancel = true;
                SessionExitCode = 128 + 1;
                live.ForegroundLost();
            });
            using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, signal =>
            {
                signal.Cancel = true;
                SessionExitCode = 128 + 15;
                live.ForegroundLost();
            });
            endpointMonitor = new Timer(_ =>
            {
                if (!UnixTerminalEndpoint.IsLost()) return;
                long now = Environment.TickCount64;
                long firstLoss = Interlocked.CompareExchange(ref lostEndpointAt, now, 0);
                live.ForegroundLost();
                // A dead terminal can strand the toolkit loop. This fixture has no helper processes.
                // Jobs close their journals before publishing a final state. The fixture lock stays held until exit.
                if (firstLoss != 0 && now - firstLoss >= 2000 && !live.HasActiveWork)
                    Environment.Exit(128 + 1);
            }, null, TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100));
            paths.CompleteStartup();
            if (UnixTerminalEndpoint.IsLost()) SessionExitCode = 128 + 1;
            var restarts = new Queue<long>();
            while (true)
            {
                try
                {
                    RunScreen(session, application =>
                    {
                        Volatile.Write(ref current, application);
                        while (detached.TryDequeue(out var pending)) application.Invoke(pending);
                        owner.HostReattached();
                    }, () => Volatile.Write(ref current, null));
                }
                catch (Exception ex) when (ex is not (OutOfMemoryException or InsufficientExecutionStackException) &&
                                           !UnixTerminalEndpoint.IsLost() && AllowRestart(restarts))
                {
                    // A failure inside the toolkit's input or drawing must not end a session that may hold pending decisions
                    // and running jobs: open a fresh screen for the same session (at most three times a minute).
                    session.ScreenRestarted(ex);
                    continue;
                }
                if (UnixTerminalEndpoint.IsLost() || session.TakeHandoff() is not { } handoff) break;
                // The shell or editor gets the normal cursor-key mode, as at exit (the toolkit left application mode on).
                RestoreTerminalKeyboard();
                // Windows: the closed screen's input loop may still wait in a console read that would take the next key.
                TerminalCommandInput.ReleaseScreenRead();
                try { session.HandoffFinished(handoff, handoff.Run()); }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
                { session.HandoffFinished(handoff, -1, ErrorText.ForPeople(ex)); }
            }
        }
        finally
        {
            owner.Stop();
            // --choosedir: the active panel's local folder, for the shell function that started FileCat (I-06).
            if (TerminalShellIntegration.ChooseDirPath is { } chooseDir && session is not null &&
                TerminalShellIntegration.WriteChosenDirectory(chooseDir, session.ChosenDirectory) is { } chooseProblem)
                InstalledTerminalEntry.Refuse(chooseProblem);
            try { session?.Dispose(); }
            finally { endpointMonitor?.Dispose(); }
        }
    }

    /// <summary>
    /// FileCat acts on clicks and the wheel only, so button-event tracking (1002) replaces the toolkit's any-motion tracking
    /// (1003): moving the pointer sends nothing. GNU screen (STY set, outside tmux) before 5.0 reports the mouse only in the
    /// X10 form, whose bytes are typed keys to the toolkit, so FileCat leaves the mouse off there.
    /// </summary>
    private static void ConfigureMouse(IApplication application)
    {
        try
        {
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("STY")) &&
                string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TMUX")))
            {
                application.Mouse.IsMouseDisabled = true;
                return;
            }
            application.Driver?.WriteRaw(MouseButtonEventTracking);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException or ObjectDisposedException)
        { /* Without a usable driver the toolkit's own mouse modes stay; X10 reports are still filtered. */ }
    }

    /// <summary>Any-motion tracking off, button-event tracking on; the report formats stay as the toolkit set them.</summary>
    [Technical]
    internal static readonly string MouseButtonEventTracking = (char)0x1B + "[?1003l" + (char)0x1B + "[?1002h";

    /// <summary>
    /// Button-event and plain tracking off, sent before the toolkit restores the terminal (it turns off only the modes it
    /// set itself): a terminal that keeps each mode apart would otherwise go on sending clicks to the shell.
    /// </summary>
    [Technical]
    internal static readonly string MouseTrackingOff = (char)0x1B + "[?1002l" + (char)0x1B + "[?1000l";

    /// <summary>
    /// DECSCUSR 0, the terminal's own cursor shape, sent with the mouse modes before a suspend or exit: FileCat shows its
    /// resting cursor as an underline (M-65), and the toolkit does not restore the shape it found.
    /// </summary>
    [Technical]
    internal static readonly string CursorShapeReset = (char)0x1B + "[0 q";

    /// <summary>Raw output through the toolkit's driver; a terminal that is gone takes nothing.</summary>
    private static void WriteRaw(IApplication application, string text)
    {
        try { application.Driver?.WriteRaw(text); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException or ObjectDisposedException)
        { /* The terminal is gone. */ }
    }

    private static void ReleaseMouse(IApplication application)
    {
        // The terminal's own title comes back with the mouse modes when FILECAT_TITLE set one (I-06), and its bidi, autowrap
        // and grapheme modes as FileCat found them (M-66).
        try
        {
            application.Driver?.WriteRaw(MouseTrackingOff + CursorShapeReset + TerminalModes.EndSequence() +
                (TerminalShellIntegration.TitleEnabled ? TerminalShellIntegration.TitlePop : ""));
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException or ObjectDisposedException)
        { /* The terminal is gone: nothing to restore. */ }
    }

    /// <summary>
    /// Ask the terminal for its background color (OSC 11), once per process: its answer decides the ANSI table (and System's
    /// theme) over COLORFGBG's guess, and applies with one full repaint (spec §3.6). Under NO_COLOR it is not asked.
    /// </summary>
    private static void AskBackground(IApplication application)
    {
        if (TerminalLookHost.BackgroundAsked || TerminalLookHost.Depth.Depth == TerminalColorDepth.Monochrome) return;
        TerminalLookHost.BackgroundAsked = true;
        try
        {
            if (application.Driver is not { } driver) return;
            var query = global::Terminal.Gui.Drivers.EscSeqUtils.OSC_QueryBackgroundColor;
            driver.QueueAnsiRequest(new global::Terminal.Gui.Drivers.AnsiEscapeSequenceRequest
            {
                Request = query.Request,
                Terminator = query.Terminator,
                Value = query.Value,
                ResponseReceived = response =>
                {
                    if (LightColorReply(response) is { } light) TerminalLookHost.BackgroundAnswered(light);
                },
                Abandoned = () => { },
            });
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException or ObjectDisposedException)
        { /* No answer: the table chosen from the environment stays. */ }
    }

    /// <summary>
    /// The width probe (M-66, spec §3.9), once per process and never on an ASCII screen. It goes through the toolkit's
    /// scheduler, which holds it while the toolkit's own cursor question is outstanding, so neither reply is taken for the
    /// other. A reply for row 2, column 3, says the terminal draws ambiguous characters wide; the cells the probe printed on
    /// are drawn again whatever the answer, or when none comes.
    /// </summary>
    private static void AskAmbiguousWidth(IApplication application, FileCatScreen screen)
    {
        if (TerminalModes.ProbeSent || TerminalText.AsciiOnly) return;
        TerminalModes.ProbeSent = true;
        void Repaint()
        {
            try
            {
                application.Invoke(() =>
                {
                    application.ClearScreenNextIteration = true;
                    screen.ForceFullRepaint();
                });
            }
            catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException) { }
        }
        try
        {
            if (application.Driver is not { } driver) return;
            driver.QueueAnsiRequest(new global::Terminal.Gui.Drivers.AnsiEscapeSequenceRequest
            {
                Request = TerminalModes.WidthProbe,
                Terminator = "R",
                ResponseReceived = reply =>
                {
                    if (TerminalModes.ProbeAnswer(reply) == true) TerminalLookHost.AmbiguousWideAnswered();
                    Repaint();
                },
                Abandoned = Repaint,
            });
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException or ObjectDisposedException)
        { /* No answer: ambiguous characters stay one cell, as the environment suggests. */ }
    }

    /// <summary>
    /// Whether an OSC 10/11 color reply ("rgb:ffff/ffff/ffff", with or without its escape framing) is a light color: its
    /// relative luminance is above one half. Null when the reply holds no color.
    /// </summary>
    internal static bool? LightColorReply(string? reply)
    {
        if (reply is null) return null;
        var match = System.Text.RegularExpressions.Regex.Match(reply,
            "rgba?:([0-9a-fA-F]{1,4})/([0-9a-fA-F]{1,4})/([0-9a-fA-F]{1,4})");
        if (!match.Success) return null;
        double Channel(string hex)
        {
            double value = Convert.ToInt32(hex, 16) / (Math.Pow(16, hex.Length) - 1);
            return value <= 0.03928 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        double luminance = 0.2126 * Channel(match.Groups[1].Value) + 0.7152 * Channel(match.Groups[2].Value) +
            0.0722 * Channel(match.Groups[3].Value);
        return luminance > 0.5;
    }

    /// <summary>
    /// The exit status of the session that ran: 0, or 128 plus the signal that ended it (SIGHUP 129, SIGTERM 143), so a
    /// shell or a supervising script can tell that its work was canceled.
    /// </summary>
    internal static int SessionExitCode { get; private set; }

    /// <summary>True (and recorded) when fewer than three screen restarts happened in the last minute.</summary>
    private static bool AllowRestart(Queue<long> restarts)
    {
        long now = Environment.TickCount64;
        while (restarts.Count > 0 && now - restarts.Peek() > 60_000) restarts.Dequeue();
        if (restarts.Count >= 3) return false;
        restarts.Enqueue(now);
        return true;
    }

    /// <summary>
    /// Terminal.Gui's one 16-color switch, set after <c>Init</c> (which writes its own value): true whenever the frame uses the
    /// terminal's palette, false only for a painted theme at truecolor (spec §3.13).
    /// </summary>
    private static void ApplyColorSwitch(IApplication application)
    {
        try { if (application.Driver is { } driver) driver.Force16Colors = TerminalLook.Current.Force16Colors; }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ObjectDisposedException) { }
    }

    /// <summary>The driver of the toolkit that writes ANSI sequences, and the toolkit in the answer to --version.</summary>
    [Technical]
    private const string Driver = "ansi", Toolkit = "Terminal.Gui 2.6.0 / ANSI";

    /// <summary>One Terminal.Gui application over the session, until it quits or requests a foreground handoff.</summary>
    private static void RunScreen(LocalTerminalSession session, Action<IApplication> attached, Action detached)
    {
        var application = global::Terminal.Gui.App.Application.Create();
        Action? draw = null, stop = null, suspend = null, repaint = null, look = null;
        Action<string>? write = null;
        try
        {
            application.Init(Driver);
            // Before any input is read: decode the legacy CSI keys the toolkit would otherwise fail on, and mark X10 mouse
            // reports, whose bytes the key handler below drops.
            var mouseReports = new X10MouseReportFilter();
            LegacyKeyPattern.Install(application, mouseReports);
            ConfigureMouse(application);
            ApplyColorSwitch(application);
            using var screen = new FileCatScreen(session);
            // M-66: before the first frame, explicit bidi, autowrap off and, where FileCat turned it on, grapheme clusters; the
            // first start also asks how autowrap and mode 2027 are set. For a while after any question (the toolkit asks its
            // own at every start), input goes through the reply guard, so no part of a reply acts as a key.
            var guard = new TerminalReplyGuard(() => Environment.TickCount64);
            guard.Open();
            WriteRaw(application, TerminalModes.StartSequence(Environment.TickCount64));
            bool leaving = false;
            guard.Answered += reply =>
            {
                if (TerminalModes.Answered(reply, Environment.TickCount64, out bool changed) is { } answer) WriteRaw(application, answer);
                if (!changed) return;
                application.ClearScreenNextIteration = true;
                screen.ForceFullRepaint();
            };
            void Deliver(TerminalReplyGuard.Input input)
            {
                if (leaving) return;
                if (input is TerminalReplyGuard.KeyInput key) session.OnKey(key.Chord, key.Text);
                else if (input is TerminalReplyGuard.SwallowedInput swallowed && swallowed.Text == LegacyKeyPattern.AltPeriod)
                    session.OnKey(new KeyChord(".", KeyMods.Alt), null);
            }
            // The width probe (spec §3.9), once per process: the toolkit's scheduler sends it after its own cursor question.
            AskAmbiguousWidth(application, screen);
            // A new look (the terminal's background answer, the OS's appearance, the picker) repaints every row once.
            look = () =>
            {
                // An answer can land from a background read while this screen closes; the next screen paints in full anyway.
                try
                {
                    application.Invoke(() =>
                    {
                        ApplyColorSwitch(application);
                        application.ClearScreenNextIteration = true;
                        screen.ForceFullRepaint();
                    });
                }
                catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException) { }
            };
            TerminalLookHost.Changed += look;
            // The terminal's own answer to OSC 11 tells its background, over COLORFGBG's guess (spec §3.6).
            AskBackground(application);
            // FILECAT_TITLE (I-06): the terminal's own title is saved first and restored when the screen closes.
            bool titled = TerminalShellIntegration.TitleEnabled;
            string? shownTitle = null;
            if (titled) WriteRaw(application, TerminalShellIntegration.TitlePush);
            // Draw only when a cell or the cursor would change: an idle screen with a waiting job sends nothing.
            draw = () =>
            {
                if (screen.HasChanges()) screen.SetNeedsDraw();
                if (titled && session.WindowTitle is { } title && title != shownTitle)
                {
                    shownTitle = title;
                    WriteRaw(application, TerminalShellIntegration.TitleSequence(title));
                }
            };
            // A reply still on its way would reach the shell, an editor or the parent shell: leaving waits until the guard ends,
            // with keys dropped meanwhile (M-66, spec §3.9).
            Action? waitingLeave = null;
            void Leave(Action action, bool stopping)
            {
                if (leaving)
                {
                    // A stop while a suspend waits takes its place: a quit or SIGTERM never ends in a suspend.
                    if (stopping) waitingLeave = action;
                    return;
                }
                long wait = guard.Until - Environment.TickCount64;
                if (wait <= 0)
                {
                    action();
                    return;
                }
                leaving = true;
                waitingLeave = action;
                session.WaitForTerminalReplies();
                application.AddTimeout(TimeSpan.FromMilliseconds(wait), () =>
                {
                    leaving = false;
                    waitingLeave?.Invoke();
                    return false;
                });
            }
            void Suspend()
            {
                try
                {
                    ReleaseMouse(application);
                    (application.Driver ?? throw Fault.New<IOException>(EntryMsg.TerminalDriverUnavailableText)).Suspend();
                    if (Console.IsInputRedirected || Console.IsOutputRedirected ||
                        !UnixTerminalJobControl.CanSuspend() || UnixTerminalEndpoint.IsLost())
                    {
                        session.ForegroundLost();
                        return;
                    }
                    session.ForegroundResumed();
                    // The toolkit re-sends its own mouse modes on resume, and FileCat its bidi, autowrap and grapheme modes (M-66).
                    ConfigureMouse(application);
                    WriteRaw(application, TerminalModes.StartSequence(Environment.TickCount64));
                    guard.Open();
                    screen.ForceFullRepaint();
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException)
                {
                    session.ForegroundLost();
                }
            }
            stop = () => Leave(application.RequestStop, stopping: true);
            suspend = () => Leave(Suspend, stopping: false);
            session.Changed += draw;
            session.StopRequested += stop;
            session.HandoffRequested += stop;
            session.SuspendRequested += suspend;
            repaint = () =>
            {
                application.ClearScreenNextIteration = true;
                screen.ForceFullRepaint();
            };
            session.RepaintRequested += repaint;
            // OSC 52 (M-50): only when the person copies and FILECAT_OSC52 allows it, through the driver like its own output.
            write = sequence =>
            {
                try { application.Driver?.WriteRaw(sequence); }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException or ObjectDisposedException)
                { /* The terminal is gone: there is nothing to copy to. */ }
            };
            session.TerminalWriteRequested += write;
            application.Keyboard.KeyDown += (_, key) =>
            {
                key.Handled = true;
                if (mouseReports.Drops(key)) return;
                var (chord, text) = TerminalKeyTranslation.Translate(key);
                // Whether keys come through the kitty keyboard protocol, which Terminal.Gui enables where it is supported
                // (H-14): without it Ctrl+Backspace is Backspace.
                TerminalInput.KittyKeyboard = application.Driver?.KittyKeyboardCapabilities?.IsSupported == true;
                foreach (var input in guard.Feed(new TerminalReplyGuard.KeyInput(chord, text))) Deliver(input);
            };
            application.Paste += (_, paste) =>
            {
                paste.Handled = true;
                session.OnPaste(paste.Text);
            };
            // What the toolkit swallows goes through the reply guard (M-66): a whole reply to FileCat's questions is read there,
            // a part of one is dropped. Alt+. where Alt arrives as an Esc prefix (I-07) comes through it too: the toolkit's Alt
            // pattern takes letters, digits, _ and controls only, so it swallows ESC ., which starts no reply.
            if (application.Driver?.GetInputProcessor() is { } inputProcessor)
                inputProcessor.AnsiSequenceSwallowed += (_, swallowed) =>
                {
                    foreach (var input in guard.Feed(new TerminalReplyGuard.SwallowedInput(swallowed))) Deliver(input);
                };
            application.Mouse.MouseEvent += (_, mouse) =>
            {
                var flags = mouse.Flags;
                // Shift+click is often the terminal's own selection, so a right click marks too; a double click opens.
                TerminalMouseAction? action = flags.HasFlag(MouseFlags.WheeledUp) ? TerminalMouseAction.WheelUp :
                    flags.HasFlag(MouseFlags.WheeledDown) ? TerminalMouseAction.WheelDown :
                    flags.HasFlag(MouseFlags.LeftButtonDoubleClicked) ? TerminalMouseAction.Open :
                    flags.HasFlag(MouseFlags.RightButtonClicked) ? TerminalMouseAction.ToggleMark :
                    flags.HasFlag(MouseFlags.LeftButtonClicked) ? flags.HasFlag(MouseFlags.Shift)
                        ? TerminalMouseAction.ToggleMark : TerminalMouseAction.Focus : null;
                if (action is { } input)
                    mouse.Handled = session.OnMouse(mouse.ScreenPosition.X, mouse.ScreenPosition.Y, input);
            };
            application.AddTimeout(TimeSpan.FromMilliseconds(150), () =>
            {
                // A held Esc that began no reply acts once the guard ends (M-66).
                foreach (var input in guard.Tick()) Deliver(input);
                session.PollViewer();
                if (session.HasActiveWork && screen.HasChanges()) screen.SetNeedsDraw();
                return true;
            });
            attached(application);
            try { application.Run(screen); }
            finally { detached(); }
        }
        finally
        {
            if (draw is not null) session.Changed -= draw;
            if (stop is not null)
            {
                session.StopRequested -= stop;
                session.HandoffRequested -= stop;
            }
            if (suspend is not null) session.SuspendRequested -= suspend;
            if (repaint is not null) session.RepaintRequested -= repaint;
            if (write is not null) session.TerminalWriteRequested -= write;
            if (look is not null) TerminalLookHost.Changed -= look;
            if (!UnixTerminalEndpoint.IsLost())
            {
                ReleaseMouse(application);
                application.Dispose();
            }
        }
    }

    /// <summary>A role's resolved style as Terminal.Gui draws it: the terminal's default, one of its 16 colors, or 24-bit.</summary>
    internal static Attribute ToAttribute(RoleStyle style)
    {
        static Color Convert(TermColor color) => color.Kind switch
        {
            TermColorKind.Default => Color.None,
            TermColorKind.Indexed => new Color(Name16(color.Value)),
            _ => new Color(color.Rgb.R, color.Rgb.G, color.Rgb.B),
        };
        var text = (style.Bold ? TextStyle.Bold : TextStyle.None) | (style.Underline ? TextStyle.Underline : TextStyle.None) |
            (style.Reverse ? TextStyle.Reverse : TextStyle.None) | (style.Italic ? TextStyle.Italic : TextStyle.None);
        return new Attribute(Convert(style.Foreground), Convert(style.Background), text);
    }

    /// <summary>Terminal.Gui's name for ANSI color index <paramref name="index"/> (its names follow the PC's order).</summary>
    internal static ColorName16 Name16(int index) => index switch
    {
        0 => ColorName16.Black, 1 => ColorName16.Red, 2 => ColorName16.Green, 3 => ColorName16.Yellow,
        4 => ColorName16.Blue, 5 => ColorName16.Magenta, 6 => ColorName16.Cyan, 7 => ColorName16.Gray,
        8 => ColorName16.DarkGray, 9 => ColorName16.BrightRed, 10 => ColorName16.BrightGreen, 11 => ColorName16.BrightYellow,
        12 => ColorName16.BrightBlue, 13 => ColorName16.BrightMagenta, 14 => ColorName16.BrightCyan, _ => ColorName16.White,
    };

    private sealed class FileCatScreen : Runnable
    {
        private readonly LocalTerminalSession _session;
        private readonly Dictionary<(TerminalRole, TerminalRegion, int), Attribute> _attributes = new();
        private TerminalLook? _attributesLook;
        private ComposedCell[][]? _previousRows;
        private TerminalLook? _previousLook;
        private (int X, int Y)? _previousCursor, _previousFocus;
        /// <summary>
        /// How the cursor shows where it rests at the start of the focused row (M-65). Terminal.Gui 2.6 parks a hidden cursor
        /// at the top-left corner, where screen readers and magnifiers would follow it, so by default it shows there as a
        /// steady underline. FILECAT_CURSOR=visible uses the terminal's own cursor shape; hidden parks it, hidden, as before.
        /// </summary>
        private static readonly global::Terminal.Gui.Drivers.CursorStyle? FocusCursorStyle =
            Environment.GetEnvironmentVariable("FILECAT_CURSOR")?.Trim().ToLowerInvariant() switch
            {
                "hidden" => null,
                "visible" => global::Terminal.Gui.Drivers.CursorStyle.Default,
                _ => global::Terminal.Gui.Drivers.CursorStyle.SteadyUnderline,
            };
        private int _previousWidth, _previousHeight;
        private int _resizeRepaints = 1;

        internal FileCatScreen(LocalTerminalSession session)
        {
            _session = session;
            Width = Dim.Fill();
            Height = Dim.Fill();
        }

        internal void ForceFullRepaint()
        {
            _previousRows = null;
            _resizeRepaints = 5;
            SetNeedsDraw();
        }

        // The default View redraw clears its whole viewport before OnDrawingContent. This screen owns every cell.
        protected override bool OnClearingViewport() => true;

        protected override void OnViewportChanged(DrawEventArgs e)
        {
            _previousRows = null;
            _resizeRepaints = 5;
            base.OnViewportChanged(e);
        }

        /// <summary>True when drawing now would change a cell or the cursor; nothing is sent to the terminal otherwise.</summary>
        internal bool HasChanges()
        {
            int width = Viewport.Width, height = Viewport.Height;
            if (_previousRows is null || _resizeRepaints > 0 || width != _previousWidth || height != _previousHeight ||
                _previousRows.Length != height || !ReferenceEquals(_previousLook, TerminalLook.Current)) return true;
            var frame = _session.Render(width, height);
            var rows = frame.Compose(TerminalLook.Current).Rows;
            for (int row = 0; row < height; row++)
                if (!_previousRows[row].AsSpan().SequenceEqual(rows[row])) return true;
            return frame.Cursor != _previousCursor || frame.Focus != _previousFocus;
        }

        private Attribute AttributeOf(ComposedCell cell, TerminalLook look)
        {
            if (!ReferenceEquals(_attributesLook, look))
            {
                _attributes.Clear();
                _attributesLook = look;
            }
            var key = (cell.Role, cell.Region, cell.Ls);
            if (!_attributes.TryGetValue(key, out var attribute))
                _attributes[key] = attribute = ToAttribute(ComposedFrame.StyleOf(cell, look));
            return attribute;
        }

        protected override bool OnDrawingContent(DrawContext? context)
        {
            int width = Viewport.Width, height = Viewport.Height;
            var look = TerminalLook.Current;
            var frame = _session.Render(width, height);
            var rows = frame.Compose(look).Rows;
            if (_previousWidth != width || _previousHeight != height) _resizeRepaints = 5;
            bool full = _previousRows is null || _resizeRepaints > 0 || !ReferenceEquals(_previousLook, look);
            if (_resizeRepaints > 0) _resizeRepaints--;
            var text = new System.Text.StringBuilder(width);
            for (int row = 0; row < height; row++)
            {
                if (!full && _previousRows![row].AsSpan().SequenceEqual(rows[row])) continue;
                // Every cell of the row, in spans of one role: blanks take their region's page, so no cell keeps an old color.
                var cells = rows[row];
                // A row with ambiguous characters the terminal draws wide (M-66) is written as one run from its first column:
                // the toolkit counts each such character as one cell, so each span goes where the toolkit's own count puts it,
                // and the terminal's wider glyphs carry the rest of the row to FileCat's columns. The blanks the toolkit then
                // has left over are written past the row's end: with autowrap off they all land on its last column, which the
                // frame keeps blank.
                bool shifted = ComposedFrame.AmbiguousWideCount(cells) > 0;
                int column = 0;
                for (int x = 0; x < cells.Length;)
                {
                    int start = x;
                    var cell = cells[x];
                    text.Clear();
                    while (x < cells.Length && cells[x].Role == cell.Role && cells[x].Region == cell.Region && cells[x].Ls == cell.Ls)
                        text.Append(cells[x++].Text);
                    SetAttribute(AttributeOf(cell, look));
                    string span = text.ToString();
                    // A span that starts inside a wide character (its second cell) begins after it: written there, it would
                    // overwrite half the character in the toolkit's buffer.
                    int lead = 0;
                    while (start + lead < x && cells[start + lead].Text.Length == 0) lead++;
                    AddStr(shifted ? column : start + lead, row, span);
                    if (shifted) column += TerminalText.ToolkitCells(span);
                }
                if (shifted && column < width) AddStr(column, row, new string(' ', width - column));
            }
            _previousRows = rows;
            _previousLook = look;
            _previousWidth = width;
            _previousHeight = height;
            _previousCursor = frame.Cursor;
            _previousFocus = frame.Focus;
            // The terminal's own cursor marks the insertion point of an active text field. Otherwise it rests at the start
            // of the focused row, where screen readers and magnifiers follow it (M-65), as FocusCursorStyle shows it.
            Cursor = frame.Cursor is { } at
                ? new global::Terminal.Gui.Drivers.Cursor { Position = ViewportToScreen(new System.Drawing.Point(at.X, at.Y)), Style = global::Terminal.Gui.Drivers.CursorStyle.Default }
                : frame.Focus is { } focus && FocusCursorStyle is { } style
                    ? new global::Terminal.Gui.Drivers.Cursor { Position = ViewportToScreen(new System.Drawing.Point(focus.X, focus.Y)), Style = style }
                    : new global::Terminal.Gui.Drivers.Cursor { Position = null };
            return true;
        }
    }
}
