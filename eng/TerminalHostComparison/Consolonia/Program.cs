using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Consolonia;
using Consolonia.Core.Infrastructure;
using Consolonia.PlatformSupport;
using FileCat.Core.Commands;
using FileCat.Terminal;

namespace FileCat.TerminalComparison;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args) => PrototypeEntry.Run(args, "Consolonia 12.1.4.18 / curses", Run);

    private static void Run(PrototypePaths paths)
    {
        var console = new CursesConsole();
        using var clipboard = new ConsoleClipboard();
        using var lifetime = ApplicationStartup.CreateLifetime(AppBuilder.Configure<ComparisonApp>()
            .UseConsolonia().UseConsole(console).UseClipboard(clipboard)
            .UseEgaConsoleColorMode(false).LogToException().ThrowOnErrors(), []);
        var owner = new OwnerDispatcher(action => Dispatcher.UIThread.Post(action));
        using var session = new LocalTerminalSession(paths, owner);
        var canvas = new Canvas { ClipToBounds = true, Focusable = true };
        var rows = new List<TextBlock>();
        var window = new Window
        {
            WindowDecorations = WindowDecorations.None,
            Content = canvas,
        };
        lifetime.MainWindow = window;
        window.Opened += (_, _) => canvas.Focus();
        int width = 0, height = 0;
        void Draw()
        {
            width = Math.Max(1, (int)window.ClientSize.Width);
            height = Math.Max(1, (int)window.ClientSize.Height);
            var lines = session.Render(width, height).AsMonospaceText().Split('\n');
            while (rows.Count < lines.Length)
            {
                var row = new TextBlock { Height = 1, TextWrapping = TextWrapping.NoWrap };
                Canvas.SetTop(row, rows.Count);
                rows.Add(row);
                canvas.Children.Add(row);
            }
            for (int i = 0; i < rows.Count; i++)
            {
                rows[i].IsVisible = i < lines.Length;
                if (i < lines.Length) rows[i].Text = lines[i];
            }
        }
        window.LayoutUpdated += (_, _) =>
        {
            if (width != (int)window.ClientSize.Width || height != (int)window.ClientSize.Height) Draw();
        };
        window.AddHandler(InputElement.KeyDownEvent, (_, key) =>
        {
            var mods = (key.KeyModifiers.HasFlag(KeyModifiers.Control) ? KeyMods.Ctrl : KeyMods.None) |
                       (key.KeyModifiers.HasFlag(KeyModifiers.Alt) ? KeyMods.Alt : KeyMods.None) |
                       (key.KeyModifiers.HasFlag(KeyModifiers.Shift) ? KeyMods.Shift : KeyMods.None);
            string? character = key.KeySymbol;
            if (character is null && key.Key == Key.Space) character = " ";
            if (character is null && key.Key is >= Key.A and <= Key.Z && mods is KeyMods.None or KeyMods.Shift)
                character = mods == KeyMods.Shift ? key.Key.ToString() : key.Key.ToString().ToLowerInvariant();
            if (character is { Length: > 0 } && char.IsControl(character[0])) character = null;
            string name = key.Key == Key.Enter ? "Enter" : key.Key.ToString();
            key.Handled = true;
            session.OnKey(new(name, mods), character);
        }, RoutingStrategies.Tunnel);
        window.AddHandler(InputElement.TextInputEvent, (_, input) =>
        {
            input.Handled = true;
            if (input.Text is { Length: > 1 } pasted) session.OnPaste(pasted);
        }, RoutingStrategies.Tunnel);
        session.Changed += Draw;
        session.StopRequested += () => lifetime.Shutdown();
        var progress = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        progress.Tick += (_, _) => { if (session.HasActiveWork) Draw(); };
        progress.Start();
        using var hangup = PosixSignalRegistration.Create(PosixSignal.SIGHUP, signal =>
        {
            signal.Cancel = true;
            session.ForegroundLost();
        });
        using var endpointMonitor = new Timer(_ =>
        {
            if (LinuxTerminalEndpoint.IsLost()) session.ForegroundLost();
        }, null, TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100));
        try { lifetime.Start([]); }
        finally { progress.Stop(); owner.Stop(); }
    }

    private sealed class ComparisonApp : global::Avalonia.Application
    {
        public override void Initialize() => Styles.Add(new global::Avalonia.Themes.Fluent.FluentTheme());
    }
}
