namespace FileCat.Core.Analysis;

/// <summary>Diagnostic-safe display preferences and finite limits. Private scope, query and inventory data belong elsewhere.</summary>
public sealed record AnalysisPreferences
{
    public AnalysisRollingHistoryPolicy RollingHistory { get; init; } = AnalysisRollingHistoryPolicy.Default;
    /// <summary>
    /// M-09: "Disk usage…" on a panel folder shows the setup form, with its options open, instead of scanning at once.
    /// Off by default; a profile saved before it existed reads as off.
    /// </summary>
    public bool AlwaysShowOptions { get; init; }
}
