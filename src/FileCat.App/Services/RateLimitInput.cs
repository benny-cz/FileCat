using System.Globalization;
using FileCat.App.Messages;
using FileCat.Core.Localization;

namespace FileCat.App.Services;

/// <summary>The MB/s editor used when a transfer starts and when its live limit changes.</summary>
internal static class RateLimitInput
{
    private const decimal BytesPerMb = 1024m * 1024m;

    internal static string Format(long bytesPerSecond) => bytesPerSecond <= 0 ? "0"
        : (bytesPerSecond / BytesPerMb).ToString("0.####################", CultureInfo.CurrentCulture);

    internal static bool TryParse(string? text, out long bytesPerSecond, out LocalizedText? error)
    {
        bytesPerSecond = 0;
        error = null;
        bool parsed = decimal.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var mb)
            || decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out mb);
        if (!parsed || mb < 0 || mb >= long.MaxValue / BytesPerMb)
        {
            error = ServicesMsg.SpeedLimitNotANumberText;
            return false;
        }
        decimal bytes = mb * BytesPerMb;
        if (mb > 0 && bytes < 1)
        {
            error = ServicesMsg.SpeedLimitTooSmallText;
            return false;
        }
        bytesPerSecond = (long)bytes;
        return true;
    }
}
