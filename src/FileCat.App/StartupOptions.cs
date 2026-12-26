using System.Globalization;
using FileCat.Core.Localization;

namespace FileCat.App;

/// <summary>
/// Command-line arguments (plan §19.1, adapting Total Commander's /O /L /R /S): locations open in new tabs
/// of the active panel (or with --left/--right in a given panel), --profile selects a profile, --data keeps
/// everything FileCat writes in one folder, and --new-instance bypasses forwarding to a running instance.
/// </summary>
[Tokens]
public sealed class StartupOptions
{
    public List<string> Locations { get; } = [];
    public string? LeftLocation { get; set; }
    public string? RightLocation { get; set; }
    public string? Profile { get; set; }
    /// <summary>
    /// --data: a folder that holds everything FileCat writes (settings, logs, journals, caches, scratch, hex originals),
    /// for recovering deleted files from the disk that holds FileCat's usual places (release plan V09, I09).
    /// </summary>
    public string? DataRoot { get; set; }
    public string? AnalysisScratchParent { get; private set; }
    public string? Workspace { get; set; }
    public string? ListFile { get; set; }
    public bool NewInstance { get; set; }
    public bool ResetLayout { get; set; }
    /// <summary>
    /// --restarted-from: the process of FileCat that has started this one and is about to end (<see cref="Services.AppRestart"/>).
    /// It is FileCat's own, like the administrator options: no help lists it, and no start hands it on.
    /// </summary>
    internal int? RestartedFrom { get; private set; }
    internal (string Root, string Volume)? StartupJournal { get; private set; }
    internal (string Folder, string Volume)? AdministratorFolder { get; private set; }
    internal (string Path, string Hash)? AdministratorLinkReview { get; private set; }
    internal (string Path, string Hash)? AdministratorRequest { get; private set; }
    internal Services.AdministratorTask? AdministratorTask { get; set; }
    internal Services.AdministratorLinkDraft? LinkDraft { get; set; }
    /// <summary>Why the request of the ordinary window could not be read.</summary>
    internal LocalizedText? LinkDraftProblem { get; set; }
    internal const string RestartedFromArgument = "--restarted-from";
    internal const string OpenJournalArgument = "--change-journal";
    internal const string ReopenFolderArgument = "--reopen-denied-folder";
    internal const string ReviewLinksArgument = "--review-symbolic-links";
    internal const string AdministratorTaskArgument = "--review-administrator-task";

    /// <summary>TV-01 native benchmark: synthetic entries per panel (0 = off). Implies a new, isolated instance.</summary>
    public int BenchmarkCount { get; set; }
    public int BenchmarkPanels { get; set; } = 4;
    public string? BenchmarkOut { get; set; }
    /// <summary>Optional real directory whose first-rows time is measured three times.</summary>
    public string? BenchmarkDirectory { get; set; }
    /// <summary>
    /// --benchmark-startup: an ordinary start, in the profile that --data names, that writes its stamps to the file of
    /// --benchmark-out once the first frame is drawn, and ends. Implies a new instance and a reset layout.
    /// </summary>
    public bool BenchmarkStartup { get; set; }

    public static StartupOptions Parse(string[] args)
    {
        var o = new StartupOptions();
        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i];
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            switch (a.ToLowerInvariant())
            {
                case "--left" or "/l": o.LeftLocation = Next(); break;
                case "--right" or "/r": o.RightLocation = Next(); break;
                case "--profile": o.Profile = Next(); break;
                case "--data": o.DataRoot = Next() is { Length: > 0 } data ? Path.GetFullPath(data) : null; break;
                case "--analysis-scratch": o.AnalysisScratchParent = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? Next() : ""; break;
                case "--workspace": o.Workspace = Next(); break;
                case "--list" or "--loadlist": o.ListFile = Next(); break;
                case RestartedFromArgument:
                    o.RestartedFrom = int.TryParse(Next(), NumberStyles.None, CultureInfo.InvariantCulture, out int previous) && previous > 0 ? previous : null;
                    break;
                case OpenJournalArgument:
                    if (Next() is { Length: > 0 } root && Next() is { Length: > 0 } volume)
                        o.StartupJournal = (root, volume);
                    break;
                case ReopenFolderArgument:
                    if (Next() is { Length: > 0 } folder && Next() is { Length: > 0 } folderVolume)
                        o.AdministratorFolder = (folder, folderVolume);
                    break;
                case ReviewLinksArgument:
                    if (Next() is { Length: > 0 } review && Next() is { Length: > 0 } hash)
                        o.AdministratorLinkReview = (review, hash);
                    break;
                case AdministratorTaskArgument:
                    if (Next() is { Length: > 0 } request && Next() is { Length: > 0 } requestHash)
                        o.AdministratorRequest = (request, requestHash);
                    break;
                case "--new-instance" or "/n": o.NewInstance = true; break;
                case "--reset-layout": o.ResetLayout = true; break;
                case "--benchmark":
                    o.BenchmarkCount = int.TryParse(Next(), out int count) ? Math.Clamp(count, 1, 5_000_000) : 1_000_000;
                    o.NewInstance = true;
                    o.ResetLayout = true;
                    break;
                case "--benchmark-startup":
                    o.BenchmarkStartup = true;
                    o.NewInstance = true;
                    o.ResetLayout = true;
                    break;
                case "--benchmark-panels": o.BenchmarkPanels = int.TryParse(Next(), out int panels) ? panels : 4; break;
                case "--benchmark-out": o.BenchmarkOut = Next(); break;
                case "--benchmark-dir": o.BenchmarkDirectory = Next(); break;
                case "/o": break; // forwarding is the default, accepted for Total Commander familiarity
                default:
                    if (!a.StartsWith("--", StringComparison.Ordinal)) o.Locations.Add(a);
                    break;
            }
        }
        return o;
    }

    public string[] ToForwardArgs()
    {
        var list = new List<string>();
        if (LeftLocation is not null) Add("--left", LeftLocation);
        if (RightLocation is not null) Add("--right", RightLocation);
        // Relative paths are this process's: the running instance has another current folder.
        if (ListFile is not null) Add("--list", Path.IsPathRooted(ListFile) ? ListFile : Path.GetFullPath(ListFile));
        if (Workspace is not null) Add("--workspace", Workspace);
        list.AddRange(Locations.Select(l => Path.IsPathRooted(l) ? l : Path.GetFullPath(l)));
        return list.ToArray();

        void Add(string option, string value)
        {
            list.Add(option);
            list.Add(value);
        }
    }
}
