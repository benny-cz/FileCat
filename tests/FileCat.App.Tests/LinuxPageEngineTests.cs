using FileCat.App.Controls;
using FileCat.Core.Content;
using FileCat.Core.Localization;
using FileCat.Core.Resources;

namespace FileCat.App.Tests;

/// <summary>
/// D-51 on Linux: WebKitGTK behind the viewer's page view. Needs an X display and WebKitGTK; CI installs both and sets
/// FILECAT_REQUIRE_WEBKIT so that a missing engine fails instead of skipping.
/// </summary>
public sealed class LinuxPageEngineTests
{
    [Theory]
    [InlineData("1\n", "unconfined\n", true)]
    [InlineData("1", null, true)]
    [InlineData("0", "unconfined\n", false)]
    [InlineData("1", "filecat (unconfined)\n", false)]
    [InlineData("1", "docker-default (enforce)\n", false)]
    public void Restricted_AppArmor_requires_a_named_application_profile(string restriction, string? profile, bool required)
    {
        Assert.Equal(required, LinuxPageEngine.NeedsAppArmorUserNamespaceProfile(restriction, profile));
    }

    [Fact]
    public void Pages_are_refused_where_WebKit_would_start_them_without_its_sandbox()
    {
        // Review finding R-M7: FileCat read back the sandbox flag it had set, which WebKitGTK reports as enabled also where
        // it starts the page process without bubblewrap.
        static string? Here(string[] files, params (string Name, string Value)[] variables) =>
            LinuxPageEngine.SandboxSkippedHere(files.Contains, name => variables.FirstOrDefault(v => v.Name == name).Value, () => true);
        Assert.Null(Here([]));
        Assert.Contains("WEBKIT_DISABLE_SANDBOX_THIS_IS_DANGEROUS", Here([], ("WEBKIT_DISABLE_SANDBOX_THIS_IS_DANGEROUS", "1")));
        Assert.Null(Here([], ("WEBKIT_DISABLE_SANDBOX_THIS_IS_DANGEROUS", "0")));
        Assert.Contains("Docker", Here(["/.dockerenv"]));
        Assert.Contains("Snap", Here([], ("SNAP", "/snap/filecat/1"), ("SNAP_NAME", "filecat"), ("SNAP_REVISION", "1")));
        Assert.Null(Here([], ("SNAP", "/home/user/snap")));
        Assert.Null(Here(["/.flatpak-info"]));
        // In a Flatpak whose Flatpak starts no second sandbox, WebKit drew the page without one and said nothing. Nobody
        // is asked outside a Flatpak.
        Assert.Contains("Flatpak gave WebKitGTK no sandbox", LinuxPageEngine.SandboxSkippedHere(path => path == "/.flatpak-info", _ => null, () => false));
        Assert.Null(LinuxPageEngine.SandboxSkippedHere(_ => false, _ => null, () => throw new InvalidOperationException()));
    }

    [Theory]
    [InlineData(352u, 360u, 360u, 8, true)]
    [InlineData(176u, 180u, 180u, 4, true)]
    [InlineData(352u, 368u, 360u, 8, false)]
    [InlineData(352u, 360u, 352u, 8, false)]
    [InlineData(350u, 358u, 358u, 8, false)]
    [InlineData(0u, 8u, 8u, 8, false)]
    public void GTK_s_bridge_hooks_are_cleared_only_in_the_ATK_class_layout_FileCat_knows(
        uint objectClass, uint plugClass, uint socketClass, int pointerSize, bool known)
    {
        // Release finding F12: the hooks sit right after AtkObjectClass in AtkPlugClass and AtkSocketClass (Ubuntu 24.04
        // and 26.04: 352, 360, 360 bytes). Any other layout leaves the bridge as GTK started it.
        Assert.Equal(known, LinuxPageEngine.HookAfterObjectClass(objectClass, plugClass, socketClass, pointerSize));
    }

    [Fact]
    public async Task Before_its_first_page_FileCat_closes_GTK_s_own_accessibility_bridge_and_clears_its_hooks()
    {
        // Release finding F12: with GTK's AT-SPI bridge running, a screen reader or another AT-SPI client that disconnects
        // while a key reaches the page view can make GTK read a key listener the bridge has just freed. The bridge offers
        // screen readers nothing in the page view, so FileCat closes it; at-spi2-core 2.52 leaves its plug and socket
        // hooks pointing at freed data, which crashed the page's GtkPlug as it was shown, so they are cleared too. The
        // page here is a real GtkPlug, the window the viewer takes in.
        if (!OperatingSystem.IsLinux()) { Assert.Skip("WebKitGTK is Linux's."); return; }
        bool required = Environment.GetEnvironmentVariable("FILECAT_REQUIRE_WEBKIT") == "1";
        if (!required && Environment.GetEnvironmentVariable("DISPLAY") is null) { Assert.Skip("No X display."); return; }
        if (LinuxPageEngine.Unavailable is { } why)
        {
            if (required) Assert.Fail(why);
            Assert.Skip(why);
            return;
        }

        using var engine = LinuxPageEngine.Create(offscreen: false, out var unavailable);
        Assert.True(engine is not null, unavailable);
        Assert.Equal(GtkAccessibilityBridge.Closed, LinuxPageEngine.AccessibilityBridge);
        Assert.True(await LinuxPageEngine.AtkHooksClearForTestsAsync().WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken),
            "The AT-SPI bridge's plug and socket hooks must be cleared with the bridge.");
    }

    [Fact]
    public async Task WebKitGTK_draws_the_page_with_its_scripts_off_and_refuses_the_web()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("WebKitGTK is Linux's.");
            return;
        }
        bool required = Environment.GetEnvironmentVariable("FILECAT_REQUIRE_WEBKIT") == "1";
        if (!required && Environment.GetEnvironmentVariable("DISPLAY") is null)
        {
            Assert.Skip("No X display.");
            return;
        }
        if (LinuxPageEngine.Unavailable is { } why)
        {
            if (required) Assert.Fail(why);
            Assert.Skip(why);
            return;
        }
        var ct = TestContext.Current.CancellationToken;
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "filecat-page-tests", Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "site")).FullName;
            File.WriteAllBytes(Path.Combine(root, "outside.png"), Convert.FromBase64String(Png));
            File.WriteAllBytes(Path.Combine(folder, "pic.png"), Convert.FromBase64String(Png));
            File.WriteAllText(Path.Combine(folder, "index.html"), """
                <!doctype html><html><head><meta charset="utf-8"><title>FileCat test page</title></head>
                <body><h1>Drawn by WebKitGTK</h1>
                <img src="pic.png"><img src="../outside.png"><img src="https://example.com/remote.png">
                <script>document.title = 'SCRIPT RAN';</script>
                </body></html>
                """);
            var page = new HtmlPage(new FileContentSource(Path.Combine(folder, "index.html")), "index.html");
            using var engine = LinuxPageEngine.Create(offscreen: true, out var unavailable);
            Assert.True(engine is not null, unavailable);
            Assert.True(engine.SandboxEnabled, "WebKitGTK must report its native web-process sandbox before FileCat loads the page.");
            var loaded = new TaskCompletionSource<(bool Ok, string? Why)>(TaskCreationOptions.RunContinuationsAsynchronously);
            engine.Loaded += (ok, reason) => loaded.TrySetResult((ok, reason));
            engine.Show(page);
            var (ok, reason) = await loaded.Task.WaitAsync(TimeSpan.FromSeconds(60), ct);
            Assert.True(ok, reason);

            // Its own title: the script that would have changed it did not run.
            for (int i = 0; i < 100 && engine.Title is null; i++) await Task.Delay(50, ct);
            Assert.Equal("FileCat test page", engine.Title);
            // The image from the web and the one outside the page's folder were refused; the one beside it was not.
            for (int i = 0; i < 100 && engine.BlockedCount < 2; i++) await Task.Delay(50, ct);
            Assert.Equal(2, engine.BlockedCount);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task WebKitGTK_restores_a_page_viewport_without_running_page_scripts()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("WebKitGTK is Linux's."); return; }
        bool required = Environment.GetEnvironmentVariable("FILECAT_REQUIRE_WEBKIT") == "1";
        if (!required && Environment.GetEnvironmentVariable("DISPLAY") is null) { Assert.Skip("No X display."); return; }
        if (LinuxPageEngine.Unavailable is { } why)
        {
            if (required) Assert.Fail(why);
            Assert.Skip(why);
            return;
        }

        using var engine = LinuxPageEngine.Create(offscreen: true, out var unavailable);
        Assert.NotNull(engine);
        Assert.True(engine.SandboxEnabled, unavailable);
        var ct = TestContext.Current.CancellationToken;
        async Task Load(string html)
        {
            var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Completed(bool ok, LocalizedText? reason) => loaded.TrySetResult(ok);
            engine.Loaded += Completed;
            try
            {
                engine.Show(new HtmlPage(new MemoryContentSource("scroll.html", System.Text.Encoding.UTF8.GetBytes(html)), "scroll.html"));
                Assert.True(await loaded.Task.WaitAsync(TimeSpan.FromSeconds(30), ct));
            }
            finally { engine.Loaded -= Completed; }
        }

        // The engine gives a page three seconds to answer and then goes on without its position; a busy machine needs longer.
        async Task<(double X, double Y)?> Position()
        {
            for (int i = 0; i < 10; i++)
                if (await engine.CaptureScrollPositionAsync(ct) is { } position) return position;
            return null;
        }
        async Task<bool> Restored(double y)
        {
            for (int i = 0; i < 10; i++)
                if (await engine.RestoreScrollPositionAsync((0, y), ct)) return true;
            return false;
        }

        await Load("<html><title>Safe page</title><body onload=\"document.title='SCRIPT RAN'\">" +
                   "<script>document.title='SCRIPT RAN'</script><div style='height:6000px'>Long page</div></body></html>");
        for (int i = 0; i < 100 && engine.Title is null; i++) await Task.Delay(20, ct);
        Assert.Equal("Safe page", engine.Title);
        Assert.True(await Restored(1200));
        var before = await Position();
        Assert.NotNull(before);
        Assert.InRange(before.Value.Y, 1100, 1300);

        await Load("<html><title>Short safe page</title><body><p>Short page</p>" +
                   "<script>document.title='SCRIPT RAN'</script></body></html>");
        for (int i = 0; i < 100 && engine.Title != "Short safe page"; i++) await Task.Delay(20, ct);
        Assert.Equal("Short safe page", engine.Title);
        Assert.True(await Restored(before.Value.Y));
        var after = await Position();
        Assert.NotNull(after);
        Assert.InRange(after.Value.Y, 0, 100);
    }

    [Fact]
    public async Task WebKitGTK_draws_a_markdown_file_and_asks_the_web_for_nothing()
    {
        // Release issue I25 in WebKitGTK: the file drawn (its title is the file's name; its script is text), the picture
        // beside it loaded, and the picture on the web never requested.
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("WebKitGTK is Linux's.");
            return;
        }
        bool required = Environment.GetEnvironmentVariable("FILECAT_REQUIRE_WEBKIT") == "1";
        if (!required && Environment.GetEnvironmentVariable("DISPLAY") is null)
        {
            Assert.Skip("No X display.");
            return;
        }
        if (LinuxPageEngine.Unavailable is { } why)
        {
            if (required) Assert.Fail(why);
            Assert.Skip(why);
            return;
        }
        var ct = TestContext.Current.CancellationToken;
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "filecat-page-tests", Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(root, "pic.png"), Convert.FromBase64String(Png));
            string readme = Path.Combine(root, "README.md");
            File.WriteAllText(readme, "# Notes\n\n![local](pic.png) ![remote](https://example.com/remote.png)\n\n<script>document.title = 'SCRIPT RAN';</script>\n");
            using var engine = LinuxPageEngine.Create(offscreen: true, out var unavailable);
            Assert.True(engine is not null, unavailable);
            var loaded = new TaskCompletionSource<(bool Ok, string? Why)>(TaskCreationOptions.RunContinuationsAsynchronously);
            engine.Loaded += (ok, reason) => loaded.TrySetResult((ok, reason));
            engine.Show(HtmlPage.ForMarkdown(new FileContentSource(readme), readme));
            var (ok, reason) = await loaded.Task.WaitAsync(TimeSpan.FromSeconds(60), ct);
            Assert.True(ok, reason);
            for (int i = 0; i < 100 && engine.Title is null; i++) await Task.Delay(50, ct);
            Assert.Equal("README.md", engine.Title);
            await Task.Delay(1000, ct); // anything the page would still ask for
            Assert.Equal(0, engine.BlockedCount);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task WebKitGTK_routes_a_contained_markdown_link_without_replacing_the_current_page()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("WebKitGTK is Linux's."); return; }
        bool required = Environment.GetEnvironmentVariable("FILECAT_REQUIRE_WEBKIT") == "1";
        if (!required && Environment.GetEnvironmentVariable("DISPLAY") is null) { Assert.Skip("No X display."); return; }
        if (LinuxPageEngine.Unavailable is { } why)
        {
            if (required) Assert.Fail(why);
            Assert.Skip(why);
            return;
        }
        var ct = TestContext.Current.CancellationToken;
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "filecat-page-links", Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            string site = Directory.CreateDirectory(Path.Combine(root, "site")).FullName;
            string current = Path.Combine(site, "index.md");
            string next = Path.Combine(site, "next.md");
            string reviewed = Path.Combine(root, "review.md");
            File.WriteAllText(current, "# Index\n\n[Next](next.md) [Review](../review.md)");
            File.WriteAllText(next, "# Next");
            File.WriteAllText(reviewed, "# Review");
            using var source = new FileContentSource(current);
            using var engine = LinuxPageEngine.Create(offscreen: true, out var unavailable);
            Assert.NotNull(engine);
            var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            engine.Loaded += (ok, _) => loaded.TrySetResult(ok);
            engine.Show(HtmlPage.ForMarkdown(source, current));
            Assert.True(await loaded.Task.WaitAsync(TimeSpan.FromSeconds(60), ct));
            var linkLoadFailures = new System.Collections.Concurrent.ConcurrentQueue<string>();
            engine.Loaded += (ok, why) => { if (!ok) linkLoadFailures.Enqueue(why ?? "unknown"); };
            var requested = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            engine.LinkedMarkdown += (_, target) => requested.TrySetResult(target.Path);
            await engine.RequestAddressForTestsAsync("filecat://page/index.md?filecat-open=next.md");
            Assert.Equal(next, await requested.Task.WaitAsync(TimeSpan.FromSeconds(15), ct));
            Assert.Equal("index.md", engine.Title);
            Assert.Equal(0, engine.BlockedCount);
            var review = new TaskCompletionSource<LinkedMarkdownTarget>(TaskCreationOptions.RunContinuationsAsynchronously);
            engine.LinkedMarkdown += (_, target) => { if (target.RequiresConfirmation) review.TrySetResult(target); };
            await engine.RequestAddressForTestsAsync("filecat://page/index.md?filecat-open=..%2Freview.md");
            Assert.Equal(reviewed, (await review.Task.WaitAsync(TimeSpan.FromSeconds(15), ct)).Path);
            Assert.Equal("index.md", engine.Title);
            await engine.RequestAddressForTestsAsync("filecat://page/index.md?filecat-open=missing.md");
            for (int i = 0; i < 100 && engine.BlockedCount == 0; i++) await Task.Delay(50, ct);
            Assert.Equal(1, engine.BlockedCount);
            await Task.Delay(200, ct);
            Assert.Empty(linkLoadFailures);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task WebKitGTK_finds_rendered_markdown_text_without_enabling_page_scripts()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("WebKitGTK is Linux's."); return; }
        bool required = Environment.GetEnvironmentVariable("FILECAT_REQUIRE_WEBKIT") == "1";
        if (!required && Environment.GetEnvironmentVariable("DISPLAY") is null) { Assert.Skip("No X display."); return; }
        if (LinuxPageEngine.Unavailable is { } why)
        {
            if (required) Assert.Fail(why);
            Assert.Skip(why);
            return;
        }
        var ct = TestContext.Current.CancellationToken;
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "filecat-page-search", Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            string path = Path.Combine(root, "README.md");
            File.WriteAllText(path, "# Search\n\nAlpha one. Alpha two.\n<script>document.title='SCRIPT RAN'</script>\n");
            using var source = new FileContentSource(path);
            using var engine = LinuxPageEngine.Create(offscreen: true, out var unavailable);
            Assert.NotNull(engine);
            var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            engine.Loaded += (ok, _) => loaded.TrySetResult(ok);
            engine.Show(HtmlPage.ForMarkdown(source, path));
            Assert.True(await loaded.Task.WaitAsync(TimeSpan.FromSeconds(60), ct));
            Assert.Equal(new PageFindResult(true, 2, true), await engine.FindAsync("Alpha", true, true, ct).WaitAsync(TimeSpan.FromSeconds(15), ct));
            Assert.Equal(new PageFindResult(true, 2, true), await engine.FindAsync("Alpha", true, true, ct).WaitAsync(TimeSpan.FromSeconds(15), ct));
            Assert.Equal(new PageFindResult(true, 2, true), await engine.FindAsync("Alpha", true, false, ct).WaitAsync(TimeSpan.FromSeconds(15), ct));
            Assert.Equal(new PageFindResult(false, 0, true), await engine.FindAsync("absent phrase", false, true, ct).WaitAsync(TimeSpan.FromSeconds(15), ct));
            Assert.Equal("README.md", engine.Title);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void WebKit_match_limit_is_never_displayed_as_an_exact_total()
    {
        Assert.Equal(new PageFindResult(true, 1025, false), LinuxPageEngine.FindResultFromCount(uint.MaxValue));
        Assert.Equal(new PageFindResult(true, 1024, true), LinuxPageEngine.FindResultFromCount(1024));
        Assert.Equal(new PageFindResult(true), LinuxPageEngine.FindResultFromCount(0));
    }

    [Fact]
    public void The_page_is_sized_in_GTK_units_at_its_scale()
    {
        // At 200% the viewer's 1,040 by 791 pixels are 520 by 396 GTK units; given as units, GTK drew a 2,080 by
        // 1,582 pixel page whose prose ran past the window's edges.
        Assert.Equal((520, 396), (LinuxPageEngine.ToGtkUnits(1040, 2), LinuxPageEngine.ToGtkUnits(791, 2)));
        Assert.Equal(1041, LinuxPageEngine.ToGtkUnits(1041, 1));
        Assert.Equal(347, LinuxPageEngine.ToGtkUnits(1040, 3));
        Assert.Equal(1040, LinuxPageEngine.ToGtkUnits(1040, 0));
    }

    /// <summary>A 1×1 PNG.</summary>
    private const string Png ="iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";
}
