// l10n-file: technical (the entry of the private test fixture, which only FileCat's own test host starts)
namespace FileCat.Terminal;

internal static class PrototypeEntry
{
    internal static int Run(string[] args, string host, Action<PrototypePaths> run)
    {
        const string help = "filecat-tui --fixture /tmp/filecat-terminal-<name>\n" +
            "Private copy test. Create src and dst in a disposable, mode-0700 fixture directory.";
        if (args is ["--help"] or ["-h"]) { Console.WriteLine(help); return 0; }
        if (args is ["--version"]) { Console.WriteLine("FileCat terminal prototype (" + host + ")"); return 0; }
        if (Console.IsInputRedirected || Console.IsOutputRedirected ||
            Environment.GetEnvironmentVariable("TERM") is null or "" or "dumb")
        {
            Console.Error.WriteLine("filecat-tui requires an interactive terminal. For SSH, allocate a PTY with ssh -tt.");
            return 2;
        }
        if (args is not ["--fixture", var root])
        {
            Console.Error.WriteLine(help);
            return 2;
        }
        try
        {
            using var paths = PrototypePaths.Open(root);
            run(paths);
            return 0;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Console.Error.WriteLine("filecat-tui: " + TerminalText.Evidence(error.Message));
            return 1;
        }
    }
}
