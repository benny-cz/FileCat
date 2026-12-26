using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Analysis;

/// <summary>Why a folder or file could not be read (I-01).</summary>
public enum AnalysisReadReason { Unknown, AccessDenied, NotFound, InUse, DeviceUnavailable, LinkLoop, NameTooLong, IoError }

public static class AnalysisReadReasonText
{
    /// <summary>The reason in a few words.</summary>
    public static LocalizedText DisplayName(this AnalysisReadReason reason) => NamesMsg.AnalysisReadReasonNameText(reason);
}

/// <summary>
/// I-01: the class of the operating-system error that left an item unread, kept in the issue's code so that
/// inventories, history and both user interfaces carry it with no format change. "enumeration-unavailable" stays the
/// code of an unknown cause; "enumeration-access-denied" and its siblings name one. Older readers treat every code
/// alike, as an unread item.
/// </summary>
public static class AnalysisReadFailure
{
    [Technical]
    public const string UnknownCode = "enumeration-unavailable";
    [Technical]
    private const string Prefix = "enumeration-";

    // l10n: technical (codes that inventories store)
    private static readonly Dictionary<AnalysisReadReason, string> Codes = new()
    {
        [AnalysisReadReason.AccessDenied] = "enumeration-access-denied",
        [AnalysisReadReason.NotFound] = "enumeration-not-found",
        [AnalysisReadReason.InUse] = "enumeration-in-use",
        [AnalysisReadReason.DeviceUnavailable] = "enumeration-device-unavailable",
        [AnalysisReadReason.LinkLoop] = "enumeration-link-loop",
        [AnalysisReadReason.NameTooLong] = "enumeration-name-too-long",
        [AnalysisReadReason.IoError] = "enumeration-io-error",
    };

    /// <summary>The issue code for an enumeration that failed with <paramref name="error"/>.</summary>
    public static string Code(Exception error) => Code(Classify(error));

    public static string Code(AnalysisReadReason reason) => Codes.GetValueOrDefault(reason, UnknownCode);

    /// <summary>The reason an issue code records; Unknown for "enumeration-unavailable" and for codes of other kinds.</summary>
    public static AnalysisReadReason Reason(string code) =>
        code.StartsWith(Prefix, StringComparison.Ordinal) ? Codes.FirstOrDefault(pair => pair.Value == code).Key : AnalysisReadReason.Unknown;

    /// <summary>
    /// The class of an I/O error: by exception type first, then by its Win32 code on Windows (HResult 0x8007xxxx) or
    /// its errno elsewhere (.NET reports the raw errno as the HResult of an IOException on Unix).
    /// </summary>
    public static AnalysisReadReason Classify(Exception error)
    {
        switch (error)
        {
            // An entry that changed before it was read (removed, renamed, or replaced by a link) is gone, whatever errno
            // reported it.
            case AnalysisEntryUnavailableException { State: MeasurementState.Changed }: return AnalysisReadReason.NotFound;
            case UnauthorizedAccessException: return AnalysisReadReason.AccessDenied;
            case DirectoryNotFoundException or FileNotFoundException: return AnalysisReadReason.NotFound;
            case PathTooLongException: return AnalysisReadReason.NameTooLong;
            case IOException io:
                int result = io.HResult;
                if (unchecked((uint)result) >> 16 == 0x8007) return Win32(result & 0xFFFF);
                return OperatingSystem.IsWindows() ? AnalysisReadReason.Unknown : Errno(result);
            default: return AnalysisReadReason.Unknown;
        }
    }

    private static AnalysisReadReason Win32(int code) => code switch
    {
        5 or 1314 => AnalysisReadReason.AccessDenied,                          // ERROR_ACCESS_DENIED, ERROR_PRIVILEGE_NOT_HELD
        2 or 3 or 161 => AnalysisReadReason.NotFound,                          // FILE_NOT_FOUND, PATH_NOT_FOUND, BAD_PATHNAME
        32 or 33 => AnalysisReadReason.InUse,                                  // SHARING_VIOLATION, LOCK_VIOLATION
        21 or 53 or 55 or 64 or 67 or 1167 or 1231 => AnalysisReadReason.DeviceUnavailable, // NOT_READY, BAD_NETPATH, DEV_NOT_EXIST, NETNAME_DELETED, BAD_NET_NAME, DEVICE_NOT_CONNECTED, NETWORK_UNREACHABLE
        1921 => AnalysisReadReason.LinkLoop,                                   // CANT_RESOLVE_FILENAME
        206 => AnalysisReadReason.NameTooLong,                                 // FILENAME_EXCED_RANGE
        23 or 1117 or 483 => AnalysisReadReason.IoError,                       // CRC, IO_DEVICE, DEVICE_HARDWARE_ERROR
        _ => AnalysisReadReason.Unknown
    };

    private static AnalysisReadReason Errno(int errno) => errno switch
    {
        1 or 13 => AnalysisReadReason.AccessDenied,                            // EPERM, EACCES
        2 or 20 => AnalysisReadReason.NotFound,                                // ENOENT, ENOTDIR
        16 or 26 => AnalysisReadReason.InUse,                                  // EBUSY, ETXTBSY
        6 or 19 => AnalysisReadReason.DeviceUnavailable,                       // ENXIO, ENODEV
        5 => AnalysisReadReason.IoError,                                       // EIO
        _ when OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD() => errno switch
        {
            62 => AnalysisReadReason.LinkLoop, 63 => AnalysisReadReason.NameTooLong,        // ELOOP, ENAMETOOLONG
            70 or 60 or 64 or 65 => AnalysisReadReason.DeviceUnavailable,                 // ESTALE, ETIMEDOUT, EHOSTDOWN, EHOSTUNREACH
            _ => AnalysisReadReason.Unknown
        },
        40 => AnalysisReadReason.LinkLoop, 36 => AnalysisReadReason.NameTooLong,          // Linux ELOOP, ENAMETOOLONG
        116 or 110 or 112 or 113 => AnalysisReadReason.DeviceUnavailable,               // Linux ESTALE, ETIMEDOUT, EHOSTDOWN, EHOSTUNREACH
        _ => AnalysisReadReason.Unknown
    };

    /// <summary>L-03: a recorded state in words, in place of its enum name.</summary>
    public static LocalizedText StateWords(MeasurementState state) =>
        Enum.IsDefined(state) ? state.DisplayName() : AnalysisMsg.UndefinedMeasurementStateText;

    /// <summary>
    /// An issue's recorded code, escaped (an imported inventory may record any code), and its state in words: "Recorded as
    /// enumeration-access-denied · Could not be read."
    /// </summary>
    public static LocalizedText Recorded(AnalysisIssue issue, int maximum = 256) =>
        AnalysisMsg.RecordedAsCodeText(AnalysisNames.Display(issue.Code, maximum), StateWords(issue.State));

    /// <summary>What a person reads about an unread item: the reason in a few words, and what can be done about it.</summary>
    public static (LocalizedText Reason, LocalizedText Advice) Describe(string code) => Reason(code) switch
    {
        AnalysisReadReason.Unknown => code switch
        {
            "depth-limit" => (AnalysisMsg.TooDeepText, AnalysisMsg.FileCatStopsScanFoldersDownText(AnalysisLimits.Depth)),
            "device-not-responding" => (AnalysisMsg.DriveNotRespondingText, AnalysisMsg.DriveStoppedAnsweringText),
            "memory-or-observation-limit" => (AnalysisMsg.ScanLimitReachedText, AnalysisMsg.ScanStoppedAtItsLimitText),
            "changed-during-observation" or "allocation-changed-during-observation" or "extra-data-changed-during-observation" or
                "source-changed-or-boundary" => (AnalysisMsg.ChangedDuringScanText, AnalysisMsg.ChangedWhileScanReadItText),
            "entry-changed-before-observation" => (AnalysisReadReason.NotFound.DisplayName(), AnalysisMsg.RemovedBeforeScanReadItText),
            "entry-metadata-unavailable" => (AnalysisMsg.DetailsUnavailableText, AnalysisMsg.SizeAndDatesNotReadText),
            "analysis-io-stopped" => (AnalysisMsg.ScanStoppedText, AnalysisMsg.ScanStoppedBeforeReadingItText),
            _ => (AnalysisReadReason.Unknown.DisplayName(), AnalysisMsg.ReadAdviceText(AnalysisReadReason.Unknown))
        },
        var reason => (reason.DisplayName(), AnalysisMsg.ReadAdviceText(reason))
    };
}
