using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Commands;
using FileCat.Core.Localization;
using FileCat.Tests;

namespace FileCat.Screenshots;

/// <summary>What a sweep was asked for; its child processes get the same as a file.</summary>
/// <param name="Size">The size of the main window, and what the report and <c>texts.tsv</c> call the run: <c>1280x720</c>.</param>
internal sealed record SweepOptions(string Output, string Language, string Left, string? Right, string Theme, string Size, int Width, int Height, bool MinSize,
    string? Density, double? ListFont, double? ContentFont, bool AccessKeys);

/// <summary>One thing to picture.</summary>
/// <param name="Kind"><c>main</c>, <c>menu</c>, <c>context</c>, <c>search</c>, <c>settings</c>, <c>combo</c>, <c>tip</c>, <c>cmd</c> or <c>scene</c>.</param>
internal sealed record SweepItem(int Number, string Kind, string Name)
{
    /// <summary>The picture's ID: the same in every language.</summary>
    public string Id => Name.Length == 0 ? Kind : $"{Kind}-{Name}";

    /// <summary>
    /// The command search closes its list when its box loses the focus. Offscreen, a popup that is a window of its own
    /// takes the focus, which it does not on a desktop: the popups of these items are drawn into the window.
    /// </summary>
    public bool KeepsFocus => Kind == "search" || Name == CommandIds.Palette;
}

/// <summary>What a child process has to do.</summary>
/// <param name="Folder">A folder of the child's own, for its sample and its profiles.</param>
/// <param name="Results">The file into which it writes one line per item.</param>
internal sealed record SweepPart(SweepOptions Options, string Folder, string Results, IReadOnlyList<SweepItem> Items);

/// <summary>What has become of one item. The files are pictures that wait for their numbers.</summary>
internal sealed record SweepResult(int Number, IReadOnlyList<string> Files, IReadOnlyList<LayoutPicture> Pictures, string? Problem, long Milliseconds);

/// <summary>
/// The sweep of docs/design/localization/TESTS.md §5.1: a picture of everything that FileCat's desktop windows show, with
/// each text on it, where it stands and what is wrong with it. This process plans and collects; child processes draw.
/// </summary>
internal static partial class Sweep
{
    public const string Usage = "FileCat.Screenshots [--ui-language <id>] <out> sweep <left>[|right] [theme ...] [--size <w>x<h>] [--min-size] [--density Compact|Comfortable] " +
        "[--list-font <n>] [--content-font <n>] [--commands <file>] [--scenes <name,...>] [--access-keys] [--layout-report <file>] [--compare-layout <file>] [--jobs <n>]";

    /// <summary>A window leaves some memory behind, so a process draws at most this many items.</summary>
    private const int MostItems = 50;

    /// <summary>A window that is not pictured after this time hangs; its process is ended and the next one goes on.</summary>
    private static readonly TimeSpan ItemLimit = TimeSpan.FromSeconds(120);

    private static readonly string[] Scenes = ["copy-paused", "counts-0", "counts-1", "counts-2", "counts-3", "counts-6", "counts-10", "decision-waiting", "file-menu", "interrupted",
        "language-offer", "quick-search-no-match", "restart-prompt", "workspace-offer"];

    /// <returns>0, 1 (only of a comparison that is a run of its own) or 2 when the run is wrong or a picture is missing.</returns>
    public static int Run(string[] args, string? asked)
    {
        try
        {
            return args[1] switch
            {
                "sweep-part" => SweepStage.RunPart(JsonSerializer.Deserialize<SweepPart>(File.ReadAllText(args[2]))!),
                "check" => Check(args[2], FromRoot(args[0]), LayoutReport.Read(FromRoot(args[3])), args.Length > 4 ? LayoutReport.Read(FromRoot(args[4])) : null),
                "compare" => Compare(FromRoot(args[0]), LayoutReport.Read(FromRoot(args[2])), LayoutReport.Read(FromRoot(args[3]))),
                _ => Run(args.AsSpan(), asked),
            };
        }
        catch (Exception problem) when (problem is ArgumentException or IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            Console.Error.WriteLine(problem.Message);
            Console.Error.WriteLine("usage: " + Usage);
            return 2;
        }
    }

    private static int Run(ReadOnlySpan<string> args, string? asked)
    {
        if (args.Length < 3) throw new ArgumentException("A sweep needs a folder for its pictures and a location.");
        if (asked is not null && !asked.Equals(Loc.Language.Id, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"This build has no language {asked}; the test languages need -p:FileCatTestLanguages=true.");
        string output = FromRoot(args[0]);
        string[] sides = args[2].Split('|');
        var themes = new List<string>();
        (int width, int height) = (1280, 720);
        bool minSize = false, accessKeys = false;
        string? density = null, commands = null, scenes = null, report = null, english = null;
        double? listFont = null, contentFont = null;
        int jobs = Math.Clamp(Environment.ProcessorCount / 3, 1, 8);
        for (int i = 3; i < args.Length; i++)
        {
            string name = args[i];
            if (name == "--min-size") { minSize = true; continue; }
            if (name == "--access-keys") { accessKeys = true; continue; }
            if (!name.StartsWith("--", StringComparison.Ordinal))
            {
                themes.Add(ThemePalette.Find(name)?.Name ?? throw new ArgumentException($"There is no theme {name}."));
                continue;
            }
            string value = ++i < args.Length ? args[i] : throw new ArgumentException(name + " needs a value.");
            switch (name)
            {
                case "--size": (width, height) = SizeOf(value); break;
                case "--density": density = value is "Compact" or "Comfortable" ? value : throw new ArgumentException("--density is Compact or Comfortable."); break;
                case "--list-font": listFont = Number(value); break;
                case "--content-font": contentFont = Number(value); break;
                case "--commands": commands = FromRoot(value); break;
                case "--scenes": scenes = value; break;
                case "--layout-report": report = FromRoot(value); break;
                case "--compare-layout": english = FromRoot(value); break;
                case "--jobs": jobs = Math.Max(1, (int)Number(value)); break;
                default: throw new ArgumentException("There is no option " + name + ".");
            }
        }
        if (themes.Count == 0) themes.Add("ClassicDark");
        if (themes.Count > 1 && (report ?? english) is not null) throw new ArgumentException("A layout report is of one theme.");
        var items = Plan(commands, scenes);
        int exit = 0;
        foreach (string theme in themes)
        {
            var options = new SweepOptions(themes.Count == 1 ? output : Path.Combine(output, theme), Loc.Language.Id, sides[0], sides.ElementAtOrDefault(1), theme,
                minSize ? "min" : $"{width}x{height}", width, height, minSize, density, listFont, contentFont, accessKeys);
            var (pictures, failures) = Picture(options, items, jobs);
            var whole = new LayoutReport(options.Language, options.Size, pictures);
            if (report is not null) whole.Write(report);
            if (english is not null) Compare(options.Output, whole, LayoutReport.Read(english));
            if (failures > 0) exit = 2;
        }
        return exit;
    }

    private static (int Width, int Height) SizeOf(string text) =>
        text.Split('x') is [var width, var height] ? ((int)Number(width), (int)Number(height)) : throw new ArgumentException("--size is <width>x<height>.");

    private static double Number(string text) => double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double number) && number > 0
        ? number : throw new ArgumentException($"\"{text}\" is no number above 0.");

    /// <summary>A path that is not rooted counts from the repository's root, wherever the tool is started.</summary>
    private static string FromRoot(string path)
    {
        string? root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "FileCat.slnx"))) root = Path.GetDirectoryName(root);
        return Path.GetFullPath(path, root ?? Environment.CurrentDirectory);
    }

    /// <summary>What is pictured, in the order of the pictures' numbers.</summary>
    private static List<SweepItem> Plan(string? commandFile, string? sceneList)
    {
        var plan = new List<(string Kind, string Name)>();
        var registry = CommandRegistry.CreateDefault();
        var skipped = SweepSkips.Read(Beside(SweepSkips.FileName)).Select(line => line.Command).ToHashSet(StringComparer.Ordinal);
        string[] named = sceneList?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(name => name.StartsWith("scene:", StringComparison.Ordinal) ? name["scene:".Length..] : name).ToArray() ?? [];
        if (named.Except(Scenes).FirstOrDefault() is { } unknown) throw new ArgumentException($"There is no scene {unknown}. The scenes are {string.Join(", ", Scenes)}.");
        if (commandFile is not null)
        {
            foreach (string id in SweepFile.Lines(commandFile))
            {
                if (registry.Get(id) is null) throw new ArgumentException($"There is no command {id}.");
                if (skipped.Contains(id)) throw new ArgumentException($"The command {id} is in {SweepSkips.FileName}.");
                plan.Add(("cmd", id));
            }
        }
        else
        {
            plan.Add(("main", ""));
            foreach (var (header, _) in MainMenuModel.Layout) plan.Add(("menu", Plain(header.ToEnglish())));
            foreach (var (header, entries) in MainMenuModel.Layout)
                foreach (var sub in entries.OfType<MainMenuModel.Submenu>()) plan.Add(("menu", $"{Plain(header.ToEnglish())}-{Plain(sub.Header.ToEnglish())}"));
            foreach (string menu in (string[])["item", "background", "header", "tab", "path"]) plan.Add(("context", menu));
            plan.Add(("search", ""));
            for (int page = 1; page <= SweepStage.SettingsPages; page++) plan.Add(("settings", page.ToString(CultureInfo.InvariantCulture)));
            plan.Add(("combo", "theme"));
            foreach (string id in MainMenuModel.PrimaryToolbar)
            {
                plan.Add(("tip", "toolbar-" + id));
                if (id is CommandIds.Back or CommandIds.Forward) plan.Add(("tip", $"toolbar-{id}-history"));
            }
            plan.Add(("tip", "toolbar-more"));
            var keys = new Keymap(registry).GetFunctionKeyBar(KeyMods.None, CommandContext.Panel);
            for (int key = 0; key < keys.Count; key++)
                if (keys[key].CommandId is not null) plan.Add(("tip", $"key-F{key + 1}"));
            foreach (var command in registry.All)
                if (!skipped.Contains(command.Id)) plan.Add(("cmd", command.Id));
            if (sceneList is null) named = Scenes;
        }
        foreach (string scene in named) plan.Add(("scene", scene));
        return [.. plan.Select((item, number) => new SweepItem(number, item.Kind, item.Name))];
    }

    private static string Plain(string header) => header.Replace("_", "", StringComparison.Ordinal).Replace(' ', '-');

    public static string Beside(string file) => Path.Combine(AppContext.BaseDirectory, file);

    /// <summary>Draws every item, numbers the pictures and writes <c>texts.tsv</c>.</summary>
    private static (IReadOnlyList<LayoutPicture> Pictures, int Failures) Picture(SweepOptions options, IReadOnlyList<SweepItem> items, int jobs)
    {
        var clock = Stopwatch.StartNew();
        if (Environment.IsPrivilegedProcess)
            Console.Error.WriteLine("This process has the rights of an administrator, so FileCat refuses some commands. Run the sweep without them.");
        Directory.CreateDirectory(options.Output);
        foreach (string old in Directory.EnumerateFiles(options.Output, "*.png").Where(file => OwnPicture().IsMatch(Path.GetFileName(file))).ToList()) File.Delete(old);
        var results = new SortedDictionary<int, SweepResult>();
        // Small parts keep the processes busy to the end; a single process may take all that one may draw.
        int size = jobs == 1 ? MostItems : Math.Clamp((items.Count + jobs * 3 - 1) / (jobs * 3), 1, MostItems);
        var waiting = new Queue<SweepItem[]>(items.GroupBy(item => item.KeepsFocus).SelectMany(alike => alike.Chunk(size)));
        Parallel.For(0, Math.Min(jobs, waiting.Count), new ParallelOptions { MaxDegreeOfParallelism = jobs }, _ =>
        {
            while (true)
            {
                SweepItem[] next;
                lock (waiting) if (!waiting.TryDequeue(out next!)) return;
                foreach (var result in Draw(options, next))
                    lock (results) results[result.Number] = result;
            }
        });

        var pictures = new List<LayoutPicture>();
        int failures = 0;
        foreach (var (number, result) in results)
        {
            if (result.Problem is { } problem)
            {
                failures++;
                Console.WriteLine($"failed: {items[number].Id}: {problem}");
            }
            for (int i = 0; i < result.Files.Count; i++)
            {
                pictures.Add(result.Pictures[i]);
                File.Move(result.Files[i], Path.Combine(options.Output, $"{pictures.Count:000}-{result.Pictures[i].Id}.png"));
            }
        }
        var lines = pictures.SelectMany(picture => picture.Texts.Select(text =>
            ShownTexts.Line(picture.Id, options.Size, text.Control, text.Kind == LayoutText.Message, text.Text))).ToList();
        File.WriteAllLines(Path.Combine(options.Output, ShownTexts.FileName), lines);
        Console.WriteLine($"pictures: {pictures.Count}, failed: {failures}, seconds: {clock.Elapsed.TotalSeconds:0}");
        Console.WriteLine(ShownTexts.Totals(lines));
        return (pictures, failures);
    }

    /// <summary>Draws these items in child processes, one after the other: a new one goes on after one that hung or ended.</summary>
    private static List<SweepResult> Draw(SweepOptions options, IReadOnlyList<SweepItem> items)
    {
        // The path's length is the same in every run, because the path is on the pictures.
        string folder = Path.Combine(Path.GetTempPath(), $"filecat-sweep-{Random.Shared.Next(10_000_000, 100_000_000)}");
        Directory.CreateDirectory(folder);
        var done = new List<SweepResult>();
        try
        {
            while (items.Count > 0)
            {
                string results = Path.Combine(folder, "results.jsonl"), plan = Path.Combine(folder, "plan.json");
                File.WriteAllText(results, "");
                File.WriteAllText(plan, JsonSerializer.Serialize(new SweepPart(options, folder, results, items)));
                string ended = Child(options, plan, results);
                var got = File.ReadLines(results).Select(line => JsonSerializer.Deserialize<SweepResult>(line)!).ToList();
                done.AddRange(got);
                items = [.. items.Skip(got.Count)];
                if (items.Count == 0) break;
                done.Add(new SweepResult(items[0].Number, [], [], ended, 0));
                items = [.. items.Skip(1)];
            }
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception problem) when (problem is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"left behind: {folder} ({problem.Message})"); }
        }
        return done;
    }

    /// <summary>Runs one child until it ends or hangs, and says how it ended.</summary>
    private static string Child(SweepOptions options, string plan, string results)
    {
        string program = Environment.ProcessPath!;
        var start = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        if (Path.GetFileNameWithoutExtension(program).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) start.ArgumentList.Add(typeof(Sweep).Assembly.Location);
        foreach (string argument in (string[])["--ui-language", options.Language, options.Output, "sweep-part", plan]) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var said = new Queue<string>();
        void Hear(object? sender, DataReceivedEventArgs line)
        {
            if (line.Data is null) return;
            lock (said)
            {
                said.Enqueue(line.Data);
                if (said.Count > 12) said.Dequeue();
            }
        }
        process.OutputDataReceived += Hear;
        process.ErrorDataReceived += Hear;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        // The input stays open while this process lives: a child whose parent is gone ends too.
        while (!process.WaitForExit(500))
        {
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(results) < ItemLimit) continue;
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            return $"not pictured after {ItemLimit.TotalSeconds:0} seconds";
        }
        process.WaitForExit();
        lock (said) return $"the process ended with code {process.ExitCode}. {string.Join(" | ", said)}";
    }

    /// <summary>Lists the flags that the English report lacks for the same control of the same picture.</summary>
    /// <returns>0: until package L-C3 names the places where trimming is by design, a finding is only reported.</returns>
    private static int Compare(string output, LayoutReport report, LayoutReport english)
    {
        Directory.CreateDirectory(output);
        var findings = report.FlagsThatEnglishLacks(english);
        File.WriteAllLines(Path.Combine(output, "findings.tsv"), findings.Select(finding =>
            string.Join('\t', "layout", finding.Picture, report.Size, finding.Control, finding.What, ShownTexts.Escaped(finding.Text), "")).Prepend(FindingColumns));
        foreach (var group in findings.GroupBy(finding => finding.What).OrderBy(group => group.Key, StringComparer.Ordinal))
            Console.WriteLine($"{group.Key}: {group.Count()} that English lacks");
        Console.WriteLine($"findings: {findings.Count}, in {Path.Combine(output, "findings.tsv")}");
        return 0;
    }

    /// <summary>Writes what a check finds, one line each, without the line that names the columns.</summary>
    private static int Check(string name, string output, LayoutReport report, LayoutReport? english)
    {
        var findings = name switch
        {
            "MenuKeys" => report.MenuItemsWithoutKeys(),
            "Names" => report.NamesThatOnlyAnEyeCanRead(),
            "AccessKeys" => report.AccessKeysUnlike(english ?? throw new ArgumentException("The check AccessKeys needs the English report too.")),
            "Isolates" => report.EscapedIsolates(),
            _ => throw new ArgumentException($"There is no check {name}."),
        };
        Directory.CreateDirectory(output);
        File.WriteAllLines(Path.Combine(output, name + ".tsv"), findings.Select(finding =>
            string.Join('\t', name, finding.Picture, report.Size, finding.Control, finding.What, ShownTexts.Escaped(finding.Text), "")));
        Console.WriteLine($"{name}: {findings.Count}");
        return 0;
    }

    private const string FindingColumns = "check\tpicture\tsize\tplace\twhat\ttext\tsource";

    [GeneratedRegex(@"^\d{3,}-(main|menu|context|search|settings|combo|tip|cmd|scene)\b.*\.png$|^part-\d+-\d+\.png$")]
    private static partial Regex OwnPicture();
}
