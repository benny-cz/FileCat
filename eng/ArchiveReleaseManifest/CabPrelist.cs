using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FileCat.Core.Archives;

static partial class Program
{
    // One CAB route the route decision requested: its runtime, file system and evidence ID, the role of the machine that
    // ran its lanes, the name the owner's decision gives it, and the file of its published payload that the package lanes
    // and the composition probe name as the archive worker.
    private sealed record CabRoute(string Rid, string FileSystem, string Id, string Machine, string Decision, string Worker);

    private static readonly CabRoute[] CabRoutes =
    [
        new("win-x64", "NTFS", "AWQ-win-x64-NTFS", "windows-test", "`win-x64` (NTFS)", "FileCat.exe"),
        new("linux-x64", "ext4", "AWQ-linux-x64-ext4", "linux-test", "`linux-x64` (ext4)", "FileCat"),
        new("osx-arm64", "apfs", "AWQ-osx-arm64-apfs", "macos-test", "`osx-arm64` (APFS)", "FileCatArchiveWorker"),
    ];

    // One row of an archive-write route list: this build's own (ArchiveWriteRoutes.Qualified), or one given to
    // --check-cab-listing.
    private sealed record RouteRow(ArchiveWriteFormat Format, string Rid, string FileSystem, string Evidence);

    // One runtime's published payload as this manifest records it: the SHA-256 of the application assembly its composition
    // probe loads and of the worker its package lanes run.
    private sealed record PayloadIdentity(string Rid, string AppSha256, string WorkerSha256);

    // The ten formats each of the three runtimes lists, in their order there.
    private static readonly ArchiveWriteFormat[] Legacy =
    [
        ArchiveWriteFormat.Zip, ArchiveWriteFormat.Tar, ArchiveWriteFormat.TarGzip,
        ArchiveWriteFormat.TarBzip2, ArchiveWriteFormat.TarZstd, ArchiveWriteFormat.SevenZip,
        ArchiveWriteFormat.Gzip, ArchiveWriteFormat.Bzip2, ArchiveWriteFormat.Zstd,
        ArchiveWriteFormat.Rar5,
    ];

    private const string RequalificationSchema = "filecat-archive-requal/1", CabRouteSchema = "filecat-cab-route/1";
    private const string DecisionPath = "docs/validation/cab-archive/ROUTE_DECISION.md";

    // What every bundle of one manifest is checked against: the candidate, its tree and CAB case inventory, the packages
    // the manifest records, whether the receipts are the final production ones (WP-X4) or the pre-list ones (WP-X1), and
    // for the final ones each runtime's payload.
    private sealed record BundleContext(string Repo, string Commit, string Tree, JsonObject Inventory, string InventorySha,
        JsonArray Packages, bool Final, IReadOnlyDictionary<string, PayloadIdentity>? Payloads);

    private static void CheckCabPrelist(string repo, string commit, bool clean, List<(string Id, string File)> evidence,
        JsonObject manifest)
    {
        List<RouteRow> rows = BuildRoutes();
        if (rows.Any(route => route.Format == ArchiveWriteFormat.Cab))
            throw new ArgumentException("--cab-prelist requires a build with no listed CAB route.");
        foreach (CabRoute route in CabRoutes)
            if (!TenFormatsCite(rows, route, route.Id))
                throw new ArgumentException("The ten existing routes differ from the pre-list qualification candidate: " + route.Rid);
        if (rows.Count != CabRoutes.Length * Legacy.Length)
            throw new ArgumentException("The pre-list build has an unexpected archive route.");

        BundleContext context = Context(repo, commit, manifest, final: false, payloads: null);
        foreach (CabRoute route in CabRoutes)
        {
            CheckBundle(route, "r2", RequalificationSchema, context, evidence);
            CheckBundle(route, "cab", CabRouteSchema, context, evidence);
        }
        manifest["cabPrelist"] = new JsonObject
        {
            ["candidateCommit"] = commit,
            ["cleanCheckout"] = clean,
            ["existingRouteBundles"] = CabRoutes.Length,
            ["proposedCabRouteBundles"] = CabRoutes.Length,
        };
    }

    // WP-X4 (CAB plan §9): normal generation for a build that lists CAB routes. The ten formats of each of the three runtimes
    // cite their requalification ("<route>/r2") and each listed CAB route its own qualification ("<route>/cab"); the listed
    // CAB routes are exactly those the owner's dated decision, as the candidate commits it, lists. The manifest then checks
    // the three requalification bundles, whatever the decision lists, and exactly the approved routes' CAB bundles, against
    // the final receipts: a production route, package or final suite receipt names this candidate, and an earlier receipt of
    // another condition is reused only with its input-equivalence record. The receipts that ran the release's own bytes are
    // bound to them: each runtime's payload (--payload) is required, built from the candidate, and the production
    // composition's probe and every package lane must have run that payload's application assembly and worker.
    private static void CheckCabRoutes(string repo, string commit, bool clean, List<(string Id, string File)> evidence,
        List<(string Rid, string Folder)> payloads, JsonObject manifest)
    {
        List<CabRoute> approved = CabRouteShape(BuildRoutes());
        var (date, listed, blob) = ReadDecision(repo, commit);
        RequireAgreement(date, listed, approved);
        // Exactly the approved routes' bundles: CAB evidence of a route the decision leaves unlisted is no evidence here.
        foreach (CabRoute route in CabRoutes.Where(route => !approved.Contains(route)))
            if (evidence.Any(item => item.Id == route.Id + "/cab" || item.Id.StartsWith(route.Id + "/cab/", StringComparison.Ordinal)))
                throw new ArgumentException($"{route.Id}/cab is carried, and the owner's decision of {date} leaves {route.Rid} unlisted.");

        Dictionary<string, PayloadIdentity> identities = PayloadIdentities(commit, payloads, manifest);
        BundleContext context = Context(repo, commit, manifest, final: true, identities);
        foreach (CabRoute route in CabRoutes)
            CheckBundle(route, "r2", RequalificationSchema, context, evidence);
        foreach (CabRoute route in approved)
            CheckBundle(route, "cab", CabRouteSchema, context, evidence);
        manifest["cabRoutes"] = new JsonObject
        {
            ["candidateCommit"] = commit,
            ["cleanCheckout"] = clean,
            ["decision"] = new JsonObject { ["path"] = DecisionPath, ["blob"] = blob, ["date"] = date },
            ["listed"] = new JsonArray(approved.Select(route => (JsonNode)route.Rid).ToArray()),
            ["payloads"] = new JsonArray(CabRoutes.Select(route => (JsonNode)new JsonObject
            {
                ["rid"] = route.Rid, ["appAssembly"] = "FileCat.dll", ["appAssemblySha256"] = identities[route.Rid].AppSha256,
                ["worker"] = route.Worker, ["workerSha256"] = identities[route.Rid].WorkerSha256,
            }).ToArray()),
            ["requalificationBundles"] = CabRoutes.Length,
            ["cabRouteBundles"] = approved.Count,
        };
    }

    // The shape of a route list that lists CAB (CAB plan §9): each CAB row is a requested route, on its own file system and
    // citing its own "<route>/cab", listed once; the ten formats of each of the three runtimes cite their requalification
    // "<route>/r2"; and the list holds nothing else. Returns the routes it lists CAB on.
    private static List<CabRoute> CabRouteShape(IReadOnlyList<RouteRow> rows)
    {
        var approved = new List<CabRoute>();
        foreach (RouteRow row in rows.Where(route => route.Format == ArchiveWriteFormat.Cab))
        {
            CabRoute? route = CabRoutes.FirstOrDefault(item => item.Rid == row.Rid);
            if (route is null || row.FileSystem != route.FileSystem || row.Evidence != route.Id + "/cab" || approved.Contains(route))
                throw new ArgumentException($"A listed CAB route is not a requested route with its own evidence: {row.Rid} on " +
                    $"{row.FileSystem}, cited by {row.Evidence}.");
            approved.Add(route);
        }
        foreach (CabRoute route in CabRoutes)
            if (!TenFormatsCite(rows, route, route.Id + "/r2"))
                throw new ArgumentException($"The ten formats' routes of {route.Rid} do not cite their requalification {route.Id}/r2.");
        if (rows.Count != CabRoutes.Length * Legacy.Length + approved.Count)
            throw new ArgumentException("The build lists an unexpected archive route.");
        return approved;
    }

    // The build lists exactly the routes the owner approved.
    private static void RequireAgreement(string date, HashSet<CabRoute> listed, List<CabRoute> approved)
    {
        if (!listed.SetEquals(approved))
            throw new ArgumentException($"The owner's decision of {date} lists CAB on {Names(listed)}, and this build lists it on " +
                $"{Names(approved)}: the build lists exactly the approved routes.");
    }

    private static List<RouteRow> BuildRoutes() => ArchiveWriteRoutes.Qualified
        .Select(route => new RouteRow(route.Format, route.RuntimeIdentifier, route.FileSystem, route.EvidenceId)).ToList();

    // Whether a runtime's ten formats are listed in their order on the route's file system, each citing the evidence ID.
    private static bool TenFormatsCite(IReadOnlyList<RouteRow> rows, CabRoute route, string id)
    {
        var listed = rows.Where(item => item.Rid == route.Rid && item.Format != ArchiveWriteFormat.Cab).ToArray();
        return listed.Select(item => item.Format).SequenceEqual(Legacy) &&
            listed.All(item => item.FileSystem == route.FileSystem && item.Evidence == id);
    }

    // The owner's decision as the candidate commits it, dated no later than that commit.
    private static (string Date, HashSet<CabRoute> Listed, string Blob) ReadDecision(string repo, string commit)
    {
        string text = Git(repo, "show " + commit + ":" + DecisionPath);
        string stamp = Git(repo, "show -s --format=%cI " + commit).Trim();
        if (!DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset committed))
            throw new InvalidOperationException("git gave no commit date for " + commit + ": " + stamp);
        var (date, listed) = ParseDecision(text, committed);
        return (date, listed, Git(repo, "rev-parse " + commit + ":" + DecisionPath).Trim());
    }

    // The owner's decision in a route decision record: the section headed "## Owner's decision", which is the record's last.
    // It holds one date line, "Date: **<d MMMM yyyy>**", no later than the commit that holds the record, and one table: the
    // header "| Route | Listed or not listed | Owner's words |", its separator, and one row per requested route answering
    // "Listed" or "Not listed" and quoting the owner's words. A changed decision replaces that section, so the record is
    // refused rather than read in part when it holds what this reader would otherwise pass over:
    // - another heading that begins "Owner's decision" (at any level, with any suffix, capitals, apostrophe or spaces);
    // - any heading after the decision, of any level and in any syntax (a "#" heading, a setext underline, an HTML
    //   heading), which would open a section under another title, such as "Revised owner's decision";
    // - before the decision, a line of its table (the header, or a row whose first cell is a requested route) or a date
    //   line (IsDateLine);
    // - in the decision, a second date line, a line that begins "|" and is not the header, the separator or a route's row,
    //   or a second table.
    // A missing date, a route answered twice or not at all, another answer, or a row without the owner's words refuses it
    // too, and so does a request table ("## Routes requested") whose "Owner's decision" column says otherwise
    // (RequireRequestTableAgrees).
    private static (string Date, HashSet<CabRoute> Listed) ParseDecision(string text, DateTimeOffset committed)
    {
        string[] lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        int[] headings = Enumerable.Range(0, lines.Length).Where(index => DecisionHeading(lines[index])).ToArray();
        if (headings.Length == 0)
            throw new ArgumentException("The route decision record holds no owner's decision.");
        if (headings.Length > 1)
            throw new ArgumentException($"The route decision record holds {headings.Length} owner's decisions (" +
                string.Join("; ", headings.Select(index => lines[index].Trim())) + "): a later decision replaces the section, " +
                "so the record holds one.");
        if (lines[headings[0]] != "## Owner's decision")
            throw new ArgumentException($"The owner's decision is headed \"{lines[headings[0]]}\", not \"## Owner's decision\".");
        for (int index = headings[0] + 1; index < lines.Length; index++)
        {
            bool setext = index > headings[0] + 1 && SetextUnderline().IsMatch(lines[index]) &&
                lines[index - 1].Trim().Length > 0 && !IsTableLine(lines[index - 1]);
            if (setext || AtxHeading().IsMatch(lines[index]) || HtmlHeading().IsMatch(lines[index]))
                throw new ArgumentException("The owner's decision is not the last section of the record: \"" +
                    lines[setext ? index - 1 : index].Trim() + "\" follows it, and a later decision replaces the section.");
        }
        foreach (string line in lines[..headings[0]])
        {
            string[] cells = TableCells(line.Trim()).Select(Plain).ToArray();
            if (cells.SequenceEqual(["route", "listed or not listed", "owner's words"]))
                throw new ArgumentException("The owner's decision's table header stands outside its section: " + line.Trim());
            if (cells is [var named, ..] && CabRoutes.Any(route => named == Plain(route.Decision)))
                throw new ArgumentException("A route's answer stands outside the owner's decision: " + line.Trim());
            if (IsDateLine(line))
                throw new ArgumentException("A date line stands outside the owner's decision: " + line.Trim());
        }
        string[] section = lines[(headings[0] + 1)..];

        string[] dateLines = section.Where(IsDateLine).ToArray();
        if (dateLines.Length > 1)
            throw new ArgumentException("The owner's decision has more than one date line: " +
                string.Join("; ", dateLines.Select(line => line.Trim())));
        Match dated = DecisionDate().Match(dateLines.Length == 1 ? dateLines[0] : "");
        if (!dated.Success || !DateTime.TryParseExact(dated.Groups[1].Value, "d MMMM yyyy", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out DateTime day))
            throw new ArgumentException("The owner's decision is not dated.");
        string date = dated.Groups[1].Value;
        if (DateOnly.FromDateTime(day) > DateOnly.FromDateTime(committed.DateTime))
            throw new ArgumentException($"The owner's decision is dated {date}, after the commit that holds it " +
                $"({committed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}).");

        // The table: every line of the section that begins "|", which must be one block of lines.
        int first = System.Array.FindIndex(section, IsTableLine);
        string[] table = first < 0 ? [] : section.Skip(first).TakeWhile(IsTableLine).Select(line => line.Trim()).ToArray();
        if (section.Count(IsTableLine) != table.Length)
            throw new ArgumentException("The owner's decision holds more than one table: its answers are the rows of one.");
        if (table.Length > 0 && !TableCells(table[0]).SequenceEqual(["Route", "Listed or not listed", "Owner's words"]))
            throw new ArgumentException("The owner's decision's table does not open with its header " +
                "\"| Route | Listed or not listed | Owner's words |\": " + table[0]);
        if (table.Length > 0 && (table.Length < 2 || TableCells(table[1]) is not { Length: 3 } separator ||
                !separator.All(cell => TableSeparator().IsMatch(cell))))
            throw new ArgumentException("The header of the owner's decision's table is not followed by its separator.");
        var answered = new HashSet<CabRoute>();
        var listed = new HashSet<CabRoute>();
        foreach (string line in table.Skip(2))
        {
            string[] cells = line.Split('|');
            if (cells.Length != 5 || cells[0].Length != 0 || cells[4].Length != 0)
                throw new ArgumentException("A row of the owner's decision is not a route, an answer and the owner's words: " + line);
            string name = cells[1].Trim(), answer = cells[2].Trim(), words = cells[3].Trim();
            CabRoute route = CabRoutes.FirstOrDefault(item => item.Decision == name) ??
                throw new ArgumentException("The owner's decision answers for a route that was not requested: " + name);
            if (!answered.Add(route))
                throw new ArgumentException("The owner's decision answers twice for " + name + ".");
            if (answer is not ("Listed" or "Not listed"))
                throw new ArgumentException($"The owner's decision for {name} is neither \"Listed\" nor \"Not listed\": {answer}");
            if (words.Count(character => character == '"') < 2)
                throw new ArgumentException($"The owner's decision for {name} quotes no words of the owner.");
            if (answer == "Listed") listed.Add(route);
        }
        if (answered.Count != CabRoutes.Length)
            throw new ArgumentException("The owner's decision does not answer for every requested route: " +
                Names(CabRoutes.Where(route => !answered.Contains(route))) + " unanswered.");
        RequireRequestTableAgrees(lines[..headings[0]], listed);
        return (date, listed);
    }

    // The request's own table, under "## Routes requested", names each requested route once (its RID, and its file
    // system where the table has that column) with the owner's decision on it in an "Owner's decision" column. That column
    // says what the decision says, answer for answer: a withdrawal written in the request table alone would otherwise
    // leave the route listed.
    private static void RequireRequestTableAgrees(string[] request, HashSet<CabRoute> listed)
    {
        int[] headings = Enumerable.Range(0, request.Length).Where(index => AtxHeading().Match(request[index]) is
            { Success: true } heading && Plain(heading.Groups[1].Value.Trim().TrimEnd('#')) == "routes requested").ToArray();
        if (headings.Length != 1)
            throw new ArgumentException($"The route decision record holds {headings.Length} \"## Routes requested\" sections: " +
                "one table names the requested routes and the owner's decision on each.");
        int end = headings[0] + 1;
        while (end < request.Length && !AtxHeading().IsMatch(request[end])) end++;
        string[] section = request[(headings[0] + 1)..end];
        int first = System.Array.FindIndex(section, IsTableLine);
        string[] table = first < 0 ? [] : section.Skip(first).TakeWhile(IsTableLine).Select(line => line.Trim()).ToArray();
        if (table.Length == 0 || section.Count(IsTableLine) != table.Length)
            throw new ArgumentException("The routes requested section does not hold one table of the requested routes.");
        string[] header = TableCells(table[0]).Select(Plain).ToArray();
        int routeColumn = System.Array.IndexOf(header, "route"), answerColumn = System.Array.IndexOf(header, "owner's decision");
        int systemColumn = System.Array.IndexOf(header, "filesystem");
        if (routeColumn < 0 || answerColumn < 0)
            throw new ArgumentException("The routes requested table has no \"Route\" or no \"Owner's decision\" column: " + table[0]);
        if (table.Length < 2 || TableCells(table[1]).Length != header.Length ||
                !TableCells(table[1]).All(cell => TableSeparator().IsMatch(cell)))
            throw new ArgumentException("The header of the routes requested table is not followed by its separator.");
        var named = new HashSet<CabRoute>();
        foreach (string line in table.Skip(2))
        {
            string[] cells = TableCells(line);
            if (cells.Length != header.Length)
                throw new ArgumentException("A row of the routes requested table does not have the header's columns: " + line);
            CabRoute route = CabRoutes.FirstOrDefault(item => Plain(cells[routeColumn]) == item.Rid &&
                    (systemColumn < 0 || Plain(cells[systemColumn]) == Plain(item.FileSystem))) ??
                throw new ArgumentException("The routes requested table names a route that was not requested: " + line);
            if (!named.Add(route))
                throw new ArgumentException($"The routes requested table names {route.Rid} twice.");
            string decided = listed.Contains(route) ? "Listed" : "Not listed";
            if (cells[answerColumn] != decided)
                throw new ArgumentException($"The routes requested table records \"{cells[answerColumn]}\" for {route.Rid}, and " +
                    $"the owner's decision says \"{decided}\": the request table and the decision record one decision.");
        }
        if (named.Count != CabRoutes.Length)
            throw new ArgumentException("The routes requested table does not name every requested route: " +
                Names(CabRoutes.Where(route => !named.Contains(route))) + " missing.");
    }

    // A heading at any level whose title begins "Owner's decision", whatever its capitals, apostrophe, spaces or suffix.
    private static bool DecisionHeading(string line)
    {
        Match heading = AtxHeading().Match(line);
        return heading.Success && Plain(heading.Groups[1].Value.Trim().TrimEnd('#')).StartsWith("owner's decision",
            StringComparison.Ordinal);
    }

    // Text as the decision reader compares names: without backticks, any apostrophe as "'", each run of spaces of any kind
    // (a no-break space too) as one space, in lower case: a route as its row names it, "`osx-arm64` (APFS)", becomes
    // "osx-arm64 (apfs)".
    private static string Plain(string text) =>
        Spaces().Replace(text.Replace("`", "").Replace('’', '\'').Replace('‘', '\'').Replace('ʼ', '\''), " ").Trim()
            .ToLowerInvariant();

    // A line that dates something, well formed or not. Once its Markdown markers (quote, list, table pipe) and emphasis are
    // set aside, it begins with a date ("4 December 2026", "December 4, 2026", "2026-12-04"), or one of its first four
    // words is a date word ("Date:", "Dated", "Decision date:", "Date of decision") or a word of change ("Revised on",
    // "Updated", "Amended", "Superseded", "Replaced", "Corrected", "Withdrawn", "Effective"). Prose that mentions a date
    // further on ("On 2 December 2026, before the conditions were met, the owner wrote", "complete on 5 December 2026")
    // is not one: the record's request sections hold such sentences.
    private static bool IsDateLine(string line)
    {
        string text = LineMarkers().Replace(line.Replace("*", "").Replace("_", "").Replace("`", ""), "");
        return LeadingDate().IsMatch(text) || DateWord().IsMatch(text);
    }

    private static bool IsTableLine(string line) => line.TrimStart().StartsWith('|');

    // The cells of a table line between its outer pipes, trimmed; a line that does not both begin and end with a pipe has none.
    private static string[] TableCells(string line) =>
        line.Length >= 2 && line[0] == '|' && line[^1] == '|' ? line[1..^1].Split('|').Select(cell => cell.Trim()).ToArray() : [];

    [GeneratedRegex(@"^Date: \*\*(\d{1,2} [A-Z][a-z]+ \d{4})\*\*")]
    private static partial Regex DecisionDate();

    [GeneratedRegex(@"^[\s>|+-]*(?:\d+[.)]\s+)?")]
    private static partial Regex LineMarkers();

    [GeneratedRegex(@"^(?:\d{1,2}(?:st|nd|rd|th)?\s+(?:jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)[a-z]*\.?,?\s+\d{4}|" +
        @"(?:jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)[a-z]*\.?\s+\d{1,2}(?:st|nd|rd|th)?,?\s+\d{4}|\d{4}-\d{1,2}-\d{1,2})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LeadingDate();

    [GeneratedRegex(@"^(?:\S+\s+){0,3}?[^\p{L}\s]*(?:date[sd]?|revised|updated|amended|superseded|replaced|corrected|withdrawn|" +
        @"effective)(?!\p{L})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DateWord();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"^ {0,3}#{1,6}(?:[ \t]+(.*))?$")]
    private static partial Regex AtxHeading();

    // A setext heading's underline; the line above it, unless blank or a table line, is the heading.
    [GeneratedRegex(@"^ {0,3}(?:=+|-+)[ \t]*$")]
    private static partial Regex SetextUnderline();

    [GeneratedRegex(@"^ {0,3}<h[1-6](?:[\s>/]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlHeading();

    [GeneratedRegex(@"^:?-{3,}:?$")]
    private static partial Regex TableSeparator();

    // --check-cab-listing: the listing checks of a build that lists CAB routes, alone (the route list's shape, the owner's
    // decision and their agreement), on a decision text and a route list given here, or this build's own list. A decision
    // or a route list can be tried before it is committed, and each refusal is pinned by a table of cases
    // (eng/validation/cab-archive/test_manifest_cab_prelist.py). It names no candidate and writes nothing.
    private static int CheckCabListing(string[] args)
    {
        string? decision = null, committed = null, routes = null;
        for (int i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException(args[i] + " needs a value.");
            switch (args[i])
            {
                case "--decision": decision = Path.GetFullPath(Next()); break;
                case "--committed": committed = Next(); break;
                case "--routes": routes = Path.GetFullPath(Next()); break;
                default: throw new ArgumentException("Unknown argument: " + args[i]);
            }
        }
        if (decision is null || committed is null)
            throw new ArgumentException("--check-cab-listing needs --decision and --committed.");
        if (!DateTimeOffset.TryParse(committed, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset when))
            throw new ArgumentException("--committed takes an ISO 8601 date: " + committed);
        List<RouteRow> rows = routes is null ? BuildRoutes() : ReadRoutes(routes);
        if (!rows.Any(row => row.Format == ArchiveWriteFormat.Cab))
            throw new ArgumentException("The route list lists no CAB route: these are the checks of a build that lists one.");
        List<CabRoute> approved = CabRouteShape(rows);
        var (date, listed) = ParseDecision(File.ReadAllText(decision), when);
        RequireAgreement(date, listed, approved);
        Console.WriteLine($"CAB listing accepted: the owner's decision of {date} and the route list both list CAB on {Names(approved)}.");
        return 0;
    }

    // A route list as JSON: an array of rows with "format", "rid", "fileSystem" and "evidence", as a manifest's
    // routes.archiveWrite holds them.
    private static List<RouteRow> ReadRoutes(string path)
    {
        JsonArray rows;
        try
        {
            rows = JsonNode.Parse(File.ReadAllBytes(path)) as JsonArray
                ?? throw new ArgumentException("The route list is not a JSON array: " + path);
        }
        catch (JsonException ex) { throw new ArgumentException("Invalid route list JSON: " + path, ex); }
        return rows.Select(node =>
        {
            JsonObject row = Object(node, "route row");
            string format = Value(row, "format");
            if (!Enum.TryParse(format, out ArchiveWriteFormat parsed) || parsed.ToString() != format)
                throw new ArgumentException("A route row names no archive format: " + format);
            return new RouteRow(parsed, Value(row, "rid"), Value(row, "fileSystem"), Value(row, "evidence"));
        }).ToList();
    }

    // Each of the three runtimes' published payload (--payload <rid>=<folder>), once, with its application assembly built
    // from the candidate, and the SHA-256 this manifest records for that assembly and for the runtime's worker. All three
    // are required whatever the decision lists: every runtime's requalification runs package lanes on this build's workers.
    // The hashes compared are the ones the manifest records, so what it says and what it required are one number read once.
    private static Dictionary<string, PayloadIdentity> PayloadIdentities(string commit, List<(string Rid, string Folder)> payloads,
        JsonObject manifest)
    {
        var result = new Dictionary<string, PayloadIdentity>(StringComparer.Ordinal);
        foreach (CabRoute route in CabRoutes)
        {
            var given = payloads.Where(payload => payload.Rid == route.Rid).ToArray();
            if (given.Length != 1)
                throw new ArgumentException($"A build that lists CAB routes needs the published payload of {route.Rid} once " +
                    $"(--payload {route.Rid}=<folder>), not {given.Length} times.");
            string app = Path.Combine(given[0].Folder, "FileCat.dll");
            string? built = File.Exists(app) ? SourceCommit(FileVersionInfo.GetVersionInfo(app).ProductVersion) : null;
            if (!string.Equals(built, commit, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"The {route.Rid} payload's FileCat.dll was built from {built ?? "an unnamed source"}, not {commit}.");
            JsonArray files = Array(manifest["payloads"]!.AsArray().Select(node => Object(node, "payload"))
                .Single(payload => Value(payload, "rid") == route.Rid), "files");
            string Recorded(string name) => files.Select(node => Object(node, "payload file"))
                .Where(file => Value(file, "path") == name).Select(file => Value(file, "sha256")).SingleOrDefault()
                ?? throw new ArgumentException($"The {route.Rid} payload has no {name}.");
            result[route.Rid] = new PayloadIdentity(route.Rid, Recorded("FileCat.dll"), Recorded(route.Worker));
        }
        return result;
    }

    private static string Names(IEnumerable<CabRoute> routes)
    {
        var set = routes.ToHashSet();
        string[] names = CabRoutes.Where(set.Contains).Select(route => route.Rid).ToArray();
        return names.Length == 0 ? "no route" : string.Join(", ", names);
    }

    private static BundleContext Context(string repo, string commit, JsonObject manifest, bool final,
        IReadOnlyDictionary<string, PayloadIdentity>? payloads)
    {
        string path = Path.Combine(repo, "eng", "validation", "cab-archive", "test-cases.json");
        var inventory = JsonNode.Parse(File.ReadAllBytes(path))?.AsObject()
            ?? throw new ArgumentException("The CAB case inventory is missing.");
        Require(File.ReadAllText(path) == Git(repo, "show " + commit + ":eng/validation/cab-archive/test-cases.json"),
            "The CAB case inventory differs from the candidate commit.");
        return new(repo, commit, Git(repo, "rev-parse " + commit + "^{tree}").Trim(), inventory, Hash(path),
            manifest["packages"]!.AsArray(), final, payloads);
    }

    // A refusal inside a bundle names the bundle's ID, so a failed requalification on Windows says AWQ-win-x64-NTFS/r2.
    private static void CheckBundle(CabRoute route, string role, string schema, BundleContext context,
        List<(string Id, string File)> evidence)
    {
        string id = route.Id + "/" + role;
        try { CheckBundleReceipts(route, role, schema, context, evidence); }
        catch (ArgumentException ex) when (!ex.Message.StartsWith(id, StringComparison.Ordinal))
        { throw new ArgumentException(id + ": " + ex.Message, ex); }
    }

    // The receipts a final bundle cannot carry from an earlier commit: production route, package and final suite receipts
    // always name the actual release candidate (CAB plan §9).
    private static bool NamesCandidate(string caseId) =>
        caseId is "xunit-full" or "native-ten-formats" or "native-jobs" or "production-composition" ||
        caseId.StartsWith("package-", StringComparison.Ordinal);

    private static void CheckBundleReceipts(CabRoute route, string role, string schema, BundleContext context,
        List<(string Id, string File)> evidence)
    {
        string repo = context.Repo, commit = context.Commit, tree = context.Tree;
        string id = route.Id + "/" + role;
        var entries = evidence.Where(item => item.Id == id).ToArray();
        if (entries.Length != 1)
            throw new ArgumentException(id + " needs exactly one bundle, found " + entries.Length + ".");
        JsonObject bundle = ReadObject(entries[0].File);
        Require(Value(bundle, "schema") == schema && Value(bundle, "id") == id &&
                Value(bundle, "rid") == route.Rid && Value(bundle, "fileSystem") == route.FileSystem &&
                Value(bundle, "candidateCommit") == commit,
            id + " has the wrong schema, route, filesystem or candidate.");
        var receipts = Array(bundle, "receipts");
        string[] expected = ExpectedCases(role, route.Rid, context.Final);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonNode? node in receipts)
        {
            JsonObject entry = Object(node, id + " receipt");
            string caseId = Value(entry, "caseId");
            Require(expected.Contains(caseId, StringComparer.Ordinal) && seen.Add(caseId),
                id + " has an unexpected or duplicate case: " + caseId);
            string testedCommit = Value(entry, "testedCommit");
            Require(Value(entry, "result") == "passed",
                id + "/" + caseId + " does not pass.");
            if (testedCommit != commit)
            {
                if (context.Final && NamesCandidate(caseId))
                    throw new ArgumentException($"{id}/{caseId} was tested on {testedCommit}: a production route, package or final " +
                        $"suite receipt names the release candidate {commit}.");
                CheckInputEquivalence(repo, testedCommit, commit, caseId, entry, Path.GetDirectoryName(entries[0].File)!);
            }
            string leaf = Value(entry, "file");
            Require(Path.GetFileName(leaf) == leaf && leaf is not ("." or "..") && leaf.Length > 0,
                id + "/" + caseId + " names a receipt outside its packet.");
            string path = Path.Combine(Path.GetDirectoryName(entries[0].File)!, leaf);
            FileInfo info = new(path);
            Require(info.Exists && !info.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
                Value(entry, "sha256") == Hash(path), id + "/" + caseId + " has a missing or changed receipt.");
            JsonObject receipt = ReadObject(path);
            string testedTree = testedCommit == commit ? tree : Git(repo, "rev-parse " + testedCommit + "^{tree}").Trim();
            CheckReceipt(route, caseId, testedCommit, testedTree, context.Inventory, context.InventorySha, receipt, path,
                context.Packages, context.Payloads?[route.Rid]);
        }
        Require(seen.SetEquals(expected), id + " is missing " + string.Join(", ", expected.Except(seen)) + ".");
    }

    private static void CheckInputEquivalence(string repo, string testedCommit, string candidateCommit,
        string caseId, JsonObject entry, string packet)
    {
        Require(testedCommit.Length == 40 && testedCommit.All(Uri.IsHexDigit) &&
                candidateCommit.Length == 40 && candidateCommit.All(Uri.IsHexDigit),
            "Input equivalence names an invalid commit.");
        JsonObject reference = Object(entry["inputEquivalence"], "input equivalence reference");
        string leaf = Value(reference, "file");
        Require(Path.GetFileName(leaf) == leaf && leaf is not ("." or ".."),
            "Input equivalence names a file outside the packet.");
        string path = Path.Combine(packet, leaf);
        FileInfo file = new(path);
        Require(file.Exists && !file.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
                Value(reference, "sha256") == Hash(path), "Input equivalence is missing or changed.");
        JsonObject record = ReadObject(path);
        Require(Value(record, "schema") == "filecat-cab-input-equivalence/1" &&
                Value(record, "caseId") == caseId &&
                Value(record, "testedCommit") == testedCommit &&
                Value(record, "candidateCommit") == candidateCommit &&
                Value(record, "result") == "passed",
            "Input equivalence has wrong identity or result.");
        // --no-renames: a renamed file is listed under its old path and its new one. Git's rename detection would list it
        // under the new path alone, so an input moved to a path permitted below would pass as a permitted change.
        string[] actual = Git(repo, "diff --name-only --no-renames " + testedCommit + " " + candidateCommit)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string[] recorded = Array(record, "changedPaths").Select(value =>
            value?.GetValue<string>() ?? throw new ArgumentException("Invalid input equivalence path.")).ToArray();
        Require(actual.Length > 0 && actual.SequenceEqual(recorded) &&
                actual.All(path => EquivalentInputChange(path) ||
                    // The extractor selector is only an input to matrix W itself.
                    caseId is not ("interop-write" or "interop-cross") &&
                        path == "eng/validation/cab-archive/CabInterop/Program.Extract.cs" ||
                    (caseId is "fuzz-shared" or "fuzz-affected") && EquivalentFuzzInputChange(path) ||
                    (caseId is "interop-write" or "interop-cross") && EquivalentInteropInputChange(path) ||
                    EquivalentZipSeedChange(repo, testedCommit, candidateCommit, caseId, path) ||
                    EquivalentStructuredRunnerSchedulerChange(repo, testedCommit, candidateCommit, path) ||
                    EquivalentRouteListingChange(repo, testedCommit, candidateCommit, caseId, path) ||
                    EquivalentFuzzHelperFixChange(repo, testedCommit, candidateCommit, caseId, path) ||
                    EquivalentCopyLinkMergeChange(repo, testedCommit, candidateCommit, caseId, path)),
            "Input equivalence does not match the candidate's non-input changes.");
    }

    private static bool EquivalentRouteListingChange(string repo, string testedCommit, string candidateCommit,
        string caseId, string path) =>
        // WP-X4's listing of the CAB routes: the route list's data and two evidence ID helpers. Only the App's startup
        // composition (AppServices), the route tests, this tool and the edit-storage route list read them, and that list
        // (whose IDs do not change) is read only by AppServices and this tool: no fuzz target and no Core code that one
        // reaches refers to either type, so the fuzz campaign of 8c59 ran the same code. Every other case runs again on
        // the final candidate. Both blobs of each file are pinned, so a later edit of the list cannot inherit this.
        caseId is "fuzz-shared" or "fuzz-affected" &&
        path is "src/FileCat.Core/Archives/ArchiveWriteRoutes.cs" or "src/FileCat.Core/Archives/ArchiveRouteEvidence.cs" &&
        (path, Git(repo, "rev-parse " + testedCommit + ":" + path).Trim(),
            Git(repo, "rev-parse " + candidateCommit + ":" + path).Trim()) is
            ("src/FileCat.Core/Archives/ArchiveWriteRoutes.cs", "26947d9876dd32967f87c049fd4b8b01a5bebb7e",
                "04ed851fded15464d627abdc7923ce6777baa4f5") or
            ("src/FileCat.Core/Archives/ArchiveRouteEvidence.cs", "cb31d6884349f5e6619d5b032967f8a7f0a6b42c",
                "a0f7584d8dbb160e7394e32a1154b3d308c0706d");

    private static bool EquivalentFuzzHelperFixChange(string repo, string testedCommit, string candidateCommit,
        string caseId, string path) =>
        // Two fixes after 3cf3 in files the fuzz build reads, both blobs of each pinned so a later edit cannot inherit this.
        // MacArchiveProcess compiles into the FileCat.Core.dll the harness links and instruments, but only the App's macOS
        // startup composition (MacArchiveJobBackend, in the same file) and tests construct it: every fuzz target runs the
        // worker session with an in-process stand-in. CabSignedFixture is compiled by the harness, whose read and write
        // targets' seed builders make their signed seeds with Build(cabinet): the change makes the extra certificates, which
        // only a variant that asks for them writes and no harness target does, without attaching their keys, and makes
        // none for a fixture that writes none, so every seed is built from the same fields as before. Every other case
        // runs again on the final candidate.
        caseId is "fuzz-shared" or "fuzz-affected" &&
        path is "src/FileCat.Core/Archives/MacOS/MacArchiveProcess.cs" or "tests/FileCat.Core.Tests/CabSignedFixture.cs" &&
        (path, Git(repo, "rev-parse " + testedCommit + ":" + path).Trim(),
            Git(repo, "rev-parse " + candidateCommit + ":" + path).Trim()) is
            ("src/FileCat.Core/Archives/MacOS/MacArchiveProcess.cs", "ed8caddb45230243c7de535cf4aabf9c6005887b",
                "235f0976f881cc7270afbffed91093bc76942a09") or
            ("tests/FileCat.Core.Tests/CabSignedFixture.cs", "0bf234b8a66094fece7a60b13fe5e087d11a2118",
                "52c11abbfbe0e8ab9f179a160ad3675c580a9cbe");

    private static bool EquivalentCopyLinkMergeChange(string repo, string testedCommit, string candidateCommit,
        string caseId, string path) =>
        // After the fifth final candidate: main's copy of a directly selected FTP file marked as a link (merged in
        // 7728dc45b) changes two files of the FileCat.Core.dll the harness links and instruments. ResourceProvider gains
        // the virtual CanCopySelectedFileLink, false unless a provider overrides it (only FileCat.Remote's SftpProvider
        // does, for FTP profiles); StreamTransferExecutor, the copy and extract executor for file-system destinations,
        // asks it before it skips a selected link. No fuzz target constructs that executor or runs a copy or extract job
        // (the publication target's job is an archive update), and FileCat.Remote is not in the fuzz build. Every other
        // case runs again on the final candidate. Both blobs of each file are pinned, so a later edit cannot inherit this.
        caseId is "fuzz-shared" or "fuzz-affected" &&
        path is "src/FileCat.Core/Jobs/StreamTransferExecutor.cs" or "src/FileCat.Core/Resources/ResourceProvider.cs" &&
        (path, Git(repo, "rev-parse " + testedCommit + ":" + path).Trim(),
            Git(repo, "rev-parse " + candidateCommit + ":" + path).Trim()) is
            ("src/FileCat.Core/Jobs/StreamTransferExecutor.cs", "1f23a924f2c44eabcc440368a41d71985ffbe4a2",
                "a4e7719ceb35baa9325a59951b15e4b178fb3533") or
            ("src/FileCat.Core/Resources/ResourceProvider.cs", "d3365596c7e4953f14bc22dae839b4c149d39f3d",
                "c424d03a2d0b73c631eb6082a808a122d45b71da");

    private static bool EquivalentZipSeedChange(string repo, string testedCommit,
        string candidateCommit, string caseId, string path) =>
        // Only the test-only ZIP assessment seed timestamp changed. Ordinary suites,
        // native jobs, interop and packages do not compile the fuzz harness.
        caseId is not ("fuzz-shared" or "fuzz-affected" or "qualification-composition") &&
        path == "eng/validation/archive-writing/ArchiveFuzzHarness/ZipTargets.cs" &&
        Git(repo, "rev-parse " + testedCommit + ":" + path).Trim() == "ad075b5e69085551e1d02df461e2db33ed98435d" &&
        Git(repo, "rev-parse " + candidateCommit + ":" + path).Trim() == "a785582d50c4a570cb868a8f53e8464d083f9699";

    private static bool EquivalentStructuredRunnerSchedulerChange(string repo, string testedCommit,
        string candidateCommit, string path) =>
        // These blobs differ only in --disable-build-servers -m:1 on two build commands.
        // Pin both blobs so a later runner edit cannot inherit this exception.
        path == "eng/validation/archive-writing/run_structured_lanes_windows.ps1" &&
        Git(repo, "rev-parse " + testedCommit + ":" + path).Trim() == "c0a58e55b607026dfc46f262a2cdc3c5d92b98d1" &&
        Git(repo, "rev-parse " + candidateCommit + ":" + path).Trim() == "386c807fbbe5f8b81a1758e03b5fcd91fe6e7484";

    private static bool EquivalentInputChange(string path) =>
        path.StartsWith("eng/ArchiveReleaseManifest/", StringComparison.Ordinal) ||
        // The case inventory is read by the receipt checkers and this tool, never by a build or a test. A reused
        // xUnit receipt must still name the candidate inventory's SHA-256 (CheckXunit), so it was derived from its
        // retained TRXs under the candidate's own cases; no other receipt reads the inventory.
        path == "eng/validation/cab-archive/test-cases.json" ||
        // The test plan is read by no build, test or lane. (UI_TEXT.md is: the CAB text oracle of the tests reads it.)
        path == "docs/design/cab/TESTS.md" ||
        path is "eng/validation/cab-archive/CabCompositionProbe/CabCompositionProbe.csproj" or
            "eng/validation/cab-archive/CabCompositionProbe/Program.cs" or
            "eng/validation/cab-archive/CabCompositionProbe/packages.lock.json" ||
        path == "eng/validation/cab-archive/test_manifest_cab_prelist.py" ||
        path == "eng/validation/cab-archive/cab_route_fixture.py" ||
        path == "eng/validation/archive-writing/test_manifest_edit_binding.py" ||
        path == "eng/validation/cab-archive/test_release_register.py" ||
        path == "eng/validation/archive-writing/verify_fuzz_seed_parity.py" ||
        path == "eng/validation/archive-writing/compare_worker_seed_archives.py" ||
        path == "eng/validation/archive-writing/collect_fuzz_corpora_guest.py" ||
        path == "eng/validation/archive-writing/verify_collected_corpus.py" ||
        path == "eng/validation/archive-writing/test_verify_collected_corpus.py" ||
        path == "eng/validation/archive-writing/run_corpus_replay_unix.sh" ||
        path == "eng/validation/archive-writing/seal_fuzz_candidate_guest.py" ||
        path == "eng/validation/archive-writing/verify_fuzz_candidate_transport.py" ||
        path == "eng/validation/archive-writing/verify_structured_lanes.py" ||
        path == "eng/validation/archive-writing/run_corpus_replay_windows.ps1" ||
        path == "eng/validation/archive-writing/test_mixed_fuzz_campaign.py" ||
        path == "docs/validation/archive-writing/PACKAGE_ROUTE_TESTS.md" ||
        // These are retained platform descriptions, not build or fixture inputs.
        path is "docs/validation/cab-archive/runs/WP-W10-interop-4b0d/linux-machine.txt" or
            "docs/validation/cab-archive/runs/WP-W10-interop-4b0d/macos-machine.txt" ||
        // The pre-list manifest's retained edit check reports: the committed checker's verdicts on the existing
        // routes' edit archives, read by no build, test or lane.
        path is "docs/validation/cab-archive/runs/AWQ-r2-8c59/edit-check-8c59-win.txt" or
            "docs/validation/cab-archive/runs/AWQ-r2-8c59/edit-check-8c59-ubuntu.txt" or
            "docs/validation/cab-archive/runs/AWQ-r2-8c59/edit-check-8c59-mac.txt" ||
        path is "docs/validation/cab-archive/runs/CAB-FUZZ-host-reader-timeout-5175-2/driver.log.gz" or
            "docs/validation/cab-archive/runs/CAB-FUZZ-host-reader-timeout-5175-2/result.json.gz" ||
        // Historical run logs and invocation recipes contain role labels only.
        (path is
            "docs/validation/cab-archive/runs/CAB-FUZZ-host-reader-timeout-5175-2/repeat-2s.log" or
            "docs/validation/cab-archive/runs/CAB-FUZZ-host-reader-timeout-5175-2/replay-10s.log" or
            "docs/validation/cab-archive/runs/WP-E2-host-reader-fuzz-finding-20261130/host-reader-focused-linux.log" or
            "docs/validation/cab-archive/runs/WP-E2-host-reader-fuzz-finding-20261130/host-reader-focused-macos.log" or
            "docs/validation/cab-archive/runs/WP-L4-codes-match-osx-arm64-535/lzx-codes-macos.log" or
            "docs/validation/cab-archive/runs/WP-L4-codes-match-osx-arm64-535/lzx-determinism-macos.log" or
            "docs/validation/cab-archive/runs/WP-L4-codes-match-osx-arm64-535/lzx-matchfinder-macos.log" or
            "docs/validation/cab-archive/runs/WP-L4-codes-match-osx-arm64-535/run.sh" or
            "docs/validation/cab-archive/runs/WP-L4-codes-osx-arm64-70ea/lzx-codes-macos.log" or
            "docs/validation/cab-archive/runs/WP-L4-codes-osx-arm64-70ea/lzx-determinism-macos.log" or
            "docs/validation/cab-archive/runs/WP-L4-codes-osx-arm64-70ea/run.sh" or
            "docs/validation/cab-archive/runs/WP-L4-determinism-linux-x64-c97/lzx-determinism-linux.log" or
            "docs/validation/cab-archive/runs/WP-L4-determinism-osx-20261129/encoder-test.log" or
            "docs/validation/cab-archive/runs/WP-L4-determinism-osx-20261129/run.sh" or
            "docs/validation/cab-archive/runs/WP-L4-determinism-win-x64-535/lzx-determinism-windows.log" or
            "docs/validation/cab-archive/runs/WP-L5-arena-20261129/memory-and-encoder-tests.log" or
            "docs/validation/cab-archive/runs/WP-L5-current-c760-20261201/memory-current.log" or
            "docs/validation/cab-archive/runs/WP-L5-determinism-105/lzx-determinism-linux-105.log" or
            "docs/validation/cab-archive/runs/WP-L5-determinism-105/lzx-determinism-macos-105.log" or
            "docs/validation/cab-archive/runs/WP-L5-determinism-105/lzx-determinism-windows-105.log" or
            "docs/validation/cab-archive/runs/WP-L5-determinism-105/run-linux-105.sh" or
            "docs/validation/cab-archive/runs/WP-L5-determinism-105/run-macos-105.sh" or
            "docs/validation/cab-archive/runs/WP-L5-memory-test.log" or
            "docs/validation/cab-archive/runs/WP-L5-selected-20261129/memory.log") ||
        (path.StartsWith("docs/release/1.1.0/", StringComparison.Ordinal) ||
         path.StartsWith("docs/release/1.2.0/", StringComparison.Ordinal)) &&
            path.EndsWith(".md", StringComparison.Ordinal) ||
        // 1.1.0's gate inventory: read only by the release register validator and its test.
        path == "docs/release/1.1.0/RELEASE_GATES.json" ||
        path.StartsWith("docs/validation/cab-archive/", StringComparison.Ordinal) &&
            (path.EndsWith(".md", StringComparison.Ordinal) ||
             path.StartsWith("docs/validation/cab-archive/runs/", StringComparison.Ordinal) &&
                 (path.EndsWith(".json", StringComparison.Ordinal) || path.EndsWith(".trx", StringComparison.Ordinal) ||
                  path.StartsWith("docs/validation/cab-archive/runs/WP-S1-trust-replay-20261130/", StringComparison.Ordinal) &&
                      path.EndsWith(".tar.gz", StringComparison.Ordinal) ||
                  path.StartsWith("docs/validation/cab-archive/runs/WP-S1-trust-replay-5175-20261130/", StringComparison.Ordinal) &&
                      path.EndsWith(".tar.gz", StringComparison.Ordinal) ||
                  path == "docs/validation/cab-archive/runs/WP-X1-legacy-fuzz-17e-20261130/corpus.tar.gz" ||
                  path == "docs/validation/cab-archive/runs/WP-E2-structured-mac-913-20261130/seeds.tar.gz" ||
                  path == "docs/validation/cab-archive/runs/WP-E2-structured-mac-913-20261130/structured-osx-arm64.tar.gz" ||
                  path == "docs/validation/cab-archive/runs/WP-S1-structured-mac-913-20261130/structured-osx-arm64.tar.gz" ||
                  path == "docs/validation/cab-archive/runs/WP-W9-structured-mac-60be-20261130/seeds.tar.gz" ||
                  path == "docs/validation/cab-archive/runs/WP-W9-structured-mac-60be-20261130/structured-osx-arm64.tar.gz" ||
                  path == "docs/validation/cab-archive/runs/G-READ-structured-win-913-20261130/seeds.tar.gz" ||
                  path == "docs/validation/cab-archive/runs/G-READ-structured-win-913-20261130/pass1.tar.gz" ||
                  path == "docs/validation/cab-archive/runs/G-READ-structured-win-913-20261130/pass2.tar.gz" ||
                  path == "docs/validation/cab-archive/runs/G-EMB-structured-win-913-20261130/seeds.tar.gz" ||
                  path == "docs/validation/cab-archive/runs/G-EMB-structured-win-913-20261130/pass1.tar.gz" ||
                  path == "docs/validation/cab-archive/runs/G-EMB-structured-win-913-20261130/pass2.tar.gz" ||
                  path == "docs/validation/cab-archive/runs/WP-X1-structured-mac-60be-20261130/seeds.tar.gz" ||
                  path == "docs/validation/cab-archive/runs/WP-X1-structured-mac-60be-20261130/structured-osx-arm64.tar.gz" ||
                  path == "docs/validation/cab-archive/runs/WP-X1-legacy-structured-compressed-20261201/windows-pass2-reports.tar.gz" ||
                  path == "docs/validation/cab-archive/runs/WP-X1-legacy-structured-rar5-20261201/mac-reports.tar.gz" ||
                  path == "docs/validation/cab-archive/runs/WP-X1-legacy-structured-rar5-20261201/seeds.tar.gz" ||
                  path == "docs/validation/cab-archive/runs/WP-X1-legacy-structured-rar5-20261201/windows-reports.tar.gz" ||
                  path == "docs/validation/cab-archive/runs/CABR-read-family-469-20261201/osx-arm64-read-5a12-replay.tar.gz" ||
                  path == "docs/validation/cab-archive/runs/CABR-read-family-469-20261201/osx-arm64-reader-1e2-replay.tar.gz" ||
                  path == "docs/validation/cab-archive/runs/CABR-read-family-469-20261201/win-x64-read-5a12-replay.tar.gz" ||
                  path == "docs/validation/cab-archive/runs/CABR-read-family-469-20261201/win-x64-reader-1e2-replay.tar.gz" ||
                  path.StartsWith("docs/validation/cab-archive/runs/WP-E2-host-reader-fuzz-finding-20261130/", StringComparison.Ordinal) &&
                      (path.EndsWith(".bin", StringComparison.Ordinal) || path.EndsWith(".log", StringComparison.Ordinal)) ||
                  // These packets were retained with role-only tar headers and logs.
                  (path is
                      "docs/validation/cab-archive/runs/G-EMB-fuzz-913-20261201/corpus.tar.gz" or
                      "docs/validation/cab-archive/runs/G-EMB-fuzz-913-20261201/macos-replay.tar.gz" or
                      "docs/validation/cab-archive/runs/G-EMB-fuzz-913-20261201/windows-replay.tar.gz" or
                      "docs/validation/cab-archive/runs/WP-S1-structured-mac-20261129/seeds.tar.gz" or
                      "docs/validation/cab-archive/runs/WP-S1-structured-mac-20261129/structured-osx-arm64.tar.gz" or
                      "docs/validation/cab-archive/runs/WP-S1-structured-mac-second-20261129/seeds.tar.gz" or
                      "docs/validation/cab-archive/runs/WP-S1-structured-mac-second-20261129/structured-osx-arm64.tar.gz" or
                      "docs/validation/cab-archive/runs/WP-S1-structured-win-20261129/seeds.tar.gz" or
                      "docs/validation/cab-archive/runs/WP-S1-structured-win-20261129/structured-win-x64.tar.gz" or
                      "docs/validation/cab-archive/runs/WP-S1-trust-replay-20261130/corpus.tar.gz" or
                      "docs/validation/cab-archive/runs/WP-S1-trust-replay-20261130/macos-replay.tar.gz" or
                      "docs/validation/cab-archive/runs/WP-S1-trust-replay-20261130/windows-replay.tar.gz" or
                      "docs/validation/cab-archive/runs/WP-S1-trust-replay-5175-20261130/corpus-5175.tar.gz" or
                      "docs/validation/cab-archive/runs/WP-W9-mszip-fuzz-913-20261130/corpus.tar.gz" or
                      "docs/validation/cab-archive/runs/WP-W9-mszip-fuzz-913-20261130/mac-replay.tar.gz" or
                      "docs/validation/cab-archive/runs/WP-W9-mszip-fuzz-913-20261130/win-replay.tar.gz" or
                      "docs/validation/cab-archive/runs/WP-W9-structured-win-60be-20261201/windows-reports.tar.gz" or
                      "docs/validation/cab-archive/runs/WP-X1-legacy-fuzz-17e-20261130/macos-replay.tar.gz" or
                      "docs/validation/cab-archive/runs/WP-X1-legacy-fuzz-17e-20261130/windows-replay.tar.gz" or
                      "docs/validation/cab-archive/runs/WP-X1-legacy-structured-compressed-20261201/mac-reports.tar.gz" or
                      "docs/validation/cab-archive/runs/WP-X1-legacy-structured-compressed-20261201/seeds.tar.gz" or
                      "docs/validation/cab-archive/runs/WP-X1-legacy-structured-compressed-20261201/windows-pass1-reports.tar.gz" or
                      "docs/validation/cab-archive/runs/WP-X1-legacy-structured-sevenzip-20261201/mac-reports.tar.gz" or
                      "docs/validation/cab-archive/runs/WP-X1-legacy-structured-sevenzip-20261201/seeds.tar.gz" or
                      "docs/validation/cab-archive/runs/WP-X1-legacy-structured-sevenzip-20261201/windows-reports.tar.gz" or
                      "docs/validation/cab-archive/runs/WP-X1-legacy-structured-tar-20261201/mac-reports.tar.gz" or
                      "docs/validation/cab-archive/runs/WP-X1-legacy-structured-tar-20261201/seeds.tar.gz" or
                      "docs/validation/cab-archive/runs/WP-X1-legacy-structured-tar-20261201/windows-reports.tar.gz" or
                      "docs/validation/cab-archive/runs/WP-X1-legacy-structured-zip-20261201/mac-reports.tar.gz" or
                      "docs/validation/cab-archive/runs/WP-X1-legacy-structured-zip-20261201/seeds.tar.gz" or
                      "docs/validation/cab-archive/runs/WP-X1-legacy-structured-zip-20261201/windows-reports.tar.gz" or
                      "docs/validation/cab-archive/runs/WP-X1-structured-win-60be-20261201/structured-win-x64.tar.gz") ||
                  StructuredEvidence8c59.Contains(path) ||
                  // The fifth final candidate's record: its manifest's retained edit check reports and the role-only
                  // replay report packets of its refreshed conditions, read by no build, test or lane.
                  path is "docs/validation/cab-archive/runs/AWQ-final-3480/edit-check-3480-win.txt" or
                      "docs/validation/cab-archive/runs/AWQ-final-3480/edit-check-3480-ubuntu.txt" or
                      "docs/validation/cab-archive/runs/AWQ-final-3480/edit-check-3480-mac.txt" ||
                  path.StartsWith("docs/validation/cab-archive/runs/ROUTE-FINAL-conditions-3480/replays/", StringComparison.Ordinal) &&
                      path.EndsWith(".tar.gz", StringComparison.Ordinal) ||
                  path.StartsWith("docs/validation/cab-archive/runs/WP-L4-determinism-linux-x64-c97/", StringComparison.Ordinal) &&
                      path.EndsWith(".log", StringComparison.Ordinal) ||
                  path.StartsWith("docs/validation/cab-archive/runs/WP-L5-determinism-105/", StringComparison.Ordinal) &&
                      (path.EndsWith(".log", StringComparison.Ordinal) || path.EndsWith(".sh", StringComparison.Ordinal))));

    // Candidate 8c59's structured-mutation lane evidence, retained role-only (each group's lanes repacked with machine.txt
    // made roles; three Windows groups needed a second pass beside the Linux guest's campaign): validation evidence, not
    // a build, test or lane input.
    private static readonly HashSet<string> StructuredEvidence8c59 = new(StringComparer.Ordinal)
    {
        "docs/validation/cab-archive/runs/WP-X1-structured-win-x64-8c59/cab-read-evidence.tar.gz",
        "docs/validation/cab-archive/runs/WP-X1-structured-win-x64-8c59/cab-embedded-evidence.tar.gz",
        "docs/validation/cab-archive/runs/WP-X1-structured-win-x64-8c59/cab-trust-evidence.tar.gz",
        "docs/validation/cab-archive/runs/WP-X1-structured-win-x64-8c59/zip-evidence.tar.gz",
        "docs/validation/cab-archive/runs/WP-X1-structured-win-x64-8c59/cab-write-evidence.tar.gz",
        "docs/validation/cab-archive/runs/WP-X1-structured-win-x64-8c59/shared-evidence.tar.gz",
        "docs/validation/cab-archive/runs/WP-X1-structured-win-x64-8c59/tar-evidence.tar.gz",
        "docs/validation/cab-archive/runs/WP-X1-structured-win-x64-8c59/compressed-evidence.tar.gz",
        "docs/validation/cab-archive/runs/WP-X1-structured-win-x64-8c59/sevenzip-evidence.tar.gz",
        "docs/validation/cab-archive/runs/WP-X1-structured-win-x64-8c59/rar5-evidence.tar.gz",
        "docs/validation/cab-archive/runs/WP-X1-structured-win-x64-8c59/cab-read-pass2-evidence.tar.gz",
        "docs/validation/cab-archive/runs/WP-X1-structured-win-x64-8c59/shared-pass2-evidence.tar.gz",
        "docs/validation/cab-archive/runs/WP-X1-structured-win-x64-8c59/zip-pass2-evidence.tar.gz",
        "docs/validation/cab-archive/runs/WP-X1-structured-osx-arm64-8c59/cab-read-evidence.tar.gz",
        "docs/validation/cab-archive/runs/WP-X1-structured-osx-arm64-8c59/cab-embedded-evidence.tar.gz",
        "docs/validation/cab-archive/runs/WP-X1-structured-osx-arm64-8c59/cab-trust-evidence.tar.gz",
        "docs/validation/cab-archive/runs/WP-X1-structured-osx-arm64-8c59/zip-evidence.tar.gz",
        "docs/validation/cab-archive/runs/WP-X1-structured-osx-arm64-8c59/cab-write-evidence.tar.gz",
        "docs/validation/cab-archive/runs/WP-X1-structured-osx-arm64-8c59/shared-evidence.tar.gz",
        "docs/validation/cab-archive/runs/WP-X1-structured-osx-arm64-8c59/tar-evidence.tar.gz",
        "docs/validation/cab-archive/runs/WP-X1-structured-osx-arm64-8c59/compressed-evidence.tar.gz",
        "docs/validation/cab-archive/runs/WP-X1-structured-osx-arm64-8c59/sevenzip-evidence.tar.gz",
        "docs/validation/cab-archive/runs/WP-X1-structured-osx-arm64-8c59/rar5-evidence.tar.gz",
    };

    private static bool EquivalentInteropInputChange(string path) =>
        // CabInterop links Core and Archives, not App or App.Tests. These are
        // the two App-only native-route tests added after matrix W's writer run.
        path is "tests/FileCat.App.Tests/ArchiveCreationWorkflowTests.Linux.cs" or
            "tests/FileCat.App.Tests/ArchiveCreationWorkflowTests.cs" ||
        LinkedTabRefreshChange(path);

    private static bool LinkedTabRefreshChange(string path) =>
        // After candidate 2769: the App's off-thread comparison of tabs shown through a link, its test and the test helper
        // that waits for it, and a new Core test class. CabInterop and the fuzz harness compile neither App nor that class
        // (they compile named fixture helpers of Core.Tests only).
        path is "src/FileCat.App/ViewModels/MainViewModel.Operations.cs" or
            "tests/FileCat.App.Tests/ArchiveLinkedTabRefreshTests.cs" or
            "tests/FileCat.App.Tests/CabRecordingBackend.cs" or
            "tests/FileCat.Core.Tests/ArchiveLocalPathTests.cs";

    private static bool EquivalentFuzzInputChange(string path) =>
        // The fuzz harness links Core, Archives and SharpCompress and compiles
        // fixture helpers from Core.Tests. None of these App-only paths enters
        // that build, its corpus or the product assemblies under test.
        path is "docs/CAPABILITIES.md" or
            "src/FileCat.App/Program.cs" or
            "src/FileCat.App/Controls/FileListControl.RightDrag.cs" or
            "src/FileCat.App/Controls/FileListControl.cs" or
            "src/FileCat.App/Services/GitStatusReader.cs" or
            "tests/FileCat.App.Tests/ArchiveCreationWorkflowTests.Linux.cs" or
            "tests/FileCat.App.Tests/ArchiveCreationWorkflowTests.cs" or
            "tests/FileCat.App.Tests/GitBadgeUiTests.cs" or
            "tests/FileCat.App.Tests/GitStatusTests.cs" or
            "tests/FileCat.App.Tests/FileListSelectionTests.cs" or
            "tests/FileCat.App.Tests/LinuxUiFontTests.cs" or
            "tests/FileCat.App.Tests/GitWorktreeTreeTests.cs" ||
        // After candidate 8c59: the main merge's Disk Usage history navigation (App and its rendering tests) and the
        // Linux package builder's publish modes with their test, then WP-X4's README line and route tests. The fuzz
        // harness is built by its own project, never by a package builder, and compiles no App, App.Tests,
        // Rendering.Tests or route test.
        path is "README.md" or
            "eng/package-linux.sh" or
            "eng/validation/test_package_linux_publish_modes.py" or
            "src/FileCat.App/Views/DiskSpaceWindow.cs" or
            "src/FileCat.App/Views/DiskSpaceWindow.Indexed.cs" or
            "tests/FileCat.Rendering.Tests/AnalysisRenderingTests.Indexed.cs" or
            "tests/FileCat.Rendering.Tests/AnalysisRenderingTests.Navigation.cs" or
            "tests/FileCat.App.Tests/ArchiveProductionCompositionTests.cs" or
            "tests/FileCat.Core.Tests/ArchiveWriteRoutesTests.cs" ||
        // After 3cf3: the test classes of the review's fixes, none of them one of the fixture helpers the harness compiles.
        path is "tests/FileCat.Core.Tests/ArchiveWorkerSessionDiagnosticsTests.cs" or
            "tests/FileCat.Core.Tests/MacArchiveProcessTests.cs" or
            "tests/FileCat.Core.Tests/ArchiveDiscoveryWarningTests.cs" ||
        // After the second final candidate: the real-worker UI tests' waits (App tests, which the harness never compiles).
        path is "tests/FileCat.App.Tests/ArchiveZipWorkerNativeUiTests.cs" or
            "tests/FileCat.App.Tests/ArchiveStandaloneUiTests.cs" or
            "tests/FileCat.App.Tests/ArchiveEditNativeUiTests.cs" or
            "tests/FileCat.App.Tests/ArchiveMemberNativeUiTests.cs" ||
        // After the fourth final candidate: the multipart RAR tests make their change-time changes two clock ticks after
        // the volume was written, as the Windows Sandbox lane WP-R4 needs (a Core test class the harness does not compile).
        path == "tests/FileCat.Core.Tests/ArchiveMultipartRarTests.cs" ||
        // After the fifth final candidate: the rest of main's merge 7728dc45b, FileCat.Remote's FTP profile that allows
        // that copy with its tests, and the viewer's image copy with its rendering test. The harness references Core,
        // Archives and SharpCompress alone and compiles no App, Remote, Remote.Tests or Rendering.Tests file.
        path is "src/FileCat.App/Views/ViewerWindow.cs" or
            "src/FileCat.Remote/Sftp/SftpProvider.cs" or
            "tests/FileCat.Remote.Tests/FtpIntegrationTests.cs" or
            "tests/FileCat.Remote.Tests/FtpJobTests.cs" or
            "tests/FileCat.Rendering.Tests/PictureClipboardTests.cs" ||
        LinkedTabRefreshChange(path);

    private static string[] ExpectedCases(string role, string rid, bool final)
    {
        string[] package = rid switch
        {
            "win-x64" => ["package-portable", "package-installed"],
            "linux-x64" => ["package-deb", "package-appimage-refusal"],
            "osx-arm64" => ["package-app", "package-launcher"],
            _ => throw new ArgumentException("Unknown CAB RID: " + rid),
        };
        return role == "r2"
            ? ["xunit-full", "native-ten-formats", "fuzz-shared", "fuzz-affected", .. package]
            : ["xunit-full", "xunit-scale", "xunit-budgets", "native-jobs", "interop-write",
               "interop-cross", final ? "production-composition" : "qualification-composition", .. package];
    }

    // A final bundle's receipts are checked with the route's payload (PayloadIdentities); a pre-list bundle's have none.
    private static void CheckReceipt(CabRoute route, string caseId, string commit, string tree,
        JsonObject inventory, string inventorySha, JsonObject receipt, string path, JsonArray packages, PayloadIdentity? payload)
    {
        if (caseId.StartsWith("xunit-", StringComparison.Ordinal))
        {
            string lane = caseId switch
            {
                "xunit-full" => "WP-W10-suites",
                "xunit-scale" => "WP-W10-scale",
                "xunit-budgets" => "WP-W10-budgets",
                _ => throw new ArgumentException("Unknown xUnit route case: " + caseId),
            };
            CheckXunit(receipt, route.Rid, commit, tree, inventory, inventorySha, lane);
            return;
        }
        if (caseId == "interop-write")
        {
            Require(Value(receipt, "schema") == "filecat-cab-interop/1" &&
                    Value(receipt, "mode") == "write" && Value(receipt, "machine") == route.Machine &&
                    Value(receipt, "sourceMachine") == route.Machine && Value(receipt, "commit") == commit,
                "The route's interop write report is from another source.");
            JsonArray cabinets = Array(receipt, "cabinets");
            Require(cabinets.Count == 43 && cabinets.Select(row => Value(Object(row, "cabinet"), "file"))
                    .Distinct(StringComparer.Ordinal).Count() == 43 &&
                    cabinets.All(row => InteropCabinetPassed(Object(row, "cabinet"), route.Machine)),
                "The route's interop write report lacks passing matrix W cabinets.");
            return;
        }
        if (caseId == "interop-cross")
        {
            Require(Value(receipt, "schema") == "filecat-cab-interop-comparison/1" &&
                    Value(receipt, "commit") == commit && Value(receipt, "result") == "passed" &&
                    Number(receipt, "cabinetsPerMachine") == 43 &&
                    Number(receipt, "crossExtractCabinetsPerMachine") == 41 &&
                    Array(receipt, "rows").Count == 129 && Array(receipt, "reports").Count == 5,
                "The route's matrix W comparison is incomplete.");
            var observed = new HashSet<(string Mode, string Machine, string SourceMachine)>();
            var reports = new Dictionary<(string Mode, string Machine, string SourceMachine), JsonObject>();
            foreach (JsonNode? row in Array(receipt, "reports"))
            {
                JsonObject linked = Object(row, "matrix source report");
                string leaf = Value(linked, "file");
                Require(Path.GetFileName(leaf) == leaf && leaf is not ("." or ".."),
                    "A matrix W source report is outside its packet.");
                string linkedPath = Path.Combine(Path.GetDirectoryName(path)!, leaf);
                Require(File.Exists(linkedPath) && Value(linked, "sha256") == Hash(linkedPath),
                    "A matrix W source report is missing or changed.");
                JsonObject report = ReadObject(linkedPath);
                string mode = Value(report, "mode"), machine = Value(report, "machine");
                string sourceMachine = Value(report, "sourceMachine");
                Require(Value(report, "schema") == "filecat-cab-interop/1" &&
                        Value(report, "commit") == commit &&
                        observed.Add((mode, machine, sourceMachine)),
                    "A matrix W source report has wrong identity or is duplicated.");
                reports[(mode, machine, sourceMachine)] = report;
                JsonArray cabinets = Array(report, "cabinets");
                Require(cabinets.Count == (mode == "write" ? 43 : 41) &&
                        cabinets.All(item => InteropCabinetPassed(Object(item, "matrix cabinet"), machine)),
                    "A matrix W source report has incomplete extraction cells.");
            }
            string[] writers = ["windows-test", "linux-test", "macos-test"];
            Require(writers.All(machine => observed.Contains(("write", machine, machine))) &&
                    observed.Contains(("extract", "windows-test", "linux-test")) &&
                    observed.Contains(("extract", "windows-test", "macos-test")) &&
                    observed.Count == 5,
                "The matrix W comparison does not bind three writers and two Windows cross-extractions.");
            CheckMatrixComparison(receipt, reports);
            return;
        }
        Require(Value(receipt, "schema") == "filecat-cab-evidence/1" &&
                Value(receipt, "caseId") == caseId && Value(receipt, "rid") == route.Rid &&
                Value(receipt, "testedCommit") == commit && Value(receipt, "result") == "passed",
            "The route's " + caseId + " receipt has wrong identity or result.");
        if (caseId == "native-ten-formats")
        {
            string[] formats = ["Zip", "Tar", "TarGzip", "TarBzip2", "TarZstd", "SevenZip",
                "Gzip", "Bzip2", "Zstd", "Rar5"];
            JsonArray rows = Array(receipt, "formats");
            Require(rows.Count == formats.Length &&
                    rows.Select(row => Value(Object(row, "format"), "format")).SequenceEqual(formats) &&
                    rows.All(row => Value(Object(row, "format"), "result") == "passed"),
                "The native regression receipt does not cover the ten formats.");
        }
        else if (caseId == "native-jobs")
        {
            string[] operations = ["Pack", "Add", "Delete", "Test"];
            JsonArray rows = Array(receipt, "operations");
            Require(rows.Count == operations.Length &&
                    rows.Select(row => Value(Object(row, "operation"), "operation")).SequenceEqual(operations) &&
                    rows.All(row => Value(Object(row, "operation"), "result") == "passed"),
                "The CAB native job receipt does not cover Pack/Add/Delete/Test.");
        }
        else if (caseId.StartsWith("fuzz-", StringComparison.Ordinal))
        {
            if (caseId == "fuzz-shared")
            {
                CheckFuzzFamily(receipt, "shared",
                    ["worker-frames", "stream-faults", "repeated-cancel", "publication-races",
                     "journal-state", "journal-record", "session-record", "capture-record",
                     "save-copy-intent", "save-copy-receipt", "manifest-member"]);
                JsonObject reach = Object(receipt["reach"], "shared fuzz reach");
                Require(reach.Count == 2 && new[] { "record-kind-9", "input-schema-4-attributes" }
                        .All(key => Number(reach, key) >= 1000),
                    "The shared fuzz reach counters are below their floors.");
            }
            else
            {
                var families = new (string Name, string[] Targets)[]
                {
                    ("tar", ["tar-strict", "member-keys", "create-inputs", "update-changes", "verify-output"]),
                    ("compressed-streams", ["gzip-strict", "bzip2-strict", "zstd-strict", "standalone-streams"]),
                    ("sevenzip", ["sevenzip-strict", "sevenzip-password", "sevenzip-writer"]),
                    ("rar5", ["rar5-strict", "rar5-password", "rar5-writer"]),
                    ("zip", ["zip-archives"]),
                };
                JsonArray rows = Array(receipt, "families");
                Require(rows.Count == families.Length, "The legacy fuzz receipt lacks a family.");
                for (int index = 0; index < families.Length; index++)
                    CheckFuzzFamily(Object(rows[index], "legacy fuzz family"), families[index].Name,
                        families[index].Targets);
            }
        }
        else if (caseId == "qualification-composition")
        {
            Require(Value(receipt, "mode") == "qualification" && Value(receipt, "cabBackend") == "present" &&
                    Value(receipt, "productionCabRoute") == "unlisted",
                "The CAB pre-list composition is not isolated from production routes.");
        }
        else if (caseId == "production-composition")
        {
            // The packaged application's ordinary startup, not a qualification host, registers the listed CAB route.
            Require(Value(receipt, "mode") == "production" && Value(receipt, "cabBackend") == "present" &&
                    Value(receipt, "productionCabRoute") == "listed",
                "The production composition does not register the listed CAB route.");
        }
        else if (caseId.StartsWith("package-", StringComparison.Ordinal))
        {
            string expected = caseId == "package-appimage-refusal" ? "refused" : "passed";
            string packageKind = caseId switch
            {
                "package-launcher" => "app",
                "package-appimage-refusal" => "appimage",
                _ => caseId["package-".Length..],
            };
            Require(Value(receipt, "routeOutcome") == expected &&
                    Value(receipt, "packageKind") == packageKind &&
                    Hex(Value(receipt, "workerSha256")),
                "The package lane has the wrong outcome or worker.");
            string packageHash = Value(receipt, "packageSha256");
            Require(packages.Any(row => Value(Object(row, "manifest package"), "rid") == route.Rid &&
                    Value(Object(row, "manifest package"), "kind") == Value(receipt, "packageKind") &&
                    Value(Object(row, "manifest package"), "sha256") == packageHash),
                "The package lane does not name a package in the manifest.");
            JsonObject extracted = Object(receipt["extractionInventory"], "package extraction inventory");
            Require(Value(extracted, "packageSha256") == packageHash &&
                    Value(extracted, "workerSha256") == Value(receipt, "workerSha256") &&
                    Value(extracted, "verification") == "passed" &&
                    !string.IsNullOrWhiteSpace(Value(extracted, "workerPath")) &&
                    Path.GetFileName(Value(extracted, "workerFile")) == Value(extracted, "workerFile"),
                "The package worker is not bound to a verified extraction inventory.");
            Require(Value(extracted, "appAssemblySha256") == Value(receipt, "appAssemblySha256") &&
                    !string.IsNullOrWhiteSpace(Value(extracted, "appAssemblyPath")) &&
                    Path.GetFileName(Value(extracted, "appAssemblyFile")) == Value(extracted, "appAssemblyFile"),
                "The package's application assembly is not bound to its verified extraction inventory.");
            // The package names its own digest, which the operator supplied, so the lane is the release's own only if what
            // it ran is the payload's. The worker alone cannot say so on Linux and macOS: the .NET apphost and the C
            // launcher are the same bytes in every candidate. The application assembly names its commit in its
            // informational version, so its bytes are this candidate's. No packaging step changes either after the
            // payload: Windows signs the published folder before packaging it, the Linux packages carry the published
            // FileCat and FileCat.dll as they are (the .deb's second publish changes only FileCat.runtimeconfig.json), and
            // the macOS payload is the signed bundle's Contents/MacOS, whose launcher is the one packaging re-signed.
            if (payload is not null)
            {
                Require(Value(receipt, "workerSha256") == payload.WorkerSha256,
                    $"The package lane ran another worker than the {route.Rid} payload's {route.Worker}: " +
                    $"{Value(receipt, "workerSha256")}, not {payload.WorkerSha256}.");
                Require(Value(receipt, "appAssemblySha256") == payload.AppSha256,
                    $"The package lane ran another FileCat.dll than the {route.Rid} payload's: " +
                    $"{Value(receipt, "appAssemblySha256")}, not {payload.AppSha256}.");
            }
        }
        JsonArray sources = Array(receipt, "sources");
        var sourceNames = new HashSet<string>(StringComparer.Ordinal);
        Require(sources.Count > 0, "The " + caseId + " receipt has no source evidence.");
        foreach (JsonNode? row in sources)
        {
            JsonObject source = Object(row, "source");
            string leaf = Value(source, "file");
            Require(Path.GetFileName(leaf) == leaf && leaf is not ("." or "..") &&
                    sourceNames.Add(leaf), "The " + caseId + " receipt has an unsafe or duplicate source.");
            string sourcePath = Path.Combine(Path.GetDirectoryName(path)!, leaf);
            FileInfo file = new(sourcePath);
            Require(file.Exists && !file.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
                    Value(source, "sha256") == Hash(sourcePath),
                "The " + caseId + " source is missing or changed: " + leaf);
        }
        if (caseId.StartsWith("package-", StringComparison.Ordinal))
        {
            JsonObject extracted = Object(receipt["extractionInventory"], "package extraction inventory");
            Require(sources.Any(row => Value(Object(row, "package source"), "sha256") == Value(receipt, "packageSha256")) &&
                    sources.Any(row => Value(Object(row, "worker source"), "file") == Value(extracted, "workerFile") &&
                        Value(Object(row, "worker source"), "sha256") == Value(receipt, "workerSha256")),
                "The package and extracted worker bytes are not retained as checked sources.");
            Require(sources.Any(row => Value(Object(row, "application assembly source"), "file") ==
                        Value(extracted, "appAssemblyFile") &&
                    Value(Object(row, "application assembly source"), "sha256") == Value(receipt, "appAssemblySha256")),
                "The package's extracted application assembly is not retained as a checked source.");
        }
        if (caseId == "production-composition")
            CheckCompositionProbe(route, commit, receipt, path, sources,
                payload ?? throw new ArgumentException("The production composition has no payload to be bound to."));
    }

    // The production composition stands on the report of eng/validation/cab-archive/CabCompositionProbe, one of the receipt's
    // checked sources, which the receipt names (probeReport). The probe ran this route's runtime on the candidate and
    // composed CAB in ordinary startup, and it loaded the payload's own FileCat.dll and named its worker: the receipt's three
    // words are otherwise its own claims, and a probe of another build that lists CAB could be filed under this candidate.
    // The probe itself refuses an application whose informational version names another commit than the one it reports.
    private static void CheckCompositionProbe(CabRoute route, string commit, JsonObject receipt, string path, JsonArray sources,
        PayloadIdentity payload)
    {
        string leaf = Value(receipt, "probeReport");
        Require(sources.Any(row => Value(Object(row, "source"), "file") == leaf),
            "The production composition's probe report is not one of its checked sources: " + leaf);
        JsonObject probe = ReadObject(Path.Combine(Path.GetDirectoryName(path)!, leaf));
        Require(Value(probe, "schema") == "filecat-cab-composition-probe/1" && Value(probe, "rid") == route.Rid &&
                Value(probe, "testedCommit") == commit && Value(probe, "result") == "passed" &&
                Array(probe, "productionFormats").Any(format => format is JsonValue value &&
                    value.TryGetValue<string>(out string? name) && name == "Cab"),
            "The production composition's probe report is not a passing probe of this route's candidate that composes CAB.");
        Require(Value(probe, "appAssemblySha256") == payload.AppSha256,
            $"The production composition's probe loaded another FileCat.dll than the {route.Rid} payload's: " +
            $"{Value(probe, "appAssemblySha256")}, not {payload.AppSha256}.");
        Require(Value(probe, "workerSha256") == payload.WorkerSha256,
            $"The production composition's probe named another worker than the {route.Rid} payload's {route.Worker}: " +
            $"{Value(probe, "workerSha256")}, not {payload.WorkerSha256}.");
    }

    private static void CheckFuzzFamily(JsonObject family, string name, string[] targets)
    {
        Require(Value(family, "family") == name &&
                Number(family, "floorCpuSeconds") >= 24 * 3600 &&
                Number(family, "cpuSeconds") >= Number(family, "floorCpuSeconds"),
            "The " + name + " fuzz family is below its 24 CPU-hour floor.");
        JsonArray rows = Array(family, "targets");
        JsonObject[] measured = rows.Select(row => Object(row, "fuzz target")).ToArray();
        Require(rows.Count == targets.Length &&
                measured.Select(row => Value(row, "target")).SequenceEqual(targets) &&
                measured.All(row => Number(row, "cpuSeconds") >= 2 * 3600),
            "The " + name + " fuzz family lacks a target's two CPU-hour floor.");
        Require(Number(family, "cpuSeconds") == measured.Sum(row => Number(row, "cpuSeconds")),
            "The " + name + " fuzz family CPU total disagrees with its targets.");
    }

    private static bool InteropCabinetPassed(JsonObject cabinet, string machine)
    {
        if (Value(cabinet, "result") != "passed" || !Hex(Value(cabinet, "sha256")))
            return false;
        JsonArray cells = Array(cabinet, "extractions");
        string[] expected = ["expand", "extrac32", "explorer", "bsdtar", "7z"];
        if (cells.Count != expected.Length ||
            !cells.Select(row => Value(Object(row, "extractor"), "tool")).SequenceEqual(expected))
            return false;
        bool largest = Value(cabinet, "id") == "W-18";
        string[] required = largest && machine != "windows-test" ? [] :
            machine == "windows-test" ? expected : ["bsdtar"];
        return cells.All(row =>
        {
            JsonObject cell = Object(row, "extractor");
            string tool = Value(cell, "tool");
            if (required.Contains(tool, StringComparer.Ordinal))
                return cell["present"]?.GetValue<bool>() == true &&
                    cell["applicable"]?.GetValue<bool>() == true &&
                    Value(cell, "result") is "passed" or "expected difference";
            return cell["present"]?.GetValue<bool>() != true ||
                Value(cell, "result") is "passed" or "expected difference" or "not applicable";
        });
    }

    private static void CheckMatrixComparison(JsonObject comparison,
        Dictionary<(string Mode, string Machine, string SourceMachine), JsonObject> reports)
    {
        static Dictionary<string, JsonObject> Cabinets(JsonObject report)
        {
            var rows = Array(report, "cabinets").Select(row => Object(row, "matrix cabinet")).ToArray();
            Require(rows.Select(row => Value(row, "file")).Distinct(StringComparer.Ordinal).Count() == rows.Length,
                "A matrix W report repeats a cabinet.");
            return rows.ToDictionary(row => Value(row, "file"), StringComparer.Ordinal);
        }
        var windows = Cabinets(reports[("write", "windows-test", "windows-test")]);
        var writes = new Dictionary<string, Dictionary<string, JsonObject>>(StringComparer.Ordinal)
        {
            ["windows-test"] = windows,
            ["linux-test"] = Cabinets(reports[("write", "linux-test", "linux-test")]),
            ["macos-test"] = Cabinets(reports[("write", "macos-test", "macos-test")]),
        };
        foreach (var (machine, cabinets) in writes)
            Require(cabinets.Count == 43 && cabinets.Keys.ToHashSet(StringComparer.Ordinal)
                    .SetEquals(windows.Keys), machine + " has a different matrix W cabinet set.");
        foreach (string source in new[] { "linux-test", "macos-test" })
        {
            var extracted = Cabinets(reports[("extract", "windows-test", source)]);
            Require(extracted.Count == 41 &&
                    extracted.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(windows.Keys.Where(file =>
                        !file.StartsWith("W-18-", StringComparison.Ordinal))),
                source + " has a different Windows cross-extraction set.");
            foreach (var (file, cabinet) in extracted)
                Require(SameCabinet(cabinet, writes[source][file]),
                    source + "/" + file + " was not cross-extracted from the writer's bytes.");
        }
        var expectedRows = new HashSet<(string Machine, string File, string Digest, string Comparison)>();
        foreach (var (machine, cabinets) in writes)
        {
            foreach (var (file, cabinet) in cabinets)
            {
                string comparisonKind;
                if (file == "W-07-attributes.cab")
                    comparisonKind = "platform-specific";
                else if (file.StartsWith("W-02-", StringComparison.Ordinal) ||
                         file is "W-08-add-mszip.cab" or "W-10-delete-file.cab")
                {
                    Require(Value(cabinet, "tablesSha256") == Value(windows[file], "tablesSha256") &&
                            SameMembers(cabinet["members"], windows[file]["members"]),
                        machine + "/" + file + " differs from the Windows MSZIP tables or members.");
                    comparisonKind = "tables-and-members";
                }
                else
                {
                    Require(SameCabinet(cabinet, windows[file]),
                        machine + "/" + file + " differs from the Windows deterministic cabinet.");
                    comparisonKind = "identical-bytes";
                }
                expectedRows.Add((machine, file, Value(cabinet, "sha256"), comparisonKind));
            }
        }
        var actualRows = Array(comparison, "rows").Select(row =>
        {
            JsonObject item = Object(row, "matrix comparison row");
            return (Value(item, "sourceMachine"), Value(item, "file"), Value(item, "sha256"),
                Value(item, "comparison"));
        }).ToArray();
        Require(actualRows.Length == expectedRows.Count && actualRows.ToHashSet().SetEquals(expectedRows),
            "The matrix W comparison rows do not match their five source reports.");
    }

    private static bool SameCabinet(JsonObject left, JsonObject right) =>
        Value(left, "sha256") == Value(right, "sha256") &&
        Number(left, "bytes") == Number(right, "bytes") &&
        SameMembers(left["members"], right["members"]);

    /// <summary>The same member records, whatever order a report lists them in: a writer's report keeps its plan's
    /// order and the Windows cross extraction lists the files it found by ordinal name, as the matrix's own comparison
    /// (CabInterop's MembersEqual) does. The order inside a cabinet is bound by its SHA-256. Names must be unique in
    /// both lists, so sorting cannot pair a repeated record with a missing one.</summary>
    private static bool SameMembers(JsonNode? left, JsonNode? right)
    {
        static JsonObject[]? ByName(JsonNode? node)
        {
            if (node is not JsonArray array ||
                array.Any(row => row is not JsonObject item ||
                    item["name"]?.GetValueKind() != JsonValueKind.String))
                return null;
            JsonObject[] rows = array.Select(row => (JsonObject)row!).ToArray();
            string[] names = rows.Select(row => row["name"]!.GetValue<string>()).ToArray();
            return names.Distinct(StringComparer.Ordinal).Count() == names.Length
                ? rows.OrderBy(row => row["name"]!.GetValue<string>(), StringComparer.Ordinal).ToArray()
                : null;
        }
        JsonObject[]? first = ByName(left), second = ByName(right);
        return first is not null && second is not null && first.Length == second.Length &&
            first.Zip(second).All(pair => JsonNode.DeepEquals(pair.First, pair.Second));
    }

    private static void CheckXunit(JsonObject receipt, string rid, string commit, string tree,
        JsonObject inventory, string inventorySha, string lane)
    {
        Require(Value(receipt, "schema") == "filecat-cab-test-run/1" &&
                Value(receipt, "lane") == lane && Value(receipt, "rid") == rid &&
                Value(receipt, "testedCommit") == commit && Value(receipt, "testedTree") == tree &&
                Value(receipt, "inventorySha256") == inventorySha &&
                Hex(Value(receipt, "sourcePacketSha256")),
            lane + " is not a receipt from this candidate, RID and inventory.");
        JsonArray suites = Array(receipt, "suites");
        JsonArray selection = Array(Object(inventory["lanes"], "inventory lanes"), lane);
        var expected = selection.Where(row =>
        {
            JsonObject item = Object(row, "lane selection");
            return item["rids"] is null || Array(item, "rids").Any(value => value?.GetValue<string>() == rid);
        }).Select(row =>
        {
            JsonObject item = Object(row, "lane selection");
            return (Project: Value(item, "project"), Selection: Value(item, "selection"));
        }).ToHashSet();
        var seen = new HashSet<(string Project, string Selection)>();
        var cases = Array(inventory, "cases").Select(row => Object(row, "inventory case")).ToArray();
        foreach (JsonNode? node in suites)
        {
            JsonObject suite = Object(node, "xUnit suite");
            var key = (Project: Value(suite, "project"), Selection: Value(suite, "selection"));
            Require(expected.Contains(key) && seen.Add(key) && Number(suite, "exitCode") == 0 &&
                    Number(suite, "failed") == 0 && Number(suite, "passed") > 0 &&
                    Number(suite, "total") == Number(suite, "passed") + Number(suite, "skipped") &&
                    Number(suite, "total") >= Array(suite, "cases").Count &&
                    Hex(Value(suite, "assemblySha256")) && Hex(Value(suite, "trxSha256")),
                lane + " has a focused, failed, or duplicate suite.");
            var expectedCases = cases.Where(item => Value(item, "project") == key.Project &&
                Array(item, "rids").Any(value => value?.GetValue<string>() == rid) &&
                (lane == "WP-W10-suites" ? Value(item, "kind") == "ordinary" :
                 Array(item, "qualifyingLanes").Any(value => value?.GetValue<string>() == lane)))
                .Select(item => Value(item, "id")).ToHashSet(StringComparer.Ordinal);
            var actual = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonNode? row in Array(suite, "cases"))
            {
                JsonObject found = Object(row, "xUnit case");
                string id = Value(found, "caseId");
                Require(cases.Any(item => Value(item, "id") == id && Value(item, "project") == key.Project) &&
                        actual.Add(id), lane + " has an unknown or duplicate case.");
                if (expectedCases.Contains(id))
                    Require(Value(found, "outcome") == "Passed", lane + " skipped or failed " + id + ".");
            }
            Require(expectedCases.IsSubsetOf(actual), lane + " is missing required case results.");
        }
        Require(seen.SetEquals(expected), lane + " is missing a full project suite.");
    }

    private static JsonObject ReadObject(string path)
    {
        try { return JsonNode.Parse(File.ReadAllBytes(path))?.AsObject() ?? throw new ArgumentException("Empty JSON: " + path); }
        catch (JsonException ex) { throw new ArgumentException("Invalid evidence JSON: " + path, ex); }
    }

    private static JsonObject Object(JsonNode? node, string name) =>
        node as JsonObject ?? throw new ArgumentException("Missing or invalid " + name + ".");

    private static JsonArray Array(JsonObject node, string name) =>
        node[name] as JsonArray ?? throw new ArgumentException("Missing or invalid " + name + ".");

    private static string Value(JsonObject node, string name) =>
        node[name] is JsonValue value && value.TryGetValue<string>(out string? text) && text is not null
            ? text : throw new ArgumentException("Missing or invalid " + name + ".");

    private static long Number(JsonObject node, string name) =>
        node[name] is JsonValue value && value.TryGetValue<long>(out long number)
            ? number : throw new ArgumentException("Missing or invalid " + name + ".");

    private static bool Hex(string value) =>
        value.Length == 64 && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new ArgumentException(message);
    }
}
