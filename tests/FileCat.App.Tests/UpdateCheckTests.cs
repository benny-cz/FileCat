using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FileCat.App.Services;
using FileCat.Core.State;

namespace FileCat.App.Tests;

/// <summary>
/// The update check reads one file on FileCat's website (docs/UPDATE_CHANNEL.md) and believes it only as far as it is that
/// file (V23 B13): its version is shown only when it reads as one, only a release page on the website is offered, and
/// every failure says the same neutral thing, never that no release exists. No test contacts the internet: the transport
/// is a scripted handler, or the real one talking to a server on 127.0.0.1.
/// </summary>
public sealed class UpdateCheckTests
{
    private const string Page = "https://www.filecat.eu/releases/1.1.1/";

    [Fact]
    public async Task Scheduled_check_respects_the_automatic_preference_and_daily_gate_without_network()
    {
        int saves = 0;
        var settings = new AppSettings { CheckForUpdates = false };
        Assert.Null(await UpdateCheck.RunScheduledAsync(settings, () => saves++, TestContext.Current.CancellationToken));
        settings.CheckForUpdates = true;
        settings.LastUpdateCheckUtc = DateTime.UtcNow;
        Assert.Null(await UpdateCheck.RunScheduledAsync(settings, () => saves++, TestContext.Current.CancellationToken));
        Assert.Equal(0, saves);
    }

    [Fact]
    public async Task An_administrator_window_or_root_never_checks_at_startup()
    {
        // I670: such a process starts from default settings (the check on) and saves none, so it checked at every start
        // even where the user had turned the check off. The stand-in counts checks; no request leaves the test host.
        int checks = 0, saves = 0;
        UpdateCheck.CheckForTests = _ => { checks++; return Task.FromResult(new UpdateCheck.Result(false, "1.0.0", "1.0.0", null, null)); };
        try
        {
            using (FileCat.Tests.ProcessAuthorityScopes.ElevatedOrRoot(assumed: true))
                Assert.Null(await UpdateCheck.RunScheduledAsync(new AppSettings(), () => saves++, TestContext.Current.CancellationToken));
            Assert.Equal(0, checks); Assert.Equal(0, saves);
            // The control: an ordinary process with the same default settings does check, and records when.
            using (FileCat.Tests.ProcessAuthorityScopes.Ordinary())
                Assert.NotNull(await UpdateCheck.RunScheduledAsync(new AppSettings(), () => saves++, TestContext.Current.CancellationToken));
            Assert.Equal(1, checks); Assert.Equal(1, saves);
        }
        finally { UpdateCheck.CheckForTests = null; }
    }

    [Fact]
    public void Startup_offer_skips_only_the_saved_version_and_preserves_the_opt_out()
    {
        var settings = new AppSettings();
        Assert.True(settings.CheckForUpdates);
        var newer = new UpdateCheck.Result(true, "1.2.0-preview.4", "1.2.0-preview.5",
            "https://www.filecat.eu/releases/1.2.0-preview.5/", null);
        Assert.True(UpdateCheck.ShouldOfferOnStartup(settings, newer));
        settings.SkippedUpdateVersion = "1.2.0-preview.5";
        Assert.False(UpdateCheck.ShouldOfferOnStartup(settings, newer));
        Assert.True(UpdateCheck.ShouldOfferOnStartup(settings, newer with { Latest = "1.2.0-preview.6" }));
        settings.CheckForUpdates = false;
        Assert.False(UpdateCheck.ShouldOfferOnStartup(settings, newer with { Latest = "1.2.0-preview.6" }));
        Assert.False(UpdateCheck.ShouldOfferOnStartup(new AppSettings(), newer with { Url = null }));
        // A check that could not be completed offers nothing.
        Assert.False(UpdateCheck.ShouldOfferOnStartup(new AppSettings(),
            new UpdateCheck.Result(false, "1.1.0", null, null, UpdateCheck.CouldNotCheck)));
        var saved = JsonSerializer.Serialize(settings, StateJsonContext.Default.AppSettings);
        var loaded = JsonSerializer.Deserialize(saved, StateJsonContext.Default.AppSettings)!;
        Assert.False(loaded.CheckForUpdates);
        Assert.Equal("1.2.0-preview.5", loaded.SkippedUpdateVersion);
    }

    [Fact]
    public void Each_build_reads_its_channel_file_on_FileCats_website()
    {
        Assert.Equal("https://www.filecat.eu/update/v1/stable.json", UpdateCheck.StableChannel);
        Assert.Equal("https://www.filecat.eu/update/v1/preview.json", UpdateCheck.PreviewChannel);
        Assert.Equal("https://www.filecat.eu/releases/", UpdateCheck.ReleasesPage);
        foreach (var address in new[] { UpdateCheck.StableChannel, UpdateCheck.PreviewChannel, UpdateCheck.ReleasesPage })
            Assert.True(UpdateCheck.IsWebsiteAddress(new Uri(address)), address);
        // Today's rule: a build whose version has a prerelease label reads the preview channel. Build metadata does not count.
        foreach (var stable in new[] { "1.1.0", "1.1.0+4a697653f", "v1.1.0", "2.0" })
            Assert.Equal(UpdateCheck.StableChannel, UpdateCheck.ChannelFor(stable));
        foreach (var preview in new[] { "1.2.0-preview.1", "1.1.0-rc.1", "1.0.0-dev", "1.1.0-dev+4a697653f" })
            Assert.Equal(UpdateCheck.PreviewChannel, UpdateCheck.ChannelFor(preview));
    }

    /// <summary>
    /// I634: a release candidate's bytes become the stable release unchanged, so a candidate build calls itself 1.1.0
    /// (with its commit as build metadata). Had it kept its RC label, the stable release would offer itself as an update.
    /// </summary>
    [Fact]
    public void A_candidate_build_is_not_offered_the_release_it_becomes()
    {
        const string page = "https://www.filecat.eu/releases/1.1.0/";
        Assert.Equal(UpdateCheck.StableChannel, UpdateCheck.ChannelFor("1.1.0"));
        var stable = UpdateCheck.Interpret("1.1.0", Answer("1.1.0", page));
        Assert.Equal((false, "1.1.0", page, (string?)null), (stable.Newer, stable.Latest, stable.Url, stable.Error));
        // What an RC-labelled build would have done: read the preview channel, and find its own release newer.
        Assert.Equal(UpdateCheck.PreviewChannel, UpdateCheck.ChannelFor("1.1.0-rc.1"));
        Assert.True(UpdateCheck.Interpret("1.1.0-rc.1", Answer("1.1.0", page)).Newer);
        Assert.True(UpdateCheck.Interpret("1.1.0", Answer("1.1.1")).Newer);
    }

    [Theory]
    [InlineData("1.1.0", "1.1.1", true)]
    [InlineData("1.1.0", "1.2.0", true)]
    [InlineData("1.1.0", "2.0.0", true)]
    [InlineData("1.1.0", "1.1.0.1", true)]
    [InlineData("1.1.0-rc.2", "1.1.0", true)]
    [InlineData("1.2.0-preview.9", "1.2.0-preview.10", true)]
    [InlineData("1.1.0", "1.1.0", false)]
    [InlineData("1.1.0", "1.1", false)]
    [InlineData("1.1.0", "1.0.9", false)]
    [InlineData("1.1.0", "1.1.0-rc.2", false)]
    [InlineData("1.2.0-preview.10", "1.2.0-preview.9", false)]
    [InlineData("1.1.1", "1.1.0", false)]
    public void Only_a_newer_version_is_offered(string current, string published, bool newer)
    {
        string page = $"https://www.filecat.eu/releases/{published}/";
        var r = UpdateCheck.Interpret(current, Answer(published, page));
        Assert.Equal((newer, published, page, (string?)null), (r.Newer, r.Latest, r.Url, r.Error));
        Assert.Equal(newer, UpdateCheck.ShouldOfferOnStartup(new AppSettings(), r));
    }

    [Fact]
    public async Task A_development_build_never_sees_an_upgrade_offer()
    {
        foreach (var development in new[] { "1.0.0-dev", "1.1.0-dev.3", "1.1.0-DEV", "1.2.0-preview.dev" })
        {
            Assert.Equal(UpdateCheck.PreviewChannel, UpdateCheck.ChannelFor(development));
            var r = UpdateCheck.Interpret(development, Answer("9.0.0", "https://www.filecat.eu/releases/9.0.0/"));
            Assert.Equal((false, "9.0.0", (string?)null,
                    $"This is a development build ({development}); the latest published release is 9.0.0."),
                (r.Newer, r.Latest, r.Url, r.Error));
            Assert.False(UpdateCheck.ShouldOfferOnStartup(new AppSettings(), r));
        }
        // The whole check says the same, from the preview channel.
        var handler = new ScriptedHandler((_, _) => Task.FromResult(Ok(Answer("1.1.0", "https://www.filecat.eu/releases/1.1.0/"))));
        var checkedDevelopment = await Check("1.0.0-dev", handler);
        Assert.Equal((false, "1.1.0", (string?)null), (checkedDevelopment.Newer, checkedDevelopment.Latest, checkedDevelopment.Url));
        Assert.Equal(UpdateCheck.PreviewChannel, Assert.Single(handler.Requests).Uri.AbsoluteUri);
        // Only a whole "dev" identifier marks one: "devel" is an ordinary prerelease.
        Assert.True(UpdateCheck.Interpret("1.1.0-devel", Answer("1.1.0", "https://www.filecat.eu/releases/1.1.0/")).Newer);
    }

    [Fact]
    public void Only_a_release_page_on_FileCats_website_is_offered()
    {
        // Offered as .NET writes the address back: the host in lower case, the default port left out.
        foreach (var (page, offered) in new[]
                 {
                     (Page, Page),
                     ("https://WWW.FileCat.EU/releases/1.1.1/", Page),
                     ("https://www.filecat.eu:443/releases/1.1.1/", Page),
                     ("https://www.filecat.eu/releases/", UpdateCheck.ReleasesPage),
                     ("https://www.filecat.eu/releases/1.1.1/#files", Page + "#files"),
                 })
        {
            var r = UpdateCheck.Interpret("1.1.0", Answer("1.1.1", page));
            Assert.Equal((true, "1.1.1", offered, (string?)null), (r.Newer, r.Latest, r.Url, r.Error));
        }

        // Another host, http, another port, a user name, a path outside /releases/ or one escaped out of it, a local
        // program, another scheme: the releases page instead, and the version is still believed.
        foreach (var page in new[]
                 {
                     "https://evil.example/releases/1.1.1/", "https://filecat.eu/releases/1.1.1/",
                     "https://www.filecat.eu.evil.example/releases/1.1.1/", "https://evil.example/www.filecat.eu/releases/1.1.1/",
                     "https://www.filecat.eu@evil.example/releases/1.1.1/", "https://evil.example?www.filecat.eu/releases/",
                     "https://www.filecat.eu\\@evil.example/releases/1.1.1/", "https://www.filecat.eu./releases/1.1.1/",
                     "https://ｗｗｗ.filecat.eu/releases/1.1.1/",
                     "http://www.filecat.eu/releases/1.1.1/", "ftp://www.filecat.eu/releases/1.1.1/",
                     "https://www.filecat.eu:8443/releases/1.1.1/", "https://www.filecat.eu:80/releases/1.1.1/",
                     "https://user@www.filecat.eu/releases/1.1.1/", "https://user:secret@www.filecat.eu/releases/1.1.1/",
                     "https://www.filecat.eu/", "https://www.filecat.eu/releases", "https://www.filecat.eu/Releases/1.1.1/",
                     "https://www.filecat.eu/download/FileCat-1.1.1-setup.exe", "https://www.filecat.eu/releases/../admin/",
                     "https://www.filecat.eu/releases/%2e%2e/admin/", "https://www.filecat.eu/releases/..%2Fadmin/",
                     "/releases/1.1.1/", "releases/1.1.1/", @"C:\Windows\System32\calc.exe", "file:///C:/Windows/System32/calc.exe",
                     "ms-settings:windowsupdate", "javascript:alert(1)", "",
                 })
        {
            var r = UpdateCheck.Interpret("1.1.0", Answer("1.1.1", page));
            Assert.Equal((true, "1.1.1", UpdateCheck.ReleasesPage, (string?)null), (r.Newer, r.Latest, r.Url, r.Error));
            Assert.Null(UpdateCheck.ReleasePage(page));
        }
    }

    [Fact]
    public void An_answer_that_is_not_the_documented_file_is_not_believed()
    {
        var unreadable = new List<byte[]>
        {
            Utf8(""), Utf8("not json"), Utf8("[1, 2]"), Utf8("\"filecat-update/1\""), Utf8("null"), Utf8("{}"),
            Utf8("<html><body>404 Not Found</body></html>"),
            // Another schema, or none.
            Answer("1.1.1", schema: "filecat-update/2"), Answer("1.1.1", schema: "FileCat-Update/1"),
            Answer("1.1.1", schema: " filecat-update/1"), Answer("1.1.1", schema: ""),
            Utf8("""{"version":"1.1.1","page":"https://www.filecat.eu/releases/1.1.1/"}"""),
            Utf8("""{"schema":1,"version":"1.1.1","page":"https://www.filecat.eu/releases/1.1.1/"}"""),
            // A missing version or page, or one that is not a string.
            Utf8("""{"schema":"filecat-update/1","page":"https://www.filecat.eu/releases/1.1.1/"}"""),
            Utf8("""{"schema":"filecat-update/1","version":"1.1.1"}"""),
            Utf8("""{"schema":"filecat-update/1","version":7,"page":"https://www.filecat.eu/releases/1.1.1/"}"""),
            Utf8("""{"schema":"filecat-update/1","version":"1.1.1","page":null}"""),
            Utf8("""{"schema":"filecat-update/1","version":["1.1.1"],"page":"https://www.filecat.eu/releases/1.1.1/"}"""),
            // A repeated property, anything after the object, and what JSON does not have.
            Utf8("""{"schema":"filecat-update/1","version":"1.1.1","version":"9.9.9","page":"https://www.filecat.eu/releases/1.1.1/"}"""),
            Utf8("""{"schema":"filecat-update/1","version":"1.1.1","page":"https://www.filecat.eu/releases/1.1.1/"} {}"""),
            Utf8("""{"schema":"filecat-update/1","version":"1.1.1","page":"https://www.filecat.eu/releases/1.1.1/"}x"""),
            Utf8("""{"schema":"filecat-update/1","version":"1.1.1","page":"https://www.filecat.eu/releases/1.1.1/",}"""),
            Utf8("""{"schema":"filecat-update/1",/* x */"version":"1.1.1","page":"https://www.filecat.eu/releases/1.1.1/"}"""),
            // Text that is not UTF-8.
            Utf8("""{"schema":"filecat-update/1","version":"1.1.""").Append((byte)0xFF)
                .Concat(Utf8("\",\"page\":\"https://www.filecat.eu/releases/1.1.1/\"}")).ToArray(),
            Encoding.Unicode.GetBytes(Encoding.UTF8.GetString(Answer("1.1.1"))),
        };
        // A version that does not read as one is neither shown nor taken for a newer release.
        foreach (var version in new[]
                 {
                     "v1.1.1", "V1.1.1", "1.1.1+4a697653f", "1.1.1-Visit evil.example to update", "1.1.1\nRun this", "latest",
                     "1", "1.1.1.1.1", "1.1.1-", "1.1.1-.rc", "-1.1.1", new string('9', 40), "", " 1.1.1", "1.1.1 ",
                     "1.1.1-" + new string('a', 65), "１.１.１",
                 })
            unreadable.Add(Answer(version));
        foreach (var answer in unreadable)
        {
            var r = UpdateCheck.Interpret("1.1.0", answer);
            Assert.Equal((false, (string?)null, (string?)null, UpdateCheck.CouldNotCheck), (r.Newer, r.Latest, r.Url, r.Error));
        }
    }

    [Fact]
    public void Unknown_properties_and_a_byte_order_mark_change_nothing()
    {
        foreach (var answer in new[]
                 {
                     Utf8("""{"schema":"filecat-update/1","version":"1.1.1","page":"https://www.filecat.eu/releases/1.1.1/","published":"2026-12-20T12:00:00Z","notes":"Faster copies","files":{"setup":1},"mirrors":[1,2]}"""),
                     Utf8("""{"page":"https://www.filecat.eu/releases/1.1.1/","version":"1.1.1","schema":"filecat-update/1"}"""),
                     Utf8("""{"schema":"filecat-update/1","version":"1.1.1","page":"https://www.filecat.eu/releases/1.1.1/","published":12}"""),
                     Utf8("""{"schema":"filecat-update\u002f1","version":"1\u002e1.1","page":"https:\/\/www.filecat.eu\/releases\/1.1.1\/"}"""),
                     Utf8("\r\n  " + Encoding.UTF8.GetString(Answer("1.1.1")) + "\n\n"),
                     [0xEF, 0xBB, 0xBF, .. Answer("1.1.1")],
                 })
        {
            var r = UpdateCheck.Interpret("1.1.0", answer);
            Assert.Equal((true, "1.1.1", Page, (string?)null), (r.Newer, r.Latest, r.Url, r.Error));
        }
    }

    [Fact]
    public async Task A_check_asks_the_website_for_one_file_and_names_only_FileCats_version()
    {
        var handler = new ScriptedHandler((_, _) => Task.FromResult(Ok(Answer("1.1.1"))));
        var r = await Check("1.1.0", handler);
        Assert.Equal((true, "1.1.1", Page, (string?)null), (r.Newer, r.Latest, r.Url, r.Error));
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(UpdateCheck.StableChannel, request.Uri.AbsoluteUri);
        Assert.Equal(["Accept: application/json", "User-Agent: FileCat/1.1.0"], request.Headers);

        var preview = new ScriptedHandler((_, _) => Task.FromResult(Ok(Answer("1.2.0-preview.2", "https://www.filecat.eu/releases/1.2.0-preview.2/"))));
        Assert.True((await Check("1.2.0-preview.1", preview)).Newer);
        Assert.Equal(UpdateCheck.PreviewChannel, Assert.Single(preview.Requests).Uri.AbsoluteUri);
        Assert.Contains("User-Agent: FileCat/1.2.0-preview.1", Assert.Single(preview.Requests).Headers);
    }

    [Fact]
    public void The_transport_follows_no_redirect_and_keeps_no_cookie_by_itself()
    {
        // The check decides every redirect itself; a cookie set by one answer is never sent back.
        using var handler = UpdateCheck.CreateHandler();
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
        Assert.Equal(DecompressionMethods.None, handler.AutomaticDecompression);
        Assert.Null(handler.Credentials);
        Assert.False(handler.PreAuthenticate);
        // The system proxy, as before.
        Assert.True(handler.UseProxy);
    }

    [Fact]
    public async Task Redirects_are_followed_only_to_https_addresses_on_FileCats_website()
    {
        const string moved = "https://www.filecat.eu/update/v1/moved.json";
        foreach (var status in new[] { HttpStatusCode.MovedPermanently, HttpStatusCode.Found, HttpStatusCode.SeeOther,
                     HttpStatusCode.TemporaryRedirect, HttpStatusCode.PermanentRedirect })
        foreach (var location in new[] { moved, "/update/v1/moved.json", "moved.json", "https://WWW.FILECAT.EU:443/update/v1/moved.json" })
        {
            var handler = new ScriptedHandler((index, _) => Task.FromResult(index == 0 ? Redirect(status, location) : Ok(Answer("1.1.1"))));
            var r = await Check("1.1.0", handler);
            Assert.Equal((true, "1.1.1", (string?)null), (r.Newer, r.Latest, r.Error));
            Assert.Equal([UpdateCheck.StableChannel, moved], handler.Requests.Select(q => q.Uri.AbsoluteUri));
        }

        // Anywhere else: the check ends there, unfinished, without asking that address anything.
        foreach (var location in new[]
                 {
                     "https://evil.example/update/v1/stable.json", "https://filecat.eu/update/v1/stable.json",
                     "https://www.filecat.eu.evil.example/update/v1/stable.json", "http://www.filecat.eu/update/v1/stable.json",
                     "https://www.filecat.eu:8443/update/v1/stable.json", "https://user@www.filecat.eu/update/v1/stable.json",
                     "//evil.example/update/v1/stable.json", "file:///etc/passwd", "ftp://www.filecat.eu/update/v1/stable.json", null,
                 })
        foreach (var status in new[] { HttpStatusCode.Found, HttpStatusCode.PermanentRedirect })
        {
            var handler = new ScriptedHandler((index, _) => Task.FromResult(index == 0 ? Redirect(status, location) : Ok(Answer("1.1.1"))));
            var r = await Check("1.1.0", handler);
            Assert.Equal((false, (string?)null, (string?)null, UpdateCheck.CouldNotCheck), (r.Newer, r.Latest, r.Url, r.Error));
            Assert.Single(handler.Requests);
        }

        // A loop on the website ends after the last redirect allowed.
        var loop = new ScriptedHandler((_, _) => Task.FromResult(Redirect(HttpStatusCode.Found, UpdateCheck.StableChannel)));
        Assert.Equal(UpdateCheck.CouldNotCheck, (await Check("1.1.0", loop)).Error);
        Assert.Equal(UpdateCheck.MaxRedirects + 1, loop.Requests.Count);
        // The last redirect allowed is still followed.
        var chain = new ScriptedHandler((index, _) => Task.FromResult(index < UpdateCheck.MaxRedirects
            ? Redirect(HttpStatusCode.Found, $"/update/v1/hop{index}.json") : Ok(Answer("1.1.1"))));
        Assert.True((await Check("1.1.0", chain)).Newer);
        Assert.Equal(UpdateCheck.MaxRedirects + 1, chain.Requests.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.Gone)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.MultipleChoices)]
    [InlineData(HttpStatusCode.NotModified)]
    public async Task An_error_status_says_only_that_the_check_could_not_be_completed(HttpStatusCode status)
    {
        // Even with a body that reads as a newer release: an error page says nothing about the releases.
        var handler = new ScriptedHandler((_, _) => Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(Answer("1.1.1")) }));
        var r = await Check("1.1.0", handler);
        Assert.Equal((false, (string?)null, (string?)null, UpdateCheck.CouldNotCheck), (r.Newer, r.Latest, r.Url, r.Error));
        Assert.Single(handler.Requests);
        Assert.DoesNotContain("no release", r.Error, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("published", r.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task An_unreachable_website_or_a_broken_answer_says_only_that_the_check_could_not_be_completed()
    {
        foreach (var answer in new Func<Task<HttpResponseMessage>>[]
                 {
                     () => Task.FromException<HttpResponseMessage>(new HttpRequestException(HttpRequestError.NameResolutionError, "No such host is known.")),
                     () => Task.FromException<HttpResponseMessage>(new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused.")),
                     () => Task.FromException<HttpResponseMessage>(new HttpRequestException(HttpRequestError.SecureConnectionError, "The remote certificate is invalid.")),
                     () => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new FailingStream()) }),
                     () => Task.FromResult(Ok([])),
                     () => Task.FromResult(Ok(Utf8("<!DOCTYPE html><html><body>Welcome to our hosting</body></html>"))),
                 })
        {
            var r = await Check("1.1.0", new ScriptedHandler((_, _) => answer()));
            Assert.Equal((false, (string?)null, (string?)null, UpdateCheck.CouldNotCheck), (r.Newer, r.Latest, r.Url, r.Error));
        }
    }

    [Fact]
    public async Task An_answer_over_64_KiB_is_refused_by_its_length_or_while_it_streams()
    {
        Assert.Equal(64 * 1024, UpdateCheck.MaxAnswerBytes);
        // Declared too long: refused at the headers, its body never read.
        var declared = new EndlessStream(Answer("1.1.1"));
        var byLength = new ScriptedHandler((_, _) =>
        {
            var content = new StreamContent(declared);
            content.Headers.ContentLength = UpdateCheck.MaxAnswerBytes + 1;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });
        Assert.Equal(UpdateCheck.CouldNotCheck, (await Check("1.1.0", byLength)).Error);
        Assert.Equal(0, declared.BytesRead);

        // No length and no end (valid JSON, padded with spaces, for as long as it is read): refused once it passes the
        // limit, its reading stopped there rather than at the deadline.
        var endless = new EndlessStream(Answer("1.1.1"));
        var streaming = new ScriptedHandler((_, _) =>
        {
            var content = new StreamContent(endless);
            Assert.Null(content.Headers.ContentLength);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });
        Assert.Equal(UpdateCheck.CouldNotCheck, (await Check("1.1.0", streaming, TimeSpan.FromMinutes(5))).Error);
        Assert.Equal(UpdateCheck.MaxAnswerBytes + 1, endless.BytesRead);

        // The limit itself is allowed, with its length declared or not.
        foreach (bool declare in new[] { false, true })
        {
            var exact = new EndlessStream(Answer("1.1.1"), UpdateCheck.MaxAnswerBytes);
            var atLimit = new ScriptedHandler((_, _) =>
            {
                var content = new StreamContent(exact);
                if (declare) content.Headers.ContentLength = UpdateCheck.MaxAnswerBytes;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
            });
            var r = await Check("1.1.0", atLimit);
            Assert.Equal((true, "1.1.1", (string?)null), (r.Newer, r.Latest, r.Error));
            Assert.Equal(UpdateCheck.MaxAnswerBytes, exact.BytesRead);
        }
    }

    [Fact]
    public async Task A_check_that_runs_past_its_deadline_says_only_that_it_could_not_be_completed()
    {
        var deadline = TimeSpan.FromMilliseconds(300);
        // No headers.
        bool abandoned = false;
        var silent = new ScriptedHandler(async (_, ct) =>
        {
            try { await Task.Delay(Timeout.Infinite, ct); }
            catch (OperationCanceledException) { abandoned = true; throw; }
            throw new UnreachableException();
        });
        Assert.Equal(UpdateCheck.CouldNotCheck, (await Check("1.1.0", silent, deadline)).Error);
        Assert.True(abandoned);

        // The headers, then a body that stops coming.
        var stalled = new StallingStream(Utf8("""{"schema":"filecat-update/1","""));
        var body = new ScriptedHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stalled) }));
        Assert.Equal(UpdateCheck.CouldNotCheck, (await Check("1.1.0", body, deadline)).Error);
        Assert.True(stalled.Abandoned);

        // Closing FileCat ends a check the same way.
        using var closing = new CancellationTokenSource();
        var waiting = new ScriptedHandler(async (_, ct) =>
        {
            closing.Cancel();
            await Task.Delay(Timeout.Infinite, ct);
            throw new UnreachableException();
        });
        var closed = await UpdateCheck.CheckAsync("1.1.0", new Uri(UpdateCheck.StableChannel), waiting, UpdateCheck.Deadline, closing.Token)
            .WaitAsync(TimeSpan.FromMinutes(2), TestContext.Current.CancellationToken);
        Assert.Equal(UpdateCheck.CouldNotCheck, closed.Error);
    }

    [Fact]
    public void The_update_channel_document_describes_this_check()
    {
        string document = File.ReadAllText(Path.Combine(FileCat.Tests.CabUiText.RepositoryRoot, "docs", "UPDATE_CHANNEL.md"));
        foreach (var text in new[]
                 {
                     UpdateCheck.StableChannel, UpdateCheck.PreviewChannel, UpdateCheck.ReleasesPage, UpdateCheck.Schema,
                     UpdateCheck.CouldNotCheck, "64 KiB", "20 seconds", $"at most {UpdateCheck.MaxRedirects}", "User-Agent: FileCat/<version>",
                 })
            Assert.Contains(text, document);
        // The examples, there for the release worker to copy, are files that FileCat accepts, each naming its own page.
        var examples = Regex.Matches(document, @"```json\r?\n(.*?)```", RegexOptions.Singleline);
        Assert.True(examples.Count >= 2, $"{examples.Count} JSON examples");
        foreach (Match example in examples)
        {
            var r = UpdateCheck.Interpret("1.0.0", Utf8(example.Groups[1].Value));
            Assert.Null(r.Error);
            Assert.True(r.Newer);
            Assert.Equal($"https://www.filecat.eu/releases/{r.Latest}/", r.Url);
        }
    }

    /// <summary>
    /// The real transport, against a server on this computer: it hands a redirect to the check instead of following it,
    /// and stops reading an endless answer at the limit. The controls: a plain answer, and a chunked one under the limit,
    /// are read.
    /// </summary>
    [Fact]
    public async Task The_real_transport_leaves_redirects_and_the_limit_to_the_check()
    {
        var ct = TestContext.Current.CancellationToken;
        int port = 0;
        await using var server = new LoopbackServer(async (path, stream, token) =>
        {
            switch (path)
            {
                case "/update/v1/answer.json":
                    await LoopbackServer.WriteAsync(stream, "200 OK", ["Content-Type: application/json"], Answer("1.1.1"), token);
                    break;
                case "/update/v1/redirect.json":
                    await LoopbackServer.WriteAsync(stream, "302 Found", [$"Location: http://127.0.0.1:{port}/update/v1/answer.json"], [], token);
                    break;
                case "/update/v1/chunked.json":
                    // Chunked, so without a length: the answer padded with spaces to 60 KiB, then the last chunk.
                    await LoopbackServer.WriteChunkedAsync(stream, Answer("1.1.1"), 60 << 10, end: true, token);
                    break;
                case "/update/v1/endless.json":
                    // The same on to 16 MiB, without a last chunk, for as long as the client reads.
                    await LoopbackServer.WriteChunkedAsync(stream, Answer("1.1.1"), 16 << 20, end: false, token);
                    break;
            }
        });
        port = server.Port;

        async Task<(UpdateCheck.Result Result, TimeSpan Took)> CheckLoopback(string file)
        {
            var handler = UpdateCheck.CreateHandler();
            // The server is on this computer: no proxy, whatever the environment says.
            handler.UseProxy = false;
            var watch = Stopwatch.StartNew();
            var result = await UpdateCheck.CheckAsync("1.1.0", new Uri($"http://127.0.0.1:{port}/update/v1/{file}"), handler,
                TimeSpan.FromSeconds(60), ct).WaitAsync(TimeSpan.FromMinutes(2), ct);
            return (result, watch.Elapsed);
        }

        var control = await CheckLoopback("answer.json");
        Assert.Equal((true, "1.1.1", Page, (string?)null), (control.Result.Newer, control.Result.Latest, control.Result.Url, control.Result.Error));

        var redirected = await CheckLoopback("redirect.json");
        Assert.Equal(UpdateCheck.CouldNotCheck, redirected.Result.Error);
        // The redirect's target (http, and not the website) was never asked.
        Assert.Equal(["/update/v1/answer.json", "/update/v1/redirect.json"], server.Paths);

        var chunked = await CheckLoopback("chunked.json");
        Assert.Equal((true, "1.1.1", Page, (string?)null), (chunked.Result.Newer, chunked.Result.Latest, chunked.Result.Url, chunked.Result.Error));

        var endless = await CheckLoopback("endless.json");
        Assert.Equal(UpdateCheck.CouldNotCheck, endless.Result.Error);
        // Refused at the limit, not at the 60-second deadline.
        Assert.True(endless.Took < TimeSpan.FromSeconds(30), $"The endless answer took {endless.Took}.");
    }

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    private static byte[] Answer(string version, string page = Page, string schema = UpdateCheck.Schema) =>
        JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string>
        {
            ["schema"] = schema, ["version"] = version, ["page"] = page, ["published"] = "2026-12-20T12:00:00Z",
        });

    private static HttpResponseMessage Ok(byte[] body) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };

    /// <summary>A redirect whose Location header is the text given, read as a client reads it from the wire.</summary>
    private static HttpResponseMessage Redirect(HttpStatusCode status, string? location)
    {
        var response = new HttpResponseMessage(status) { Content = new ByteArrayContent([]) };
        if (location is not null) Assert.True(response.Headers.TryAddWithoutValidation("Location", location));
        return response;
    }

    private static Task<UpdateCheck.Result> Check(string current, HttpMessageHandler handler, TimeSpan? deadline = null) =>
        UpdateCheck.CheckAsync(current, new Uri(UpdateCheck.ChannelFor(current)), handler, deadline ?? UpdateCheck.Deadline,
            TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromMinutes(2), TestContext.Current.CancellationToken);

    /// <summary>Answers the requests in turn as the script says, and keeps what each one asked.</summary>
    private sealed class ScriptedHandler(Func<int, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        private readonly List<(HttpMethod Method, Uri Uri, string[] Headers)> _requests = [];

        public IReadOnlyList<(HttpMethod Method, Uri Uri, string[] Headers)> Requests
        {
            get { lock (_requests) return [.. _requests]; }
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            int index;
            lock (_requests)
            {
                index = _requests.Count;
                _requests.Add((request.Method, request.RequestUri!,
                    [.. request.Headers.Select(h => h.Key + ": " + string.Join(", ", h.Value)).Order(StringComparer.Ordinal)]));
            }
            return answer(index, ct);
        }
    }

    private abstract class ReadOnlyStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>Its prefix, then spaces, up to its length (without end by default); its content has no length of its own.</summary>
    private sealed class EndlessStream(byte[] prefix, long length = long.MaxValue) : ReadOnlyStream
    {
        public long BytesRead { get; private set; }

        public override int Read(Span<byte> buffer)
        {
            int n = (int)Math.Min(buffer.Length, length - BytesRead);
            for (int i = 0; i < n; i++, BytesRead++)
                buffer[i] = BytesRead < prefix.Length ? prefix[BytesRead] : (byte)' ';
            return n;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            ValueTask.FromResult(Read(buffer.Span));
    }

    /// <summary>Its first bytes, then nothing more until the reader gives up.</summary>
    private sealed class StallingStream(byte[] prefix) : ReadOnlyStream
    {
        private bool _sent;
        public bool Abandoned { get; private set; }

        public override int Read(Span<byte> buffer) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (!_sent)
            {
                _sent = true;
                prefix.CopyTo(buffer);
                return prefix.Length;
            }
            try { await Task.Delay(Timeout.Infinite, ct); }
            catch (OperationCanceledException) { Abandoned = true; throw; }
            throw new UnreachableException();
        }
    }

    /// <summary>A connection that breaks while the body is read.</summary>
    private sealed class FailingStream : ReadOnlyStream
    {
        public override int Read(Span<byte> buffer) => throw new IOException("The connection was reset.");

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            ValueTask.FromException<int>(new IOException("The connection was reset."));
    }

    /// <summary>A minimal HTTP/1.1 server on 127.0.0.1: one request per connection, answered as the test says, then closed.</summary>
    private sealed class LoopbackServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Func<string, NetworkStream, CancellationToken, Task> _answer;
        private readonly ConcurrentQueue<string> _paths = new();
        private readonly Task _accepting;

        public LoopbackServer(Func<string, NetworkStream, CancellationToken, Task> answer)
        {
            _answer = answer;
            _listener.Start();
            _accepting = AcceptAsync();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        /// <summary>The paths asked, in order.</summary>
        public string[] Paths => [.. _paths];

        public static async Task WriteHeadAsync(NetworkStream stream, string status, string[] headers, CancellationToken ct) =>
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\n" +
                string.Concat(headers.Select(h => h + "\r\n")) + "Connection: close\r\n\r\n"), ct);

        public static async Task WriteAsync(NetworkStream stream, string status, string[] headers, byte[] body, CancellationToken ct)
        {
            await WriteHeadAsync(stream, status, [.. headers, $"Content-Length: {body.Length}"], ct);
            await stream.WriteAsync(body, ct);
        }

        /// <summary>
        /// A chunked answer: <paramref name="first"/>, then spaces in 4 KiB chunks while the body stays within
        /// <paramref name="total"/> bytes, then the last chunk, or, without <paramref name="end"/>, nothing more until the
        /// server stops.
        /// </summary>
        public static async Task WriteChunkedAsync(NetworkStream stream, byte[] first, int total, bool end, CancellationToken ct)
        {
            await WriteHeadAsync(stream, "200 OK", ["Content-Type: application/json", "Transfer-Encoding: chunked"], ct);
            var spaces = Encoding.ASCII.GetBytes(new string(' ', 0x1000));
            await ChunkAsync(first);
            for (int sent = first.Length; sent + spaces.Length <= total; sent += spaces.Length) await ChunkAsync(spaces);
            if (end) await stream.WriteAsync(Encoding.ASCII.GetBytes("0\r\n\r\n"), ct);
            else await Task.Delay(Timeout.Infinite, ct);

            async Task ChunkAsync(byte[] data)
            {
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"{data.Length:x}\r\n"), ct);
                await stream.WriteAsync(data, ct);
                await stream.WriteAsync(Encoding.ASCII.GetBytes("\r\n"), ct);
            }
        }

        private async Task AcceptAsync()
        {
            var connections = new List<Task>();
            try
            {
                while (true) connections.Add(ServeAsync(await _listener.AcceptTcpClientAsync(_stop.Token)));
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
            await Task.WhenAll(connections);
        }

        private async Task ServeAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var head = new StringBuilder();
                    var one = new byte[1];
                    while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal) && await stream.ReadAsync(one, _stop.Token) == 1)
                        head.Append((char)one[0]);
                    string path = head.ToString().Split(' ')[1];
                    _paths.Enqueue(path);
                    await _answer(path, stream, _stop.Token);
                }
                catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException
                                               or IndexOutOfRangeException) { }
            }
        }

        /// <summary>
        /// Stops accepting, then the listener, in that order. The accept loop can be serving a connection when the stop
        /// comes: a long answer whose writes all complete at once runs on in it until the client hangs up. It then asks for
        /// the next connection, which a stopped listener refuses with InvalidOperationException ("Not listening") instead of
        /// as canceled (CI pipeline 3179072300, after the endless answer). So the listener is stopped only once the loop has
        /// ended; until then a late accept sees the canceled token.
        /// </summary>
        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            try { await _accepting; }
            finally
            {
                _listener.Stop();
                _stop.Dispose();
            }
        }
    }
}
