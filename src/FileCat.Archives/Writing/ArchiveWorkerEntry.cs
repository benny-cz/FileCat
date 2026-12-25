using FileCat.Core.Archives;
using FileCat.Core.Archives.Linux;
using FileCat.Core.Archives.MacOS;

namespace FileCat.Archives.Writing;

/// <summary>
/// The fixed Linux and macOS worker roles, reached before either desktop or terminal app startup. The launcher and worker
/// isolation check the nonce, inherited descriptors and confinement before any archive byte is parsed.
/// </summary>
public static class ArchiveWorkerEntry
{
    public static bool IsLinuxArgument(string argument) => OperatingSystem.IsLinux() &&
        argument is LinuxArchiveIsolation.LauncherArgument or LinuxArchiveIsolation.WorkerArgument;

    public static bool IsMacArgument(string argument) => OperatingSystem.IsMacOS() &&
        argument == MacArchiveIsolation.WorkerArgument;

    public static int RunLinux(string[] args)
    {
        if (!OperatingSystem.IsLinux() || args.Length == 0) return 64;
        if (args[0] == LinuxArchiveIsolation.LauncherArgument)
            return LinuxArchiveIsolation.RunLauncher(args);
        try
        {
            return LinuxArchiveIsolation.RunWorker(args, startup =>
            {
                string[] request = args[4..^2];
                if (request.Length != 2 || request[1] != startup.Nonce.ToString("D")) return 64;
                Func<Stream, Stream, CancellationToken, int>? role = request[0] switch
                {
                    "archive-assess" => (input, output, ct) => ArchiveAssessmentWorker.RunAfterIsolation(input, output, startup.Nonce, ct),
                    "archive-assess-v2" => (input, output, ct) => ArchiveAssessmentWorker.RunAfterIsolation(input, output, startup.Nonce, ct, 2),
                    "archive-transform" => (input, output, ct) => ArchiveTransformWorker.RunAfterIsolation(input, output, startup.Nonce, ct),
                    "archive-transform-v2" => (input, output, ct) => ArchiveTransformWorker.RunAfterIsolation(input, output, startup.Nonce, ct, 2),
                    "archive-verify" => (input, output, ct) => ArchiveAssessmentWorker.RunVerificationAfterIsolation(input, output, startup.Nonce, ct),
                    "archive-verify-v2" => (input, output, ct) => ArchiveAssessmentWorker.RunVerificationAfterIsolation(input, output, startup.Nonce, ct, 2),
                    _ => null,
                };
                return role is null ? 64 : ArchiveWorkerCancellation.Run(startup.CancellationDescriptor, role);
            });
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or PlatformNotSupportedException or UnauthorizedAccessException)
        { Console.Error.WriteLine("The confined Linux archive worker could not start."); return 65; } // l10n: technical (the archive worker's output to its parent)
    }

    public static int RunMac(string[] args)
    {
        if (!OperatingSystem.IsMacOS() || args.Length == 0) return 64;
        try
        {
            return MacArchiveIsolation.RunWorker(args, startup =>
            {
                if (startup.Request.Length != 2 || startup.Request[1] != startup.Nonce.ToString("D")) return 64;
                Func<Stream, Stream, CancellationToken, int>? role = startup.Request[0] switch
                {
                    "archive-assess-v2" => (input, output, ct) => ArchiveAssessmentWorker.RunAfterIsolation(input, output, startup.Nonce, ct, 2),
                    "archive-transform-v2" => (input, output, ct) => ArchiveTransformWorker.RunAfterIsolation(input, output, startup.Nonce, ct, 2),
                    "archive-verify-v2" => (input, output, ct) => ArchiveAssessmentWorker.RunVerificationAfterIsolation(input, output, startup.Nonce, ct, 2),
                    _ => null,
                };
                return role is null ? 64 : ArchiveWorkerCancellation.Run(startup.CancellationDescriptor, role);
            });
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or PlatformNotSupportedException or UnauthorizedAccessException)
        { Console.Error.WriteLine("The sandboxed macOS archive worker could not start: " + ex.Message); return 65; } // l10n: technical (the archive worker's output to its parent)
    }
}
