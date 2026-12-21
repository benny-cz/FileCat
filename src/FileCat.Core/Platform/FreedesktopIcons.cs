using System.Buffers;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using FileCat.Core.FileSystem;

namespace FileCat.Core.Platform;

/// <summary>
/// Icons from the desktop's icon theme on Linux and other freedesktop systems (Icon Theme and Shared MIME-info
/// specifications): a file's type from its name, the type's icon names with their generic fallbacks, the user's special
/// folders, and the file of the best size in the current theme, the themes it inherits, and hicolor. Pictures are drawn
/// by gdk-pixbuf, which reads PNG and SVG on practically every Linux desktop.
/// </summary>
public sealed class FreedesktopIcons
{
    private const int MaxThemeSettingCharacters = 16 * 1024;
    private const int MaxThemeInputBytes = 8 * 1024 * 1024;
    private const int MaxThemeLineBytes = 64 * 1024;
    private sealed record ThemeDirectory(string Path, int Size, int Scale, string Type, int MinSize, int MaxSize, int Threshold);

    private sealed class Theme
    {
        public required string Name { get; init; }
        public required List<string> Inherits { get; init; }
        // Icon name → the directories that hold it, with the file's extension.
        public required Dictionary<string, List<(ThemeDirectory Directory, string File)>> Icons { get; init; }
    }

    private readonly Dictionary<string, Theme?> _themes = new(StringComparer.Ordinal);
    private readonly List<string> _baseDirectories;
    private readonly Dictionary<string, (int Weight, string Mime)> _byExtension = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (int Weight, string Mime)> _byExtensionCaseSensitive = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _byName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _mimeIcons = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _genericIcons = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _specialFolders = new(StringComparer.Ordinal);
    private readonly object _lock = new();

    public string ThemeName { get; }

    private FreedesktopIcons(string theme, List<string> baseDirectories)
    {
        ThemeName = theme;
        _baseDirectories = baseDirectories;
    }

    /// <summary>The desktop's icons; null where there is no freedesktop icon theme (Windows, macOS).</summary>
    public static FreedesktopIcons? TryCreate(string? theme = null)
    {
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) return null;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } dh ? dh : Path.Combine(home, ".local", "share");
        var dataDirs = (Environment.GetEnvironmentVariable("XDG_DATA_DIRS") is { Length: > 0 } dd ? dd : "/usr/local/share:/usr/share").Split(':', StringSplitOptions.RemoveEmptyEntries);
        var bases = new List<string> { Path.Combine(dataHome, "icons"), Path.Combine(home, ".icons") };
        bases.AddRange(dataDirs.Select(d => Path.Combine(d, "icons")));
        bases.Add("/usr/share/pixmaps");
        bases = bases.Where(Directory.Exists).Distinct().ToList();
        if (bases.Count == 0) return null;
        var icons = new FreedesktopIcons(theme ?? DetectTheme(bases), bases);
        foreach (var dir in dataDirs.Reverse().Append(dataHome)) icons.ReadMimeDatabase(Path.Combine(dir, "mime"));
        icons.ReadUserDirectories(home);
        return icons;
    }

    // ---- The current theme ---------------------------------------------------------------------------------

    /// <summary>The icon theme the desktop uses (GNOME, KDE, or GTK settings), else Adwaita, else hicolor.</summary>
    private static string DetectTheme(List<string> bases)
    {
        bool Exists(string? name) => name is { Length: > 0 } && bases.Any(b => File.Exists(Path.Combine(b, name, "index.theme")));
        if (Environment.GetEnvironmentVariable("FILECAT_ICON_THEME") is { } forced && Exists(forced)) return forced;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } ch ? ch : Path.Combine(home, ".config");
        bool kde = (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "").Contains("KDE", StringComparison.OrdinalIgnoreCase);
        var candidates = new List<Func<string?>>
        {
            () => IniValue(Path.Combine(config, "kdeglobals"), "Icons", "Theme"),
            () => Gsettings("org.gnome.desktop.interface", "icon-theme"),
            () => IniValue(Path.Combine(config, "gtk-4.0", "settings.ini"), "Settings", "gtk-icon-theme-name"),
            () => IniValue(Path.Combine(config, "gtk-3.0", "settings.ini"), "Settings", "gtk-icon-theme-name"),
        };
        if (!kde) (candidates[0], candidates[1]) = (candidates[1], candidates[0]);
        foreach (var candidate in candidates)
        {
            var name = candidate();
            if (Exists(name)) return name!;
        }
        return Exists("Adwaita") ? "Adwaita" : "hicolor";
    }

    private static string? Gsettings(string schema, string key)
    {
        string? tool = SystemPrograms.Find("gsettings");
        return tool is null ? null : QueryGsettings(tool, schema, key, 2000);
    }

    /// <summary>
    /// Stopwatch timestamps of one helper run, for tests: the helper started (its start returned), the wait for its exit
    /// ended (it exited or the deadline passed), and the call let it go (a helper still running was handed to its stop,
    /// or it was already gone). Zero: not reached.
    /// </summary>
    internal readonly record struct HelperTimes(long Started, long WaitEnded, long Stopped);

    internal static string? QueryGsettings(string tool, string schema, string key, int timeoutMilliseconds)
        => QueryGsettings(tool, schema, key, timeoutMilliseconds, out _, out _);

    /// <param name="stopped">
    /// Completes once a helper still running at the deadline has been killed with its descendants and reaped; already
    /// complete when there was none.
    /// </param>
    internal static string? QueryGsettings(string tool, string schema, string key, int timeoutMilliseconds,
        out HelperTimes times, out Task stopped)
    {
        times = default;
        stopped = Task.CompletedTask;
        Process? p = null;
        try
        {
            p = Process.Start(new ProcessStartInfo(tool, ["get", schema, key])
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            if (p is null) return null;
            long started = Stopwatch.GetTimestamp(), waitEnded = 0;
            // Begin draining immediately. Waiting for exit before starting the read can leave a
            // normally finished helper's short output queued behind a busy test/UI thread pool.
            using var outputDeadline = new CancellationTokenSource();
            var output = ReadThemeSettingAsync(p.StandardOutput, outputDeadline.Token);
            _ = output.ContinueWith(static task => _ = task.Exception,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
            try
            {
                // Reading to EOF first makes the advertised exit timeout ineffective when the helper stalls.
                // A noisy helper can instead fill either pipe: the exit wait still ends at the deadline.
                bool exited = p.WaitForExit(timeoutMilliseconds);
                waitEnded = Stopwatch.GetTimestamp();
                if (!exited || p.ExitCode != 0) return null;
                // An exited helper may have left stdout open in another process. Give an already
                // running read a bounded finish window even on a heavily loaded desktop.
                outputDeadline.CancelAfter(TimeSpan.FromSeconds(1));
                return output.GetAwaiter().GetResult().Trim().Trim('\'', '"');
            }
            finally
            {
                outputDeadline.Cancel();
                if (!p.HasExited)
                {
                    // Finding the helper's descendants reads every process's entries in /proc, which a loaded system
                    // once held for 9 s (R3-9). App startup waits for this call, so the tree is stopped apart from it.
                    stopped = StopHelperTree(p);
                    p = null;
                }
                times = new HelperTimes(started, waitEnded, Stopwatch.GetTimestamp());
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or OperationCanceledException or AggregateException)
        {
            return null;
        }
        finally { p?.Dispose(); }
    }

    /// <summary>Kills a stalled helper with its descendants and reaps it, on its own thread, then releases it.</summary>
    private static Task StopHelperTree(Process helper) => Task.Factory.StartNew(() =>
    {
        try { helper.Kill(entireProcessTree: true); helper.WaitForExit(500); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        finally { helper.Dispose(); }
    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static async Task<string> ReadThemeSettingAsync(StreamReader reader, CancellationToken ct)
    {
        var text = new System.Text.StringBuilder();
        char[] buffer = new char[4096];
        while (true)
        {
            int read = await reader.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
            if (read == 0) return text.ToString();
            if (read > MaxThemeSettingCharacters - text.Length)
                throw new IOException("Theme setting helper output exceeded the budget.");
            text.Append(buffer, 0, read);
        }
    }

    private static string? IniValue(string file, string section, string key)
    {
        try
        {
            if (!File.Exists(file)) return null;
            bool inSection = false;
            foreach (var raw in ReadThemeLines(file))
            {
                var line = raw.Trim();
                if (line.StartsWith('[')) inSection = line.Equals("[" + section + "]", StringComparison.OrdinalIgnoreCase);
                else if (inSection && line.StartsWith(key, StringComparison.Ordinal) && line.IndexOf('=') is var eq and > 0 && line[..eq].Trim() == key)
                    return line[(eq + 1)..].Trim();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    // ---- Types ----------------------------------------------------------------------------------------------

    private void ReadMimeDatabase(string mimeDir)
    {
        try
        {
            string globs = Path.Combine(mimeDir, "globs2");
            if (File.Exists(globs))
            {
                foreach (var line in ReadThemeLines(globs))
                {
                    if (line.Length == 0 || line[0] == '#') continue;
                    var parts = line.Split(':');
                    if (parts.Length < 3 || !int.TryParse(parts[0], out int weight)) continue;
                    string mime = parts[1], glob = parts[2];
                    bool caseSensitive = parts.Length > 3 && parts[3].Split(',').Contains("cs");
                    if (glob.StartsWith("*.", StringComparison.Ordinal) && glob.IndexOfAny(['*', '?', '['], 2) < 0)
                    {
                        string ext = glob[2..];
                        var map = caseSensitive ? _byExtensionCaseSensitive : _byExtension;
                        if (!caseSensitive) ext = ext.ToLowerInvariant();
                        if (!map.TryGetValue(ext, out var existing) || existing.Weight < weight) map[ext] = (weight, mime);
                    }
                    else if (glob.IndexOfAny(['*', '?', '[']) < 0)
                    {
                        _byName.TryAdd(glob, mime);
                    }
                }
            }
            ReadPairs(Path.Combine(mimeDir, "icons"), _mimeIcons);
            ReadPairs(Path.Combine(mimeDir, "generic-icons"), _genericIcons);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void ReadPairs(string file, Dictionary<string, string> map)
    {
        if (!File.Exists(file)) return;
        foreach (var line in ReadThemeLines(file))
        {
            int colon = line.IndexOf(':');
            if (colon > 0) map[line[..colon]] = line[(colon + 1)..].Trim();
        }
    }

    /// <summary>The type of a file by its name (longest extension first: "archive.tar.gz" is a compressed tar).</summary>
    public string? MimeType(string fileName)
    {
        if (_byName.TryGetValue(fileName, out var named)) return named;
        for (int dot = fileName.IndexOf('.', 1); dot > 0 && dot < fileName.Length - 1; dot = fileName.IndexOf('.', dot + 1))
        {
            string ext = fileName[(dot + 1)..];
            if (_byExtensionCaseSensitive.TryGetValue(ext, out var cs)) return cs.Mime;
            if (_byExtension.TryGetValue(ext.ToLowerInvariant(), out var ci)) return ci.Mime;
        }
        return null;
    }

    /// <summary>Icon names for a file, most specific first: its type's icon, the type's generic icon, then a plain file.</summary>
    public IReadOnlyList<string> NamesForFile(string fileName, bool executable)
    {
        var names = new List<string>(4);
        if (MimeType(fileName) is { } mime)
        {
            names.Add(_mimeIcons.TryGetValue(mime, out var icon) ? icon : mime.Replace('/', '-'));
            int slash = mime.IndexOf('/');
            names.Add(_genericIcons.TryGetValue(mime, out var generic) ? generic : mime[..slash] + "-x-generic");
        }
        if (executable) names.Add("application-x-executable");
        names.Add("text-x-generic");
        names.Add("unknown");
        return names;
    }

    // ---- Special folders -----------------------------------------------------------------------------------

    private void ReadUserDirectories(string home)
    {
        _specialFolders[home.TrimEnd('/')] = "user-home";
        string config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } ch ? ch : Path.Combine(home, ".config");
        string file = Path.Combine(config, "user-dirs.dirs");
        var icons = new Dictionary<string, string>
        {
            ["XDG_DESKTOP_DIR"] = "user-desktop", ["XDG_DOCUMENTS_DIR"] = "folder-documents", ["XDG_DOWNLOAD_DIR"] = "folder-download",
            ["XDG_MUSIC_DIR"] = "folder-music", ["XDG_PICTURES_DIR"] = "folder-pictures", ["XDG_VIDEOS_DIR"] = "folder-videos",
            ["XDG_PUBLICSHARE_DIR"] = "folder-publicshare", ["XDG_TEMPLATES_DIR"] = "folder-templates",
        };
        try
        {
            if (!File.Exists(file)) return;
            foreach (var raw in ReadThemeLines(file))
            {
                int eq = raw.IndexOf('=');
                if (eq <= 0 || !icons.TryGetValue(raw[..eq].Trim(), out var icon)) continue;
                string path = raw[(eq + 1)..].Trim().Trim('"').Replace("$HOME", home, StringComparison.Ordinal).TrimEnd('/');
                if (path.Length > 0 && path != home.TrimEnd('/')) _specialFolders[path] = icon;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The icon name of the user's home or a special folder (Documents, Downloads, …) at this path, if it is one.</summary>
    public string? SpecialFolder(string path) => _specialFolders.GetValueOrDefault(path.TrimEnd('/'));

    // ---- Finding the file ----------------------------------------------------------------------------------

    /// <summary>The best file for the first of <paramref name="names"/> the theme chain has, at <paramref name="size"/> pixels.</summary>
    public string? Find(IReadOnlyList<string> names, int size)
    {
        lock (_lock)
        {
            var visited = new HashSet<string>(StringComparer.Ordinal);
            foreach (var theme in Chain(ThemeName, visited).Append("hicolor"))
            {
                if (Load(theme) is not { } t) continue;
                foreach (var name in names)
                    if (Best(t, name, size) is { } file) return file;
            }
            foreach (var name in names)
            {
                foreach (var ext in new[] { ".png", ".svg" })
                {
                    string pixmap = Path.Combine("/usr/share/pixmaps", name + ext);
                    if (File.Exists(pixmap)) return pixmap;
                }
            }
            // Last, as GTK does, the symbolic variants: adwaita-icon-theme 41 and later ship only those for many types
            // (release issue I27). They are drawn in one color, which the caller sets to the text's (IsSymbolic).
            foreach (var theme in Chain(ThemeName, new HashSet<string>(StringComparer.Ordinal)).Append("hicolor"))
            {
                if (Load(theme) is not { } t) continue;
                foreach (var name in names)
                    if (Best(t, name + "-symbolic", size) is { } file) return file;
            }
            return null;
        }
    }

    /// <summary>Whether a found icon is a symbolic one, meant to be drawn in the text's color.</summary>
    public static bool IsSymbolic(string file) => Path.GetFileNameWithoutExtension(file).EndsWith("-symbolic", StringComparison.Ordinal);

    /// <summary>Tests: icons from <paramref name="baseDirectories"/> with <paramref name="theme"/> as the desktop's theme.</summary>
    internal static FreedesktopIcons ForTests(string theme, params string[] baseDirectories) => new(theme, [.. baseDirectories]);

    private IEnumerable<string> Chain(string theme, HashSet<string> visited)
    {
        if (!visited.Add(theme)) yield break;
        yield return theme;
        if (Load(theme) is not { } t) yield break;
        foreach (var parent in t.Inherits)
            foreach (var inherited in Chain(parent, visited))
                yield return inherited;
    }

    private static string? Best(Theme theme, string name, int size)
    {
        if (!theme.Icons.TryGetValue(name, out var candidates)) return null;
        string? best = null;
        int bestDistance = int.MaxValue;
        foreach (var (dir, file) in candidates)
        {
            if (dir.Scale != 1) continue;
            int distance = Distance(dir, size);
            // A bitmap of the exact size beats a scalable picture, which beats scaling a bitmap.
            if (distance == 0 && dir.Type != "Scalable") return file;
            int rank = distance * 2 + (dir.Type == "Scalable" ? 0 : 1);
            if (rank < bestDistance)
            {
                bestDistance = rank;
                best = file;
            }
        }
        return best;
    }

    private static int Distance(ThemeDirectory dir, int size) => dir.Type switch
    {
        "Fixed" => Math.Abs(dir.Size - size),
        "Scalable" => size < dir.MinSize ? dir.MinSize - size : size > dir.MaxSize ? size - dir.MaxSize : 0,
        _ => size < dir.Size - dir.Threshold ? dir.MinSize - size : size > dir.Size + dir.Threshold ? size - dir.MaxSize : 0,
    };

    private Theme? Load(string name)
    {
        if (_themes.TryGetValue(name, out var cached)) return cached;
        Theme? theme = null;
        var roots = _baseDirectories.Select(b => Path.Combine(b, name)).Where(Directory.Exists).ToList();
        string? index = roots.Select(r => Path.Combine(r, "index.theme")).FirstOrDefault(File.Exists);
        if (index is not null)
        {
            var sections = ParseIni(index);
            var main = sections.GetValueOrDefault("Icon Theme") ?? [];
            var directories = (main.GetValueOrDefault("Directories") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Concat((main.GetValueOrDefault("ScaledDirectories") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            var icons = new Dictionary<string, List<(ThemeDirectory, string)>>(StringComparer.Ordinal);
            foreach (var d in directories.Distinct())
            {
                if (!sections.TryGetValue(d, out var s) || !int.TryParse(s.GetValueOrDefault("Size"), out int size)) continue;
                int Int(string key, int fallback) => int.TryParse(s.GetValueOrDefault(key), out int v) ? v : fallback;
                var dir = new ThemeDirectory(d, size, Int("Scale", 1), s.GetValueOrDefault("Type") ?? "Threshold", Int("MinSize", size), Int("MaxSize", size), Int("Threshold", 2));
                foreach (var root in roots)
                {
                    string full = Path.Combine(root, d);
                    if (!Directory.Exists(full)) continue;
                    try
                    {
                        foreach (var file in Directory.EnumerateFiles(full))
                        {
                            string ext = Path.GetExtension(file);
                            if (ext is not (".png" or ".svg")) continue;
                            string iconName = Path.GetFileNameWithoutExtension(file);
                            if (!icons.TryGetValue(iconName, out var list)) icons[iconName] = list = [];
                            list.Add((dir, file));
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
            var inherits = (main.GetValueOrDefault("Inherits") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            theme = new Theme { Name = name, Inherits = inherits, Icons = icons };
        }
        _themes[name] = theme;
        return theme;
    }

    private static Dictionary<string, Dictionary<string, string>> ParseIni(string file)
    {
        var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        Dictionary<string, string>? current = null;
        try
        {
            foreach (var raw in ReadThemeLines(file))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                if (line[0] == '[' && line[^1] == ']')
                {
                    string name = line[1..^1];
                    if (!sections.TryGetValue(name, out current)) sections[name] = current = new Dictionary<string, string>(StringComparer.Ordinal);
                    continue;
                }
                int eq = line.IndexOf('=');
                if (current is not null && eq > 0) current[line[..eq].Trim()] = line[(eq + 1)..].Trim();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return sections;
    }

    /// <summary>Desktop configuration is data, never an unbounded or blocking input to icon lookup.</summary>
    private static IEnumerable<string> ReadThemeLines(string path)
    {
        using var input = OperatingSystem.IsWindows()
            ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024)
            : new FileStream(UnixFiles.OpenRegularFileForRead(path), FileAccess.Read, 64 * 1024);
        if (input.Length > MaxThemeInputBytes) throw new IOException("Desktop icon configuration exceeds its input limit.");
        var chunk = new byte[64 * 1024];
        var line = new ArrayBufferWriter<byte>(1024);
        bool discard = false, first = true;
        long total = 0;
        int read;
        while ((read = input.Read(chunk)) != 0)
        {
            total += read;
            if (total > MaxThemeInputBytes) throw new IOException("Desktop icon configuration grew beyond its input limit.");
            for (int i = 0; i < read; i++)
            {
                byte value = chunk[i];
                if (value == (byte)'\n')
                {
                    if (!discard) yield return DecodeThemeLine(line, first);
                    first = false;
                    discard = false;
                    line.Clear();
                }
                else if (!discard)
                {
                    if (line.WrittenCount == MaxThemeLineBytes)
                    {
                        discard = true;
                        line.Clear();
                    }
                    else
                    {
                        line.GetSpan(1)[0] = value;
                        line.Advance(1);
                    }
                }
            }
        }
        if (!discard && line.WrittenCount != 0) yield return DecodeThemeLine(line, first);
    }

    private static string DecodeThemeLine(ArrayBufferWriter<byte> line, bool first)
    {
        ReadOnlySpan<byte> bytes = line.WrittenSpan;
        if (bytes.Length > 0 && bytes[^1] == (byte)'\r') bytes = bytes[..^1];
        if (first && bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            bytes = bytes[3..];
        return Encoding.UTF8.GetString(bytes);
    }

    // ---- Drawing -------------------------------------------------------------------------------------------

    private static readonly Lazy<bool> PixbufAvailable = new(() =>
    {
        try { return NativeLibrary.TryLoad("libgdk_pixbuf-2.0.so.0", out _); }
        catch (Exception) { return false; }
    });

    /// <summary>
    /// Draws an icon file (PNG or SVG) at <paramref name="size"/> pixels as straight BGRA, through gdk-pixbuf.
    /// False when it cannot (no gdk-pixbuf, an unreadable file).
    /// </summary>
    public static unsafe bool TryRender(string file, int size, out int width, out int height, out byte[] bgra)
    {
        width = height = 0;
        bgra = [];
        if (!PixbufAvailable.Value) return false;
        nint error = 0;
        nint pixbuf = gdk_pixbuf_new_from_file_at_size(file, size, size, &error);
        if (pixbuf == 0)
        {
            if (error != 0) g_error_free(error);
            return false;
        }
        try
        {
            int w = gdk_pixbuf_get_width(pixbuf), h = gdk_pixbuf_get_height(pixbuf), stride = gdk_pixbuf_get_rowstride(pixbuf), channels = gdk_pixbuf_get_n_channels(pixbuf);
            if (w <= 0 || h <= 0 || w > 1024 || h > 1024 || channels is not (3 or 4) || gdk_pixbuf_get_bits_per_sample(pixbuf) != 8) return false;
            byte* pixels = gdk_pixbuf_get_pixels(pixbuf);
            var result = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
            {
                byte* row = pixels + (long)y * stride;
                for (int x = 0; x < w; x++)
                {
                    int o = (y * w + x) * 4;
                    result[o] = row[x * channels + 2];
                    result[o + 1] = row[x * channels + 1];
                    result[o + 2] = row[x * channels];
                    result[o + 3] = channels == 4 ? row[x * channels + 3] : (byte)255;
                }
            }
            (width, height, bgra) = (w, h, result);
            return true;
        }
        finally
        {
            g_object_unref(pixbuf);
        }
    }

    [DllImport("libgdk_pixbuf-2.0.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern unsafe nint gdk_pixbuf_new_from_file_at_size([MarshalAs(UnmanagedType.LPUTF8Str)] string filename, int width, int height, nint* error);

    [DllImport("libgdk_pixbuf-2.0.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int gdk_pixbuf_get_width(nint pixbuf);

    [DllImport("libgdk_pixbuf-2.0.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int gdk_pixbuf_get_height(nint pixbuf);

    [DllImport("libgdk_pixbuf-2.0.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int gdk_pixbuf_get_rowstride(nint pixbuf);

    [DllImport("libgdk_pixbuf-2.0.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int gdk_pixbuf_get_n_channels(nint pixbuf);

    [DllImport("libgdk_pixbuf-2.0.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int gdk_pixbuf_get_bits_per_sample(nint pixbuf);

    [DllImport("libgdk_pixbuf-2.0.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern unsafe byte* gdk_pixbuf_get_pixels(nint pixbuf);

    [DllImport("libgobject-2.0.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern void g_object_unref(nint instance);

    [DllImport("libglib-2.0.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern void g_error_free(nint error);
}
