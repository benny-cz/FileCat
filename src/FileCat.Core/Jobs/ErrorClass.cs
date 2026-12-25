using FileCat.Core.Localization;

namespace FileCat.Core.Jobs;

/// <summary>What kind of failure an exception or a system's error number is (<see cref="ErrorText.Classify"/>).</summary>
public enum ErrorClass
{
    Access,
    NotFound,
    Sharing,
    DiskFull,
    Quota,
    TooLong,
    Privilege,
    WriteProtect,
    BadName,
    Blocked,
    Policy,
    Device,
    Offline,
    Hardware,
    Cloud,
    Unsupported,
    Exists,
    Encryption,
    CrossDevice,
    /// <summary>Nothing else fits.</summary>
    Io,
}

public static class ErrorClasses
{
    /// <summary>
    /// The class as <see cref="JobIssue.Cause"/> and <see cref="ErrorRequest.ErrorClass"/> hold it, beside causes that are
    /// no class of an error: its name in lower case.
    /// </summary>
    [return: Technical]
    public static string Token(this ErrorClass kind) => kind.ToString().ToLowerInvariant();
}
