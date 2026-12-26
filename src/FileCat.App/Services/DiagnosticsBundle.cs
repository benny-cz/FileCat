using System.IO.Compression;
using System.Text;
using System.Text.Json;
using FileCat.App.Messages;
using FileCat.Core.Diagnostics;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.State;

namespace FileCat.App.Services;

/// <summary>
/// Explicitly exported, previewable diagnostics (plan §19.2): environment, redacted logs, and settings without
/// secrets or file contents. Paths in logs are hashed when written unless diagnostic mode was enabled, and again on export
/// while it is off (I643).
/// </summary>
public static class DiagnosticsBundle
{
    public sealed record Summary(LocalizedText Preview);

    public static Summary Describe(AppServices s) => new(Preview(ProcessAuthority.IsElevatedOrRoot, AppLog.DiagnosticMode, OperatingSystem.IsWindows()));

    /// <summary>
    /// What the bundle holds, as the export asks before it writes. The log and crash reports hash paths (I643), but no rule
    /// can find a bare file name, a relative path or a server's name in a message, so the preview says those can remain.
    /// </summary>
    internal static LocalizedText Preview(bool elevated, bool diagnosticMode, bool windows)
    {
        var logs = elevated ? ServicesMsg.DiagnosticsPreviewLogsOmittedText(ProcessAuthority.AccountOn(windows))
            : diagnosticMode ? ServicesMsg.DiagnosticsPreviewLogsWithPathsText : ServicesMsg.DiagnosticsPreviewLogsHashedText;
        return Fmt.Lines(ServicesMsg.DiagnosticsPreviewText,
            Fmt.Bullets([ServicesMsg.DiagnosticsPreviewVersionText, logs, ServicesMsg.DiagnosticsPreviewSettingsText]),
            ServicesMsg.DiagnosticsPreviewNeverContainsText);
    }

    public static string Write(AppServices s, string? destinationDirectory = null)
    {
        var desktop = destinationDirectory ?? Core.Platform.FlatpakSandbox.UserFolder(Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrEmpty(desktop) || !Directory.Exists(desktop)) desktop = s.Paths.LocalDirectory;
        var path = Path.Combine(desktop, $"FileCat-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.zip");
        using var owner = s.Jobs.BeginDirectMutation();
        owner?.Verify();
        if (OperatingSystem.IsLinux())
            LinuxReviewedTextOutput.SaveNewStream(Path.GetFullPath(path), stream =>
            {
                using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
                Populate(zip, s);
            }, () => owner?.Verify(), () => { }, CancellationToken.None);
        else
        {
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            Populate(zip, s);
        }
        owner?.Verify();
        return path;
    }

    private static void Populate(ZipArchive zip, AppServices s)
    {
        // Support reads the archive, so its words are English in every language of the window.
        var env = new StringBuilder();
        Line($"FileCat {typeof(DiagnosticsBundle).Assembly.GetName().Version}");
        Line($"OS: {Environment.OSVersion} ({System.Runtime.InteropServices.RuntimeInformation.OSArchitecture})");
        Line($"Runtime: {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");
        Line($"Platform adapter: {s.Platform.Name}");
        Line($"Portable: {s.Paths.IsPortable}; profile: {s.Paths.ProfileName}");
        Line($"Culture: {System.Globalization.CultureInfo.CurrentCulture.Name}");
        Line(LanguageLine(Loc.Language, Loc.Decision));
        Line(FormatLine(Loc.Regional));
        Line($"Processors: {Environment.ProcessorCount}; 64-bit process: {Environment.Is64BitProcess}");
        Line(UiStallMonitor.Describe());
        AddText(zip, "environment.txt", env.ToString());
        AddText(zip, "settings.json", JsonSerializer.Serialize(s.Settings, Core.State.StateJsonContext.Default.AppSettings));
        // An administrator window, or root (I655), copies nothing from the log folder: the ordinary account's, which may
        // have put a link to a protected file under a log's name there.
        // l10n: technical (the diagnostics archive, which support reads)
        foreach (var file in ProcessAuthority.IsElevatedOrRoot ? [] : new[] { "filecat.log", "filecat.log.1", "crash.log" })
        {
            var p = Path.Combine(s.Paths.LogDirectory, file);
            if (File.Exists(p))
            {
                using var src = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var dst = zip.CreateEntry(file).Open();
                CopyLog(src, dst, AppLog.DiagnosticMode);
            }
        }

        void Line([Technical] string line) => env.AppendLine(line);
    }

    /// <summary>The language of FileCat's windows and what has decided it, with what the decision left out.</summary>
    [return: Technical]
    internal static string LanguageLine(UiLanguage language, LanguageDecision decision)
    {
        // l10n: technical (the diagnostics archive, which support reads)
        return string.Concat($"UI language: {language.Id} ({decision.Source.ToString().ToLowerInvariant()})",
            Also("suppressed", decision.Suppressed), Also("disabled choice", decision.DisabledChoice), Also("offered", decision.PreviewOffer));

        // l10n: technical (the diagnostics archive, which support reads)
        static string Also(string what, UiLanguage? named) => named is null ? "" : $"; {what}: {named.Id}";
    }

    [return: Technical]
    internal static string FormatLine(RegionalFormat format)
    {
        // l10n: technical (the diagnostics archive, which support reads)
        return $"Regional format: numbers {NameOf(format.Numbers)}, dates {NameOf(format.Dates)}";

        // l10n: technical (the diagnostics archive, which support reads)
        static string NameOf(System.Globalization.CultureInfo culture) => culture.Name.Length == 0 ? "invariant" : culture.Name;
    }

    /// <summary>
    /// A log or crash report as exported. With diagnostic mode on it is copied as it is. With it off, its paths are hashed
    /// again line by line, so the lines written while diagnostic mode was on, or by a FileCat before I643, leave as the
    /// preview says; a line already hashed comes out the same.
    /// </summary>
    internal static void CopyLog(Stream source, Stream destination, bool diagnosticMode)
    {
        if (diagnosticMode)
        {
            source.CopyTo(destination);
            return;
        }
        using var reader = new StreamReader(source, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        using var writer = new StreamWriter(destination, new UTF8Encoding(false), leaveOpen: true);
        while (reader.ReadLine() is { } line)
        {
            writer.Write(LogRedaction.HashPaths(line));
            writer.Write(Environment.NewLine);
        }
    }

    private static void AddText(ZipArchive zip, [Technical] string name, string text)
    {
        using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
        w.Write(text);
    }
}
