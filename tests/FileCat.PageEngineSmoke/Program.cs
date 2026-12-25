using System.Diagnostics;
using FileCat.App.Controls;
using FileCat.Core.Content;
using FileCat.Core.Localization;
using FileCat.Core.Resources;

// The page engine against a test page: its title (a script would change it), the file beside it served, the file
// outside its folder refused, and the web never asked. Exits 0 when all held.
if (!OperatingSystem.IsMacOS())
{
    Console.WriteLine("WKWebView is macOS's; nothing to do here.");
    return 0;
}
if (MacPageEngine.Unavailable is { } why)
{
    Console.WriteLine("FAIL: " + why);
    return 1;
}
string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "filecat-page-smoke", Guid.NewGuid().ToString("N"))).FullName;
try
{
    const string png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";
    string site = Directory.CreateDirectory(Path.Combine(root, "site")).FullName;
    File.WriteAllBytes(Path.Combine(root, "outside.png"), Convert.FromBase64String(png));
    File.WriteAllBytes(Path.Combine(site, "pic.png"), Convert.FromBase64String(png));
    File.WriteAllText(Path.Combine(site, "index.html"), """
        <!doctype html><html><head><meta charset="utf-8"><title>FileCat test page</title></head>
        <body><h1>Drawn by WKWebView</h1>
        <img src="pic.png"><img src="../outside.png"><img src="https://example.com/remote.png">
        <script>document.title = 'SCRIPT RAN';</script>
        </body></html>
        """);
    MacPageEngine.StartApplication();
    var engine = MacPageEngine.Create(Path.Combine(root, "data"), out LocalizedText? unavailable);
    if (engine is null)
    {
        Console.WriteLine("FAIL: " + unavailable);
        return 1;
    }
    engine.ShowInWindow();
    bool? loaded = null;
    LocalizedText? reason = null;
    engine.Loaded += (ok, why) => (loaded, reason) = (ok, why);
    engine.Show(new HtmlPage(new FileContentSource(Path.Combine(site, "index.html")), "index.html"));
    var clock = Stopwatch.StartNew();
    while (loaded is null && clock.Elapsed < TimeSpan.FromSeconds(60)) MacPageEngine.RunLoop(TimeSpan.FromMilliseconds(100));
    // The refused request and the title can both come after the navigation finished (the title is observed).
    var settle = Stopwatch.StartNew();
    while ((engine.BlockedCount < 1 || string.IsNullOrEmpty(engine.Title)) && settle.Elapsed < TimeSpan.FromSeconds(10)) MacPageEngine.RunLoop(TimeSpan.FromMilliseconds(100));
    Console.WriteLine($"loaded: {loaded} ({reason}); title: {engine.Title}; refused: {engine.BlockedCount}");
    bool passed = loaded == true && engine.Title == "FileCat test page" && engine.BlockedCount >= 1;
    string scrollFile = Path.Combine(site, "scroll.html");
    File.WriteAllText(scrollFile, "<html><title>Long safe page</title><body onload=\"document.title='SCRIPT RAN'\">" +
        "<script>document.title='SCRIPT RAN'</script><div style='height:6000px'>Long page</div></body></html>");
    loaded = null;
    engine.Show(new HtmlPage(new FileContentSource(scrollFile), "scroll.html"));
    clock.Restart();
    while ((loaded is null || engine.Title != "Long safe page") && clock.Elapsed < TimeSpan.FromSeconds(30))
        MacPageEngine.RunLoop(TimeSpan.FromMilliseconds(50));
    var restore = engine.RestoreScrollPositionAsync((0, 1200), CancellationToken.None);
    clock.Restart();
    while (!restore.IsCompleted && clock.Elapsed < TimeSpan.FromSeconds(10)) MacPageEngine.RunLoop(TimeSpan.FromMilliseconds(50));
    var capture = engine.CaptureScrollPositionAsync(CancellationToken.None);
    clock.Restart();
    while (!capture.IsCompleted && clock.Elapsed < TimeSpan.FromSeconds(10)) MacPageEngine.RunLoop(TimeSpan.FromMilliseconds(50));
    var before = capture.IsCompletedSuccessfully ? await capture : null;
    Console.WriteLine($"page position: restored {restore.IsCompletedSuccessfully && restore.Result}, captured {before}");
    passed &= loaded == true && engine.Title == "Long safe page" &&
        restore.IsCompletedSuccessfully && restore.Result && before is { Y: >= 1100 and <= 1300 };
    File.WriteAllText(scrollFile, "<html><title>Short safe page</title><body><p>Short page</p>" +
        "<script>document.title='SCRIPT RAN'</script></body></html>");
    loaded = null;
    engine.Show(new HtmlPage(new FileContentSource(scrollFile), "scroll.html"));
    clock.Restart();
    while ((loaded is null || engine.Title != "Short safe page") && clock.Elapsed < TimeSpan.FromSeconds(30))
        MacPageEngine.RunLoop(TimeSpan.FromMilliseconds(50));
    restore = engine.RestoreScrollPositionAsync(before ?? (0, 1200), CancellationToken.None);
    clock.Restart();
    while (!restore.IsCompleted && clock.Elapsed < TimeSpan.FromSeconds(10)) MacPageEngine.RunLoop(TimeSpan.FromMilliseconds(50));
    capture = engine.CaptureScrollPositionAsync(CancellationToken.None);
    clock.Restart();
    while (!capture.IsCompleted && clock.Elapsed < TimeSpan.FromSeconds(10)) MacPageEngine.RunLoop(TimeSpan.FromMilliseconds(50));
    var after = capture.IsCompletedSuccessfully ? await capture : null;
    Console.WriteLine($"short page position: restored {restore.IsCompletedSuccessfully && restore.Result}, captured {after}");
    passed &= loaded == true && engine.Title == "Short safe page" &&
        restore.IsCompletedSuccessfully && restore.Result && after is { Y: >= 0 and <= 100 };
    engine.Dispose();

    // Release issue I25: a Markdown file drawn (its title is the file's name, its script text), the picture beside it
    // loaded, and the picture on the web never requested.
    string readme = Path.Combine(site, "README.md");
    File.WriteAllText(readme, "# Notes\n\nAlpha one. Alpha two.\n\n[Next](next.md) [Review](../review.md)\n\n![local](pic.png) ![remote](https://example.com/remote.png)\n\n<script>document.title = 'SCRIPT RAN';</script>\n");
    string nextMarkdown = Path.Combine(site, "next.md");
    File.WriteAllText(nextMarkdown, "# Next");
    string reviewedMarkdown = Path.Combine(root, "review.md");
    File.WriteAllText(reviewedMarkdown, "# Review");
    var markdown = MacPageEngine.Create(Path.Combine(root, "data-md"), out unavailable);
    if (markdown is null)
    {
        Console.WriteLine("FAIL: " + unavailable);
        return 1;
    }
    markdown.ShowInWindow();
    loaded = null;
    markdown.Loaded += (ok, why) => (loaded, reason) = (ok, why);
    markdown.Show(HtmlPage.ForMarkdown(new FileContentSource(readme), readme));
    clock.Restart();
    while (loaded is null && clock.Elapsed < TimeSpan.FromSeconds(60)) MacPageEngine.RunLoop(TimeSpan.FromMilliseconds(100));
    settle.Restart();
    while (settle.Elapsed < TimeSpan.FromSeconds(2) || string.IsNullOrEmpty(markdown.Title) && settle.Elapsed < TimeSpan.FromSeconds(10)) MacPageEngine.RunLoop(TimeSpan.FromMilliseconds(100));
    Console.WriteLine($"markdown loaded: {loaded} ({reason}); title: {markdown.Title}; refused: {markdown.BlockedCount}");
    passed &= loaded == true && markdown.Title == "README.md" && markdown.BlockedCount == 0;
    async Task<PageFindResult?> FindMarkdown(string pattern, bool forward)
    {
        var find = markdown.FindAsync(pattern, matchCase: true, forward, CancellationToken.None);
        var deadline = Stopwatch.StartNew();
        while (!find.IsCompleted && deadline.Elapsed < TimeSpan.FromSeconds(15)) MacPageEngine.RunLoop(TimeSpan.FromMilliseconds(50));
        return find.IsCompleted ? await find : null;
    }
    var firstFind = await FindMarkdown("Alpha", true);
    var secondFind = await FindMarkdown("Alpha", true);
    var previousFind = await FindMarkdown("Alpha", false);
    var absentFind = await FindMarkdown("absent phrase", true);
    Console.WriteLine($"markdown find: {firstFind}, {secondFind}, {previousFind}, absent {absentFind}");
    passed &= firstFind?.Found == true && secondFind?.Found == true && previousFind?.Found == true && absentFind?.Found == false && markdown.Title == "README.md";
    int linkLoadFailures = 0;
    markdown.Loaded += (ok, _) => { if (!ok) linkLoadFailures++; };
    string? linkedMarkdown = null;
    markdown.LinkedMarkdown += (_, target) => linkedMarkdown = target.Path;
    markdown.RequestAddressForTests("filecat://page/README.md?filecat-open=next.md");
    clock.Restart();
    while (linkedMarkdown is null && clock.Elapsed < TimeSpan.FromSeconds(10)) MacPageEngine.RunLoop(TimeSpan.FromMilliseconds(50));
    Console.WriteLine($"markdown linked viewer request: {linkedMarkdown ?? "(none)"}; current title: {markdown.Title}");
    // macOS canonicalizes /var to /private/var when the contained target is resolved.
    bool linkedExact = linkedMarkdown is { } linked && linked.EndsWith("/site/next.md", StringComparison.Ordinal) &&
        File.ReadAllText(linked) == File.ReadAllText(nextMarkdown);
    passed &= linkedExact && markdown.Title == "README.md" && markdown.BlockedCount == 0;
    LinkedMarkdownTarget? review = null;
    markdown.LinkedMarkdown += (_, target) => { if (target.RequiresConfirmation) review = target; };
    markdown.RequestAddressForTests("filecat://page/README.md?filecat-open=..%2Freview.md");
    clock.Restart();
    while (review is null && clock.Elapsed < TimeSpan.FromSeconds(10)) MacPageEngine.RunLoop(TimeSpan.FromMilliseconds(50));
    bool reviewExact = review is { } request && request.RequiresConfirmation &&
        request.Path.EndsWith("/review.md", StringComparison.Ordinal) &&
        File.ReadAllText(request.Path) == File.ReadAllText(reviewedMarkdown);
    Console.WriteLine($"reviewed parent Markdown request: {review?.Path ?? "(none)"}; current title: {markdown.Title}");
    passed &= reviewExact && markdown.Title == "README.md";
    markdown.RequestAddressForTests("filecat://page/README.md?filecat-open=missing.md");
    clock.Restart();
    while (markdown.BlockedCount == 0 && clock.Elapsed < TimeSpan.FromSeconds(10)) MacPageEngine.RunLoop(TimeSpan.FromMilliseconds(50));
    Console.WriteLine($"missing Markdown request refused: {markdown.BlockedCount}");
    MacPageEngine.RunLoop(TimeSpan.FromMilliseconds(200));
    Console.WriteLine($"link cancellation load failures: {linkLoadFailures}");
    passed &= markdown.BlockedCount == 1 && linkedExact && linkLoadFailures == 0;
    markdown.Dispose();

    // Release plan §6.3 (I12): the title once came late and was missed (CI run 36711390817); the fix observes it. Many
    // lifecycles, not one long wait, show it: each engine shows a page, then another in the same view, each with its
    // own title as observed, and is disposed; its view stays in its window and must not call back afterwards.
    const int Rounds = 12;
    int afterDisposal = 0, rounds = 0;
    for (int round = 1; round <= Rounds; round++)
    {
        var cycle = MacPageEngine.Create(Path.Combine(root, "data-" + round), out unavailable);
        if (cycle is null)
        {
            Console.WriteLine("FAIL: " + unavailable);
            return 1;
        }
        cycle.ShowInWindow();
        bool roundPassed = true;
        foreach (string side in new[] { "A", "B" })
        {
            string file = Path.Combine(site, $"{side}{round}.html"), title = $"{side} {round}";
            File.WriteAllText(file, $"<!doctype html><html><head><meta charset=\"utf-8\"><title>{title}</title></head><body><p>{side}</p></body></html>");
            loaded = null;
            void OnLoaded(bool ok, LocalizedText? why) => (loaded, reason) = (ok, why);
            cycle.Loaded += OnLoaded;
            cycle.Show(new HtmlPage(new FileContentSource(file), Path.GetFileName(file)));
            clock.Restart();
            while ((loaded is null || cycle.Title != title) && clock.Elapsed < TimeSpan.FromSeconds(30)) MacPageEngine.RunLoop(TimeSpan.FromMilliseconds(50));
            cycle.Loaded -= OnLoaded;
            if (loaded == true && cycle.Title == title) continue;
            Console.WriteLine($"lifecycle {round}: \"{title}\" loaded {loaded} ({reason}), title {cycle.Title ?? "(none)"}");
            roundPassed = false;
            break;
        }
        cycle.Changed += () => afterDisposal++;
        cycle.Loaded += (_, _) => afterDisposal++;
        cycle.Dispose();
        MacPageEngine.RunLoop(TimeSpan.FromMilliseconds(200));
        if (!roundPassed) break;
        rounds++;
    }
    Console.WriteLine($"lifecycles: {rounds} of {Rounds} showed both titles; events after disposal: {afterDisposal}");
    passed &= rounds == Rounds && afterDisposal == 0;
    Console.WriteLine(passed ? "PASS" : "FAIL");
    return passed ? 0 : 1;
}
finally
{
    try { Directory.Delete(root, recursive: true); } catch (IOException) { }
}
