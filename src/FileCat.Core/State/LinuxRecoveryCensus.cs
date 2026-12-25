using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;

namespace FileCat.Core.State;

/// <summary>
/// The strict census a live-device scan needs on Linux (terminal gate 1), for a host other than the desktop, which keeps
/// its own: any FileCat process (by its name, FileCat or filecat-tui; any process named <c>dotnet</c>, as FileCat 1.0.0's
/// own census counts one, since a FileCat run through dotnet cannot be told apart by name, so a build server's dotnet
/// refuses too; or by the <c>FileCat.dll</c> binding in its program image) refuses, whether or not it takes the machine
/// guard; one whose image
/// this account cannot read, or a /proc that hides processes, leaves the census unknown. Then the root census decides: the
/// same program, run as root by pkexec with <see cref="Argument"/>, takes the census with full rights, leaving out the
/// FileCat that asked. Anything but a positive "clear" refuses the scan. Nothing is written by either census.
/// </summary>
public static class LinuxRecoveryCensus
{
    /// <summary>The root census's entry argument, as the desktop's privileged census uses it.</summary>
    [Technical]
    public const string Argument = "--filecat-recovery-process-census";
    [Technical]
    private const string ReplyPrefix = "FileCatRecoveryProcessCensusV1";
    private const int ReplyLimit = 4096;

    /// <summary>
    /// The census this account can take: true when a FileCat runs, null when that cannot be told. A process can exit between
    /// the listing and the reading of its image, so an unknown answer is taken again, up to three times.
    /// </summary>
    public static bool? Ordinary(Func<bool?>? census = null, Action? delay = null)
    {
        census ??= LinuxLegacyProcessCensus.OtherFileCatRunning;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            bool? result = census();
            if (result is not null) return result;
            if (attempt < 2) (delay ?? (() => Thread.Sleep(100)))();
        }
        return null;
    }

    /// <summary>
    /// The pkexec command for the root census of the FileCat <paramref name="program"/> (an absolute apphost path), with a
    /// fresh nonce its reply must carry; null where pkexec or the program is missing. A program run through dotnet names
    /// its entry assembly after it.
    /// </summary>
    public static (string Executable, IReadOnlyList<string> Arguments, string Nonce)? RootCommand(string? program, string? entryAssembly,
        [Technical] string? pkexec = null)
    {
        pkexec ??= FileCat.Core.Platform.SystemPrograms.FindSetuid("pkexec") ?? "/usr/bin/pkexec";
        if (!File.Exists(pkexec) || string.IsNullOrEmpty(program) || !Path.IsPathFullyQualified(program)) return null;
        var arguments = new List<string> { program };
        if (Path.GetFileName(program) == "dotnet")
        {
            if (string.IsNullOrEmpty(entryAssembly) || !Path.IsPathFullyQualified(entryAssembly)) return null;
            arguments.Add(entryAssembly);
        }
        string nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        arguments.AddRange([Argument, Environment.ProcessId.ToString(CultureInfo.InvariantCulture), nonce]);
        return (pkexec, arguments, nonce);
    }

    /// <summary>The root census's answer: false for "clear", true for "running", null for anything else.</summary>
    public static bool? ParseReply(string? reply, string nonce, int exitCode)
    {
        if (exitCode != 0 || reply is null || reply.Length > ReplyLimit || !ValidNonce(nonce)) return null;
        return reply.TrimEnd('\r', '\n') switch
        {
            var line when line == $"{ReplyPrefix}:{nonce}:clear" => false,
            var line when line == $"{ReplyPrefix}:{nonce}:running" => true,
            _ => null,
        };
    }

    /// <summary>
    /// The root census as pkexec runs it: only as root, for a live parent that is not this process. Exit 0 with the reply on
    /// <paramref name="output"/>, 2 for a request it does not take, 3 when even this census is unknown.
    /// </summary>
    public static int RunHelper(string[] args, TextWriter output, Func<int, bool?>? census = null, bool? root = null)
    {
        if (!(root ?? (OperatingSystem.IsLinux() && UnixPermissions.CurrentUserId == 0)) ||
            args is not [Argument, var pidText, var nonce] ||
            !int.TryParse(pidText, NumberStyles.None, CultureInfo.InvariantCulture, out int parentPid) ||
            parentPid <= 1 || parentPid == Environment.ProcessId || !ValidNonce(nonce)) return 2;
        try
        {
            using (var parent = Process.GetProcessById(parentPid))
                if (parent.HasExited) return 2;
            census ??= excluded => LinuxLegacyProcessCensus.OtherFileCatRunning(null, null, null, excludedPid: excluded);
            bool? running = Ordinary(() => census(parentPid));
            if (running is null) return 3;
            // l10n: technical (the answer that the FileCat which asked reads)
            output.WriteLine($"{ReplyPrefix}:{nonce}:{(running.Value ? "running" : "clear")}");
            output.Flush();
            return 0;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or IOException or UnauthorizedAccessException)
        {
            return 3;
        }
    }

    private static bool ValidNonce(string nonce) => nonce.Length == 32 && nonce.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');
}
