using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using FileCat.Core.Diagnostics;
using FileCat.Core.State;

namespace FileCat.App.Services;

/// <summary>
/// Automatic update check with a Settings opt-out: it reads one small file on FileCat's website, www.filecat.eu
/// (docs/UPDATE_CHANNEL.md), and only offers the release page there; it never downloads or installs anything.
/// Disabling it stops scheduled release checks. Explicit Help checks and requested remote locations can still connect.
/// The request carries no identifier beyond the product version in the User-Agent.
/// </summary>
public static class UpdateCheck
{
    /// <summary>The website that answers the check and holds the pages it offers; no other host is asked or offered.</summary>
    public const string Host = "www.filecat.eu";

    /// <summary>The newest stable release, read by a build whose version has no prerelease label.</summary>
    public const string StableChannel = "https://www.filecat.eu/update/v1/stable.json";

    /// <summary>The newest release of any kind, read by a build whose version has a prerelease label.</summary>
    public const string PreviewChannel = "https://www.filecat.eu/update/v1/preview.json";

    /// <summary>The website's list of every release: offered when an answer names no page of a release there.</summary>
    public const string ReleasesPage = "https://www.filecat.eu/releases/";

    /// <summary>The one format this FileCat reads, as an answer's "schema" names it.</summary>
    public const string Schema = "filecat-update/1";

    /// <summary>
    /// What any check that did not complete says: no answer, an error status (404 included), a redirect off the website,
    /// too long an answer or too long a wait, or an answer that is not the documented file. It never says that no release
    /// exists: a missing or unreadable answer says nothing about the releases.
    /// </summary>
    public const string CouldNotCheck =
        "The update check could not be completed. FileCat's releases are listed at https://www.filecat.eu/releases/.";

    /// <summary>The most of an answer read; the file is a few hundred bytes.</summary>
    internal const int MaxAnswerBytes = 64 << 10;

    /// <summary>Redirects followed, each only to an https address on <see cref="Host"/>.</summary>
    internal const int MaxRedirects = 3;

    /// <summary>
    /// The whole check, headers and body. Proxy discovery can be slow on an otherwise reachable machine; the check runs in
    /// the background, so that path has time to complete while the deadline stays finite.
    /// </summary>
    internal static readonly TimeSpan Deadline = TimeSpan.FromSeconds(20);

    public sealed record Result(bool Newer, string Current, string? Latest, string? Url, string? Error);

    public static string CurrentVersion
    {
        get
        {
            var v = typeof(UpdateCheck).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? typeof(UpdateCheck).Assembly.GetName().Version?.ToString() ?? "0.0.0";
            int plus = v.IndexOf('+');
            return plus >= 0 ? v[..plus] : v;
        }
    }

    /// <summary>Tests stand in for the network check, so no request leaves the test host.</summary>
    internal static Func<CancellationToken, Task<Result>>? CheckForTests { get; set; }

    /// <summary>
    /// At startup, unless the user turned it off or the last check finished less than a day ago. Never in an administrator
    /// window or a root FileCat: such a process starts from default settings and saves none, so it cannot see whether the
    /// user turned the check off, and it checked at every start (I670). Help → Check for updates still asks when chosen.
    /// </summary>
    public static async Task<Result?> RunScheduledAsync(AppSettings settings, Action save, CancellationToken ct = default)
    {
        if (ProcessAuthority.IsElevatedOrRoot) return null;
        if (!settings.CheckForUpdates) return null;
        if (settings.LastUpdateCheckUtc is { } last && DateTime.UtcNow - last < TimeSpan.FromHours(24)) return null;
        // Keep network I/O and bounded JSON parsing off the UI thread at startup.
        var check = CheckForTests ?? CheckAsync;
        var result = await Task.Run(() => check(ct));
        if (ct.IsCancellationRequested || !settings.CheckForUpdates) return null;
        settings.LastUpdateCheckUtc = DateTime.UtcNow;
        save();
        return result;
    }

    /// <summary>A skip affects the automatic prompt for one exact release, not future releases or manual checks.</summary>
    public static bool ShouldOfferOnStartup(AppSettings settings, Result? result) =>
        settings.CheckForUpdates && result is { Newer: true, Latest: not null, Url: not null } &&
        !string.Equals(settings.SkippedUpdateVersion, result.Latest, StringComparison.OrdinalIgnoreCase);

    public static Task<Result> CheckAsync(CancellationToken ct = default)
    {
        var current = CurrentVersion;
        return CheckAsync(current, new Uri(ChannelFor(current)), CreateHandler(), Deadline, ct);
    }

    /// <summary>
    /// The transport: the system proxy as before, no cookies, no decompression, and no redirect followed by itself; the
    /// check decides each redirect (<see cref="IsWebsiteAddress"/>).
    /// </summary>
    internal static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.None,
    };

    /// <summary>
    /// One check: a GET of <paramref name="channel"/>, following at most <see cref="MaxRedirects"/> redirects and only to
    /// https addresses on the website, then at most <see cref="MaxAnswerBytes"/> of a success's body, all within
    /// <paramref name="deadline"/>. Anything else ends the check unfinished, with <see cref="CouldNotCheck"/>.
    /// </summary>
    internal static async Task<Result> CheckAsync(string current, Uri channel, HttpMessageHandler handler, TimeSpan deadline,
        CancellationToken ct)
    {
        try
        {
            // ResponseHeadersRead ends HttpClient's own timeout at the headers, and it has none here: the linked token
            // bounds the whole check, a stalled or trickling body included.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(deadline);
            using var http = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
            var address = channel;
            for (int redirects = 0; ; redirects++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, address);
                request.Headers.UserAgent.Add(new ProductInfoHeaderValue("FileCat", current));
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (IsRedirect(response.StatusCode))
                {
                    if (redirects == MaxRedirects) return Unfinished(current, "too many redirects");
                    if (response.Headers.Location is not { } location || !Uri.TryCreate(address, location, out var next) ||
                        !IsWebsiteAddress(next))
                        return Unfinished(current, "a redirect away from " + Host);
                    address = next;
                    continue;
                }
                if (!response.IsSuccessStatusCode) return Unfinished(current, "HTTP " + (int)response.StatusCode);
                if (response.Content.Headers.ContentLength > MaxAnswerBytes) return Unfinished(current, "an answer over 64 KiB");
                var answer = await ReadAnswerAsync(response.Content, timeout.Token);
                if (answer is null) return Unfinished(current, "an answer over 64 KiB");
                var result = Interpret(current, answer);
                if (result.Latest is null) return Unfinished(current, "an answer that is not the update file");
                AppLog.Info("Update check completed.");
                return result;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or InvalidOperationException)
        {
            return Unfinished(current, ex.GetType().Name);
        }
    }

    /// <summary>An answer's bytes, or null once it runs past <see cref="MaxAnswerBytes"/>.</summary>
    private static async Task<byte[]?> ReadAnswerAsync(HttpContent content, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct);
        var buffer = new byte[MaxAnswerBytes + 1];
        int length = 0;
        for (int n; (n = await stream.ReadAsync(buffer.AsMemory(length), ct)) > 0;)
            if ((length += n) > MaxAnswerBytes) return null;
        return buffer[..length];
    }

    private static bool IsRedirect(HttpStatusCode status) => status is HttpStatusCode.MovedPermanently or HttpStatusCode.Found
        or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    /// <summary>The log names why, never the answer's own text; the user sees only <see cref="CouldNotCheck"/>.</summary>
    private static Result Unfinished(string current, string why)
    {
        AppLog.Info("Update check failed: " + why);
        return new Result(false, current, null, null, CouldNotCheck);
    }

    /// <summary>Which file a build reads: one whose version has a prerelease label reads preview.json, any other stable.json.</summary>
    internal static string ChannelFor(string current) =>
        ReleaseVersion.TryParse(current, out _, out var preRelease) && preRelease is not null ? PreviewChannel : StableChannel;

    /// <summary>
    /// A source build ("1.0.0-dev": a prerelease with a "dev" identifier) has no release identity. A published release must
    /// not be advertised as its upgrade merely because its version sorts after "dev"; nor may the manual check call this
    /// development build "the latest release".
    /// </summary>
    internal static bool IsDevelopmentBuild(string current) =>
        ReleaseVersion.TryParse(current, out _, out var preRelease) &&
        preRelease?.Split('.').Contains("dev", StringComparer.OrdinalIgnoreCase) == true;

    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    /// <summary>
    /// What an answer says, believed only as far as it is the documented file (V23 B13): exactly this schema, a version
    /// that reads as one, and a page among the website's releases; any other page is replaced by the releases page. The
    /// answer travels over TLS from the website, but a proxy that inspects traffic, or a compromise there, must not get its
    /// text shown as a version or its address (another site, or a local program) opened. Unknown properties are ignored;
    /// a repeated one, or anything after the object, makes the answer unreadable.
    /// </summary>
    internal static Result Interpret(string current, ReadOnlyMemory<byte> json)
    {
        string? version, page;
        try
        {
            if (json.Span.StartsWith(Utf8Bom)) json = json[Utf8Bom.Length..];
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schema", out var schema) ||
                schema.ValueKind != JsonValueKind.String || !schema.ValueEquals(Schema))
                return Unreadable(current);
            version = StringProperty(root, "version");
            page = StringProperty(root, "page");
        }
        // Invalid UTF-8 inside a string surfaces only when the string is read.
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return Unreadable(current); }
        if (version is null || page is null || !IsPlainVersion(version)) return Unreadable(current);
        if (IsDevelopmentBuild(current))
            return new Result(false, current, version, null,
                $"This is a development build ({current}); the latest published release is {version}.");
        return new Result(ReleaseVersion.IsNewer(current, version), current, version, ReleasePage(page) ?? ReleasesPage, null);
    }

    private static Result Unreadable(string current) => new(false, current, null, null, CouldNotCheck);

    private static string? StringProperty(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>A version as the file writes it ("1.1.0", "1.2.0-preview.1"): a release tag without its "v", and no build metadata.</summary>
    internal static bool IsPlainVersion(string version) =>
        version.Length > 0 && char.IsAsciiDigit(version[0]) && ReleaseVersion.IsReleaseTag(version);

    /// <summary>https on the default port, the website's own host, and no user name: where the check may go, redirects included.</summary>
    internal static bool IsWebsiteAddress(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        string.Equals(uri.Host, Host, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The page an answer names, as an address on the website under /releases/, or null. Dot segments are already gone
    /// ("%2e%2e" included), and the path must have no escapes left: a server may decode one ("..%2F") into a way out of
    /// /releases/ that the address does not show. The page is handed on as .NET wrote it back, so the browser opens the
    /// address that was checked.
    /// </summary>
    internal static string? ReleasePage(string? page) =>
        Uri.TryCreate(page, UriKind.Absolute, out var uri) && IsWebsiteAddress(uri) &&
        uri.AbsolutePath.StartsWith("/releases/", StringComparison.Ordinal) && !uri.AbsolutePath.Contains('%')
            ? uri.AbsoluteUri : null;
}
