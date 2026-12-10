using System.Text;
using System.Runtime.InteropServices;
using FileCat.Core.FileSystem;
using FileCat.Core.Resources;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Content;

/// <summary>A local Markdown link that opens directly or needs an explicit, one-time path review.</summary>
public readonly record struct LinkedMarkdownTarget(string Path, bool RequiresConfirmation, string RequestAddress);

/// <summary>
/// What the viewer's page view serves (plan §16.1, D-51): the page's own bytes, and for a page on disk the files it
/// refers to in its own folder (images, style sheets, fonts), never anything outside it. Everything else, the web
/// included, is refused by the view, and scripts do not run. The page is addressed on a reserved domain
/// (<see cref="Host"/>), which never resolves, so a request that got past the view would go nowhere.
/// </summary>
public sealed class HtmlPage
{
    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int OpenUnixReadOnly(string path, int flags);

    /// <summary>A reserved name (RFC 2606): no such site exists.</summary>
    public const string Host = "filecat-page.example";

    /// <summary>The largest page, or file beside it, that is served.</summary>
    public const int MaxBytes = 64 << 20;

    private readonly IContentSource _source;
    private readonly PagedReader? _reader;
    private readonly CancellationToken _ct;
    private readonly string? _folder;
    private readonly bool _markdown;

    /// <summary>A Markdown file drawn as a page (release issue I25): its pictures load from its folder, as a page's do.</summary>
    public static HtmlPage ForMarkdown(IContentSource source, string displayName) => new(source, displayName, markdown: true);

    /// <summary>A viewer-owned Markdown page; closing the reader retires requests and retains an active source call.</summary>
    public static HtmlPage ForMarkdown(PagedReader reader, string displayName, CancellationToken ct = default) =>
        new(reader.Source, displayName, markdown: true, reader, ct);

    /// <summary>A viewer-owned page; closing the reader retires requests and retains an active source call.</summary>
    public HtmlPage(PagedReader reader, string displayName, CancellationToken ct = default) :
        this(reader.Source, displayName, markdown: false, reader, ct)
    {
    }

    public HtmlPage(IContentSource source, string displayName) : this(source, displayName, markdown: false)
    {
    }

    private HtmlPage(IContentSource source, string displayName, bool markdown, PagedReader? reader = null, CancellationToken ct = default)
    {
        _markdown = markdown;
        _source = source;
        _reader = reader;
        _ct = ct;
        string name = Path.GetFileName(displayName.TrimEnd('/', '\\'));
        Name = name.Length == 0 ? "page.html" : name;
        if (source.LocalPath is { } local)
        {
            try { _folder = Path.GetDirectoryName(Path.GetFullPath(local)); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { _folder = null; }
        }
    }

    /// <summary>The page's file name; its address is the site root plus this name.</summary>
    public string Name { get; }

    /// <summary>Whether the files beside the page are served (it is a file on disk).</summary>
    public bool ServesFolder => _folder is not null;

    public string Address => $"https://{Host}/{Uri.EscapeDataString(Name)}";

    /// <summary>Whether this is a rendered local Markdown link, including one whose target must be refused.</summary>
    public bool IsLinkedMarkdownRequest(string address) =>
        _markdown && Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.UserInfo.Length == 0 &&
        uri.IsDefaultPort &&
        ((uri.Scheme == Uri.UriSchemeHttps && string.Equals(uri.Host, Host, StringComparison.OrdinalIgnoreCase)) ||
         (uri.Scheme == "filecat" && string.Equals(uri.Host, "page", StringComparison.OrdinalIgnoreCase))) &&
        uri.AbsolutePath == "/" + Uri.EscapeDataString(Name) &&
        uri.GetComponents(UriComponents.Query, UriFormat.UriEscaped).StartsWith("filecat-open=", StringComparison.Ordinal);

    /// <summary>
    /// A rendered Markdown link asks the host to open another file in a separate viewer. Contained links open
    /// directly; a relative parent link needs a one-time confirmation of its resolved full path.
    /// </summary>
    public bool TryLinkedMarkdownTarget(string address, out LinkedMarkdownTarget target)
    {
        target = default;
        if (_folder is null || _ct.IsCancellationRequested || !IsLinkedMarkdownRequest(address)) return false;
        var uri = new Uri(address);

        const string marker = "filecat-open=";
        string query = uri.GetComponents(UriComponents.Query, UriFormat.UriEscaped);
        if (!query.StartsWith(marker, StringComparison.Ordinal) || query.Contains('&')) return false;
        string destination;
        try { destination = Uri.UnescapeDataString(query[marker.Length..]); }
        catch (UriFormatException) { return false; }
        if (!Markdown.TryLocalDestination(destination, out string relative, allowParent: true)) return false;
        bool needsReview = relative.Split('/').Contains("..");
        string full;
        try
        {
            full = Path.GetFullPath(Path.Combine(_folder, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!needsReview && !InsideLinked(full, _folder)) return false;
            string folder = ResolveLinks(_folder);
            string resolved = ResolveLinks(full);
            if ((!needsReview && !InsideLinked(resolved, folder)) || !Markdown.IsMarkdown(resolved)) return false;
            // A reviewed parent link may leave the source folder, but it cannot turn a local Windows document
            // into an implicit UNC/network request or switch drives through a symbolic link.
            if (needsReview && OperatingSystem.IsWindows() && !SameLocalDrive(resolved, folder)) return false;
            target = new LinkedMarkdownTarget(resolved, needsReview, address);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or
                                   IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Compatibility path for callers that may open only automatically approved, contained links.</summary>
    public bool TryLinkedMarkdownPath(string address, out string? path)
    {
        path = null;
        if (!TryLinkedMarkdownTarget(address, out var target) || target.RequiresConfirmation) return false;
        path = target.Path;
        return true;
    }

    private static bool SameLocalDrive(string path, string folder)
    {
        string? root = Path.GetPathRoot(path);
        return root is { Length: 3 } && char.IsLetter(root[0]) && root[1] == ':' && root[2] == '\\' &&
            string.Equals(root, Path.GetPathRoot(folder), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The bytes and type of what the page asked for at <paramref name="path"/> (the path part of an address on
    /// <see cref="Host"/>, escaped as in the address), or null when it is not served: outside the page's folder, not a
    /// file, too large, or unreadable.
    /// </summary>
    public (byte[] Bytes, string MimeType)? Resolve(string path)
    {
        try
        {
            _ct.ThrowIfCancellationRequested();
            (byte[] Bytes, string MimeType)? result = null;
            if (_reader is null) result = ResolveCore(path);
            else _reader.WithSource(_ => result = ResolveCore(path));
            _ct.ThrowIfCancellationRequested();
            return result;
        }
        catch (Exception ex) when (ex is ObjectDisposedException or OperationCanceledException) { return null; }
    }

    private (byte[] Bytes, string MimeType)? ResolveCore(string path)
    {
        string relative;
        try { relative = Uri.UnescapeDataString(path.Split('?', '#')[0]).TrimStart('/'); }
        catch (UriFormatException) { return null; }
        if (relative.Length == 0 || relative == Name) return _markdown ? Render() : Read(_source, MimeType(Name));
        if (_folder is null || relative.Contains('\0') || relative.Contains(':') && OperatingSystem.IsWindows()) return null;
        string full;
        try { full = Path.GetFullPath(Path.Combine(_folder, relative.Replace('/', Path.DirectorySeparatorChar))); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        if (!Inside(full)) return null;
        try
        {
            // Resolve the folder anchor as well: a page can itself have been opened through a directory link.
            // Every component is checked, including links in the target of another link.
            string folder = ResolveLinks(_folder);
            string resolved = ResolveLinks(full);
            if (!Inside(resolved, folder)) return null;
            using var input = OpenResource(resolved);
            if (input is null || input.Length > MaxBytes) return null;
            _ct.ThrowIfCancellationRequested();
            var bytes = new byte[checked((int)input.Length)];
            for (int read = 0; read < bytes.Length;)
            {
                _ct.ThrowIfCancellationRequested();
                int count = input.Read(bytes, read, Math.Min(64 * 1024, bytes.Length - read));
                if (count == 0) return null;
                read += count;
            }
            if (input.ReadByte() != -1) return null;
            _ct.ThrowIfCancellationRequested();
            return (bytes, MimeType(full));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }

    private static FileStream? OpenResource(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.CanSeek) return stream;
            stream.Dispose();
            return null;
        }

        // O_NONBLOCK prevents a FIFO beside the page from hanging the viewer during open. O_NOFOLLOW refuses
        // a final link swapped in after ResolveLinks; the opened descriptor supplies the actual size bound.
        int fd = OpenUnixReadOnly(path, OperatingSystem.IsMacOS()
            ? 4 | 16777216 | 256 // O_NONBLOCK | O_CLOEXEC | O_NOFOLLOW
            : LinuxResourceOpenFlags(RuntimeInformation.ProcessArchitecture));
        if (fd < 0) return null;
        var handle = new SafeFileHandle((IntPtr)fd, ownsHandle: true);
        try
        {
            var stream = new FileStream(handle, FileAccess.Read);
            if (stream.CanSeek) return stream;
            stream.Dispose();
            return null;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    /// <summary>Linux: O_RDONLY | O_NONBLOCK | O_CLOEXEC | O_NOFOLLOW. O_NOFOLLOW's value depends on the architecture (I656).</summary>
    internal static int LinuxResourceOpenFlags(Architecture architecture) =>
        0x800 | LinuxOpenFlags.CloseOnExec | LinuxOpenFlags.ForArchitecture(architecture).NoFollow;

    private bool Inside(string full) => Inside(full, _folder!);

    // A case-sensitive APFS volume is possible, even though the default Mac volume is case-insensitive.
    private static bool InsideLinked(string full, string folder) =>
        Inside(full, folder, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static bool Inside(string full, string folder)
    {
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return Inside(full, folder, comparison);
    }

    private static bool Inside(string full, string folder, StringComparison comparison)
    {
        folder = folder.EndsWith(Path.DirectorySeparatorChar) ? folder : folder + Path.DirectorySeparatorChar;
        return full.StartsWith(folder, comparison);
    }

    private static string ResolveLinks(string path)
    {
        PathUtil.RefuseAmbiguousUnixName(path);
        // Restart from the root after substituting a target, so its intermediate components are resolved too.
        // A finite bound refuses cycles and excessively long chains without recursion or unbounded work.
        for (int links = 0; links <= 40; links++)
        {
            string root = Path.GetPathRoot(path)!;
            string[] parts = path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            string current = root;
            bool followed = false;
            for (int i = 0; i < parts.Length; i++)
            {
                current = Path.Combine(current, parts[i]);
                PathUtil.RefuseAmbiguousUnixName(current);
                FileSystemInfo entry = (File.GetAttributes(current) & FileAttributes.Directory) != 0
                    ? new DirectoryInfo(current) : new FileInfo(current);
                if (entry.LinkTarget is null) continue;
                if (links == 40) throw new IOException("The page resource has too many symbolic links.");
                string target = entry.ResolveLinkTarget(returnFinalTarget: false)?.FullName
                    ?? throw new IOException("The page resource link cannot be resolved.");
                PathUtil.RefuseAmbiguousUnixName(target);
                path = Path.GetFullPath(Path.Combine(new[] { target }.Concat(parts[(i + 1)..]).ToArray()));
                followed = true;
                break;
            }
            if (!followed) return current;
        }
        throw new IOException("The page resource link cannot be resolved.");
    }

    /// <summary>The Markdown file as a page: its text decoded as the viewer decodes it, drawn, and served as HTML.</summary>
    private (byte[], string)? Render()
    {
        if (Read(_source, "text/markdown") is not { } file) return null;
        var bytes = file.Item1;
        var guess = TextDecoding.Detect(bytes.AsSpan(0, Math.Min(bytes.Length, 64 * 1024)));
        string text = guess.Encoding.GetString(bytes, guess.PreambleLength, bytes.Length - guess.PreambleLength);
        return (Encoding.UTF8.GetBytes(Markdown.ToPageCancellable(text, Name, _ct, _folder is not null)), "text/html");
    }

    private (byte[], string)? Read(IContentSource source, string mime)
    {
        try
        {
            _ct.ThrowIfCancellationRequested();
            long length = source.Length;
            if (length > MaxBytes) return null;
            using var buffer = new MemoryStream(length > 0 ? (int)length : 64 * 1024);
            var chunk = new byte[64 * 1024];
            for (long offset = 0; buffer.Length <= MaxBytes;)
            {
                _ct.ThrowIfCancellationRequested();
                int n = source.Read(offset, chunk);
                _ct.ThrowIfCancellationRequested();
                if (n <= 0) break;
                buffer.Write(chunk, 0, n);
                offset += n;
            }
            return buffer.Length > MaxBytes ? null : (buffer.ToArray(), mime);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>The type a browser expects for a file, by its extension.</summary>
    public static string MimeType(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".htm" or ".html" or ".shtml" => "text/html",
        ".xhtml" or ".xht" => "application/xhtml+xml",
        ".css" => "text/css",
        ".js" or ".mjs" => "text/javascript",
        ".json" => "application/json",
        ".xml" => "application/xml",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".avif" => "image/avif",
        ".bmp" => "image/bmp",
        ".ico" => "image/x-icon",
        ".woff" => "font/woff",
        ".woff2" => "font/woff2",
        ".ttf" => "font/ttf",
        ".otf" => "font/otf",
        ".txt" => "text/plain",
        ".mp4" => "video/mp4",
        ".webm" => "video/webm",
        ".mp3" => "audio/mpeg",
        ".ogg" => "audio/ogg",
        ".wav" => "audio/wav",
        _ => "application/octet-stream",
    };

    /// <summary>
    /// Whether a file is a web page: by its extension, or, for another name, by beginning (after a byte-order mark and
    /// white space) with a doctype or an html element.
    /// </summary>
    public static bool IsHtml(string name, ReadOnlySpan<byte> prefix)
    {
        if (Path.GetExtension(name.TrimEnd('/', '\\')).ToLowerInvariant() is ".htm" or ".html" or ".xhtml" or ".xht" or ".shtml") return true;
        if (prefix.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) prefix = prefix[3..];
        int i = 0;
        while (i < prefix.Length && prefix[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') i++;
        var start = Encoding.ASCII.GetString(prefix[i..Math.Min(prefix.Length, i + 15)]).ToLowerInvariant();
        return start.StartsWith("<!doctype html", StringComparison.Ordinal) || start.StartsWith("<html", StringComparison.Ordinal);
    }
}
