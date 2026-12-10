namespace FileCat.Core.State;

/// <summary>
/// Read-only inventory of places an ordinary FileCat startup may write. A guarded launch must account for
/// every candidate before selecting the portable fallback or creating a root session. This inventory does
/// not authorize a live-device scan: backing-device comparison still needs held topology and the guard.
/// </summary>
public sealed class AppStartupWritePlan
{
    private AppStartupWritePlan(IReadOnlyList<AppPaths> candidates, string runtimeTemp,
        string? rootSessionParent, string? portableProbe)
    {
        Candidates = candidates;
        RuntimeTemporaryDirectory = runtimeTemp;
        RootSessionParent = rootSessionParent;
        PortableWriteProbeDirectory = portableProbe;
        var folders = new List<(string What, string Folder)>();
        foreach (var paths in candidates) folders.AddRange(paths.WriteFolders);
        if (rootSessionParent is not null)
            folders.Add(("private root-session allocation", rootSessionParent));
        if (portableProbe is not null)
            folders.Add(("portable data write probe", portableProbe));
        if (OperatingSystem.IsLinux())
            folders.Add(("account mutation coordination", AccountMutationCoordinator.InstalledLinuxRoot));
        folders.Add(("runtime temporary files and native helper scratch", runtimeTemp));
        WriteFolders = folders.Distinct().ToArray();
    }

    internal static AppStartupWritePlan ForCandidates(IReadOnlyList<AppPaths> candidates, string runtimeTemp,
        string? rootSessionParent, string? portableProbe) =>
        new(candidates, runtimeTemp, rootSessionParent, portableProbe);

    /// <summary>Inventory the layout actually selected by startup for a later live-device write check.</summary>
    public static AppStartupWritePlan ForSelected(AppPaths paths) =>
        new([paths ?? throw new ArgumentNullException(nameof(paths))],
            Path.GetFullPath(Path.GetTempPath()), null, null);

    /// <summary>Possible selected state layouts, including the portable fallback until its guarded probe runs.</summary>
    public IReadOnlyList<AppPaths> Candidates { get; }
    public IReadOnlyList<(string What, string Folder)> WriteFolders { get; }
    public string RuntimeTemporaryDirectory { get; }
    public string? RootSessionParent { get; }
    public string? PortableWriteProbeDirectory { get; }
}
