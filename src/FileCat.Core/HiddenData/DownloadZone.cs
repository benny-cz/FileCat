namespace FileCat.Core.HiddenData;

/// <summary>The security zone of Windows that a download's mark names.</summary>
public enum DownloadZone
{
    /// <summary>The mark names no zone, or none that is a number.</summary>
    Unknown,
    ThisComputer,
    LocalIntranet,
    TrustedSites,
    Internet,
    RestrictedSites,

    /// <summary>A number that is none of Windows' zones.</summary>
    Other,
}

public static class DownloadZones
{
    /// <summary>The zone with this number; null: the mark names none.</summary>
    public static DownloadZone Of(int? id) => id switch
    {
        null => DownloadZone.Unknown,
        0 => DownloadZone.ThisComputer,
        1 => DownloadZone.LocalIntranet,
        2 => DownloadZone.TrustedSites,
        3 => DownloadZone.Internet,
        4 => DownloadZone.RestrictedSites,
        _ => DownloadZone.Other,
    };
}
