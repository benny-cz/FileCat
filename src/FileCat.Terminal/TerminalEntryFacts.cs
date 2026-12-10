using FileCat.Core.FileSystem;

namespace FileCat.Terminal;

/// <summary>What <c>ls -lF</c> shows of one listed item: its type, permission bits, owner and group, and link target.</summary>
/// <param name="Type">d directory, l link, p FIFO, s socket, c character device, b block device, - regular file.</param>
internal sealed record TerminalEntryFacts(char Type, uint Mode, string Owner, string? LinkTarget)
{
    /// <summary>A link whose target is not there (ls's orphan), read after the facts on the target's own lane: a frame
    /// checks nothing itself, and the facts never wait for a target.</summary>
    internal bool TargetMissing { get; init; }

    /// <summary>A link that leads to a folder (LS_COLORS' ln=target colors it as one), read as <see cref="TargetMissing"/> is.</summary>
    internal bool TargetIsDirectory { get; init; }

    /// <summary>ls -F's marker, kept without color: / directory, @ link, | FIFO, = socket, * executable file.</summary>
    internal string Marker => Type switch
    {
        'd' => "/",
        'l' => "@",
        'p' => "|",
        's' => "=",
        '-' when (Mode & 0x49) != 0 => "*",
        _ => "",
    };

    /// <summary>The ls -l mode text, such as drwxr-x--- or -rwsr-xr-t.</summary>
    internal string ModeText
    {
        get
        {
            Span<char> text = stackalloc char[10];
            text[0] = Type;
            ReadOnlySpan<char> rwx = "rwxrwxrwx";
            for (int i = 0; i < 9; i++) text[1 + i] = (Mode & (1u << (8 - i))) != 0 ? rwx[i] : '-';
            if ((Mode & 0x800) != 0) text[3] = text[3] == 'x' ? 's' : 'S'; // set-user-ID
            if ((Mode & 0x400) != 0) text[6] = text[6] == 'x' ? 's' : 'S'; // set-group-ID
            if ((Mode & 0x200) != 0) text[9] = text[9] == 'x' ? 't' : 'T'; // sticky
            return new string(text);
        }
    }

    /// <summary>The item itself, never what a link points to; null when it cannot be read (it vanished, or no access).</summary>
    internal static TerminalEntryFacts? Read(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var info = new FileInfo(path);
                if (!info.Exists && !Directory.Exists(path)) return null;
                var attributes = File.GetAttributes(path);
                bool link = (attributes & FileAttributes.ReparsePoint) != 0;
                char kind = link ? 'l' : (attributes & FileAttributes.Directory) != 0 ? 'd' : '-';
                return new TerminalEntryFacts(kind, 0, "", link ? info.LinkTarget : null);
            }
            if (UnixFiles.Stat(path) is not { } stat) return null;
            char type = stat.FileType switch
            {
                0x4000 => 'd', 0xA000 => 'l', 0x1000 => 'p', 0xC000 => 's', 0x2000 => 'c', 0x6000 => 'b', _ => '-',
            };
            string owner = UnixPermissions.UserName(stat.Owner) + ":" + UnixPermissions.GroupName(stat.Group);
            return new TerminalEntryFacts(type, stat.Mode, owner, type == 'l' ? new FileInfo(path).LinkTarget : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Where a link leads, following every link on the way: whether nothing is there, and whether it is a folder. It can
    /// block on a mount that stopped answering, so the session reads it on the target's own lane, never in a frame and
    /// never in the facts batch.
    /// </summary>
    internal static (bool Missing, bool Directory) TargetState(string target)
    {
        try
        {
            bool missing = !Path.Exists(target);
            return (missing, !missing && Directory.Exists(target));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return (true, false);
        }
    }
}
