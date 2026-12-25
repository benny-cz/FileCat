using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Shell;

namespace FileCat.Terminal.WindowsHost;

/// <summary>Stream-only worker dispatch before account state, launch admission, or a terminal screen exists.</summary>
[Tokens]
internal static class WindowsArchiveWorkerEntry
{
    private const string Assess = "--archive-worker";
    private const string Verify = "--archive-verify-worker";
    private const string Transform = "--archive-transform-worker";
    private const string AssessV2 = "--archive-worker-v2";
    private const string VerifyV2 = "--archive-verify-worker-v2";
    private const string TransformV2 = "--archive-transform-worker-v2";

    internal static bool IsArgument(string argument) => argument is Assess or Verify or Transform or
        AssessV2 or VerifyV2 or TransformV2;

    internal static int Run(string[] args)
    {
        if (args.Length != 5 || !IsArgument(args[0]) ||
            !Guid.TryParseExact(args[1], "D", out Guid nonce) || nonce == Guid.Empty || args[2].Length != 16 ||
            !ulong.TryParse(args[2], System.Globalization.NumberStyles.AllowHexSpecifier,
                System.Globalization.CultureInfo.InvariantCulture, out ulong notify) ||
            args[2] != notify.ToString("X16", System.Globalization.CultureInfo.InvariantCulture)) return 64;
        long cancellation;
        try { cancellation = ArchiveWorkerCancellation.Parse(args[3], args[4]); }
        catch (ArgumentException) { return 64; }
        if (!OperatingSystem.IsWindows()) return 65;
        if (!ArchiveAppContainer.TryVerifyCurrentProcess(out var refusal, unchecked((long)notify)))
        { Console.Error.WriteLine(refusal.ToEnglish()); return 65; }
        try
        {
            return ArchiveWorkerCancellation.Run(cancellation, (input, output, ct) => args[0] switch
            {
                Transform => ArchiveTransformWorker.RunAfterIsolation(input, output, nonce, ct),
                TransformV2 => ArchiveTransformWorker.RunAfterIsolation(input, output, nonce, ct, 2),
                Verify => ArchiveAssessmentWorker.RunVerificationAfterIsolation(input, output, nonce, ct),
                VerifyV2 => ArchiveAssessmentWorker.RunVerificationAfterIsolation(input, output, nonce, ct, 2),
                AssessV2 => ArchiveAssessmentWorker.RunAfterIsolation(input, output, nonce, ct, 2),
                _ => ArchiveAssessmentWorker.RunAfterIsolation(input, output, nonce, ct),
            });
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        { Console.Error.WriteLine("The archive worker cancellation channel is unavailable."); return 65; }
    }
}
