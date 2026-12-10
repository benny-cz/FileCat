using System.Collections.Immutable;
using System.Globalization;
using FileCat.Core.Analysis;

namespace FileCat.App.ViewModels;

/// <summary>
/// M-07: the table's cells. Numeric columns hold numbers only; a row without an amount leaves the cell empty and its state
/// badge says why ("Unknown", "Shared links", "Link not followed" …).
/// </summary>
public sealed partial class DiskSpaceViewModel
{
    /// <summary>The row's amount in the measure, or null when it has none to show.</summary>
    public static string? AmountCell(AnalysisTreeItem item, AnalysisMetric metric) =>
        !HasAmount(item) ? null
        : metric == AnalysisMetric.Files ? item.Value.ToString("N0", CultureInfo.CurrentCulture) : Bytes(item.Value);

    /// <summary>The row's file size, or null when it is unknown or not measured.</summary>
    public static string? SizeCell(AnalysisTreeItem item) =>
        !item.IncludedByPolicy || item.IsFilterContext || item.IsNonFileLeaf ? null
        : item.ReferenceLogical is { } references ? references.UnknownFiles != 0 && references.KnownBytes == 0 ? null : Bytes(references.KnownBytes)
        : item.LogicalUnknown && item.LogicalSize == 0 ? null : Bytes(item.LogicalSize);

    /// <summary>The row's file paths, or null when they are not counted.</summary>
    public static string? FilesCell(AnalysisTreeItem item) =>
        !item.IncludedByPolicy || item.IsNonFileLeaf ? null
        : (item.ReferenceLogical?.Files ?? item.Files).ToString("N0", CultureInfo.CurrentCulture);

    /// <summary>The row's state badge, or null for a plainly observed row.</summary>
    public static string? StateBadge(AnalysisTreeItem item)
    {
        if (item.IncludedByPolicy && !item.IsFilterContext && !item.IsNonFileLeaf && item.SharedElsewhere && item.Value == 0)
            return "Shared at ancestor";
        if (item.IncludedByPolicy && !item.IsFilterContext && !item.IsNonFileLeaf && item.Unknown && item.Value == 0)
            return "Unknown";
        string status = StatusText(item);
        return status == "Observed" ? null : status;
    }

    internal static bool HasAmount(AnalysisTreeItem item) => item.IncludedByPolicy && !item.IsFilterContext && !item.IsNonFileLeaf &&
        !(item.SharedElsewhere && item.Value == 0) && !(item.Unknown && item.Value == 0);

    /// <summary>
    /// M-07: each row's share of the level's known total, in tenths of a percent. Every row with an amount takes part,
    /// the synthetic directory-allocation and shared-files rows included; the shares are rounded by the largest-remainder
    /// method, so the shown shares add up to exactly 100%. Rows without an amount have no share.
    /// </summary>
    public static ImmutableDictionary<string, int> Shares(IReadOnlyList<AnalysisTreeItem> rows)
    {
        var tenths = ShareTenths(rows);
        var shares = ImmutableDictionary.CreateBuilder<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < tenths.Length; i++) if (tenths[i] >= 0) shares[rows[i].Key] = tenths[i];
        return shares.ToImmutable();
    }

    /// <summary>
    /// The shares of <see cref="Shares"/> by row, -1 for a row without one. The largest remainders are found by one sort of
    /// the known rows, so a level of 100,000 rows takes milliseconds; the tree table computes it off the UI thread. Rows of
    /// equal amount have equal remainders; the tenths left over go to those listed first, or with <paramref name="lastFirst"/>
    /// to those listed last, so that a level listed from the smallest amount up shows its shares in order too (I-03).
    /// </summary>
    internal static int[] ShareTenths(IReadOnlyList<AnalysisTreeItem> rows, bool lastFirst = false)
    {
        var tenths = new int[rows.Count]; Array.Fill(tenths, -1);
        UInt128 total = 0; int known = 0;
        for (int i = 0; i < rows.Count; i++) if (HasAmount(rows[i])) { total = checked(total + rows[i].Value); known++; }
        if (total == 0) return tenths;
        var remainders = new (UInt128 Remainder, int Index)[known]; int given = 0, at = 0;
        for (int i = 0; i < rows.Count; i++)
        {
            if (!HasAmount(rows[i])) continue;
            UInt128 scaled = checked(rows[i].Value * 1000);
            tenths[i] = (int)(scaled / total); remainders[at++] = (scaled % total, i); given += tenths[i];
        }
        // The largest remainders get the tenths the rounding down left over; on a tie, the row listed first (or last).
        Array.Sort(remainders, (a, b) => a.Remainder != b.Remainder ? b.Remainder.CompareTo(a.Remainder)
            : lastFirst ? b.Index.CompareTo(a.Index) : a.Index.CompareTo(b.Index));
        for (int i = 0; i < 1000 - given; i++) tenths[remainders[i].Index]++;
        return tenths;
    }

    /// <summary>A share in tenths of a percent as the table shows it ("12.3 %" in the user's culture).</summary>
    public static string ShareText(int tenths) => (tenths / 10.0).ToString("0.0", CultureInfo.CurrentCulture) + " %";
}
