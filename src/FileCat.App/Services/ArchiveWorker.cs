using FileCat.Core.Localization;

namespace FileCat.App.Services;

/// <summary>Early stream-only dispatch. An ordinary command-line invocation cannot start hostile parsing unconfined.</summary>
[Tokens]
internal static class ArchiveWorker
{
    public const string Argument = "--archive-worker";
    public const string VerificationArgument = "--archive-verify-worker";
    public const string TransformArgument = "--archive-transform-worker";
    public const string SecretArgument = "--archive-worker-v2";
    public const string SecretVerificationArgument = "--archive-verify-worker-v2";
    public const string SecretTransformArgument = "--archive-transform-worker-v2";
    public static bool IsArgument(string argument) => argument is Argument or VerificationArgument or TransformArgument or
        SecretArgument or SecretVerificationArgument or SecretTransformArgument;

    /// <summary>
    /// Linux confined lane: the trusted launcher attaches the delegated cgroup, CPU limit, no-new-privileges and descriptor
    /// policy, then executes this binary again in worker mode, which installs seccomp and Landlock before the fixed role reads
    /// one byte of archive input. Only the six fixed roles with this task's nonce are accepted.
    /// </summary>
    public static bool IsLinuxArgument(string argument) => FileCat.Archives.Writing.ArchiveWorkerEntry.IsLinuxArgument(argument);
    public static int RunLinux(string[] args) => FileCat.Archives.Writing.ArchiveWorkerEntry.RunLinux(args);
    public static bool IsMacArgument(string argument) => FileCat.Archives.Writing.ArchiveWorkerEntry.IsMacArgument(argument);
    public static int RunMac(string[] args) => FileCat.Archives.Writing.ArchiveWorkerEntry.RunMac(args);

    public static int Run(string[] args)
    {
        if (args.Length != 5 || !IsArgument(args[0]) || !Guid.TryParseExact(args[1], "D", out Guid nonce) || nonce == Guid.Empty || args[2].Length != 16 ||
            !ulong.TryParse(args[2], System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out ulong notify) ||
            args[2] != notify.ToString("X16", System.Globalization.CultureInfo.InvariantCulture)) return 64;
        long cancellation;
        try { cancellation = FileCat.Core.Archives.ArchiveWorkerCancellation.Parse(args[3], args[4]); }
        catch (ArgumentException) { return 64; }
        // Linux/macOS launch/resource/package gates remain unqualified. Never replace this refusal with an
        // ordinary Process.Start route. Windows also verifies the actual token and immediate job before input.
        if (!OperatingSystem.IsWindows()) return 65;
        if (!FileCat.Platform.Windows.Shell.ArchiveAppContainer.TryVerifyCurrentProcess(out var refusal, unchecked((long)notify)))
        { Console.Error.WriteLine(refusal.ToEnglish()); return 65; }
        try { return FileCat.Core.Archives.ArchiveWorkerCancellation.Run(cancellation, (input, output, ct) => args[0] switch
        {
            TransformArgument => FileCat.Archives.Writing.ArchiveTransformWorker.RunAfterIsolation(input, output, nonce, ct),
            SecretTransformArgument => FileCat.Archives.Writing.ArchiveTransformWorker.RunAfterIsolation(input, output, nonce, ct, 2),
            VerificationArgument => FileCat.Archives.Writing.ArchiveAssessmentWorker.RunVerificationAfterIsolation(input, output, nonce, ct),
            SecretVerificationArgument => FileCat.Archives.Writing.ArchiveAssessmentWorker.RunVerificationAfterIsolation(input, output, nonce, ct, 2),
            SecretArgument => FileCat.Archives.Writing.ArchiveAssessmentWorker.RunAfterIsolation(input, output, nonce, ct, 2),
            _ => FileCat.Archives.Writing.ArchiveAssessmentWorker.RunAfterIsolation(input, output, nonce, ct)
        }); }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        { Console.Error.WriteLine("The archive worker cancellation channel is unavailable."); return 65; }
    }
}
