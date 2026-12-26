using System.Text;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Messages;
using Microsoft.Win32;
using FileCat.Core.Resources;

namespace FileCat.Platform.Windows;

public sealed record RegistrySearchQuery(Location Root, string Text, bool KeyNames, bool ValueNames,
    bool TypedData, byte[]? RawData, bool MatchCase, bool Recursive);

public sealed record RegistrySearchReport(int KeysVisited, int ValuesVisited, int Matches, int LinksSkipped, bool StoppedAtLimit);

/// <summary>Bounded local Registry search. It never follows link objects or expands stored strings.</summary>
public static class RegistrySearch
{
    public const int MaxKeys = 100_000;
    public const int MaxValues = 250_000;
    public const int MaxMatches = 100_000;

    public static RegistrySearchReport Run(RegistrySearchQuery q, Action<ItemRef, string> found,
        Action<LocalizedText> issue, CancellationToken ct)
    {
        if (q.Root.Scheme != Schemes.Registry || q.Root.Path.Length == 0)
            throw Fault.New<ArgumentException>(WindowsMsg.RegistrySearchNoRootText);
        if (!q.KeyNames && !q.ValueNames && !q.TypedData && q.RawData is null)
            throw Fault.New<ArgumentException>(WindowsMsg.RegistrySearchNoFieldText);
        if (q.Text.Length == 0 && q.RawData is not { Length: > 0 }) throw Fault.New<ArgumentException>(WindowsMsg.RegistrySearchNoTextText);
        var comparison = q.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        int keys = 0, values = 0, matches = 0, links = 0;
        bool limited = false;

        // Depth first, one open handle per level: each subkey is opened once, relative to its parent, both to check that
        // it is not a link and to read it. Opening every key from its hive's root cost one open per path component.
        void Visit(RegistryKey key, Location location)
        {
            ct.ThrowIfCancellationRequested();
            if (keys >= MaxKeys || values >= MaxValues || matches >= MaxMatches)
            {
                limited = true;
                return;
            }
            keys++;
            try
            {
                foreach (var valueName in RegistryRaw.ValueNames(key))
                {
                    ct.ThrowIfCancellationRequested();
                    if (values++ >= MaxValues || matches >= MaxMatches) { limited = true; break; }
                    bool hit = q.Text.Length > 0 && q.ValueNames && valueName.Contains(q.Text, comparison);
                    int length = -1;
                    if (q.TypedData || q.RawData is not null)
                    {
                        try
                        {
                            var data = RegistryRaw.Read(key, valueName);
                            length = data.Length;
                            if (data.Data.Length == data.Length)
                            {
                                hit |= q.Text.Length > 0 && q.TypedData && TypedText(data).Contains(q.Text, comparison);
                                hit |= q.RawData is { Length: > 0 } pattern && data.Data.AsSpan().IndexOf(pattern) >= 0;
                            }
                            else issue(WindowsMsg.RegistryValueTooLargeToSearchText(RegistryPath(location, valueName)));
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                        { issue(WindowsMsg.RegistryValueNotSearchedText(RegistryPath(location, valueName), ErrorText.ForPeople(ex))); }
                    }
                    if (!hit) continue;
                    found(new ItemRef(location, valueName, EntryKind.RegistryValue, length), Relative(q.Root, location));
                    matches++;
                }
                if (limited) return;
                foreach (var name in RegistryRaw.SubKeyNames(key))
                {
                    ct.ThrowIfCancellationRequested();
                    if (limited || keys >= MaxKeys)
                    {
                        limited = true;
                        return;
                    }
                    RegistryKey? child;
                    string? link;
                    try { child = RegistryRaw.OpenChild(key, name, out link); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                    {
                        issue(WindowsMsg.RegistryKeyNotInspectedText(RegistryPath(location, name), ErrorText.ForPeople(ex)));
                        continue;
                    }
                    using (child)
                    {
                        if (q.Text.Length > 0 && q.KeyNames && name.Contains(q.Text, comparison) && matches < MaxMatches)
                        {
                            found(new ItemRef(location, name, EntryKind.RegistryKey) { Flags = link is null ? EntryFlags.None : EntryFlags.Link }, Relative(q.Root, location));
                            matches++;
                        }
                        if (link is not null) links++;
                        else if (q.Recursive) Visit(child!, location.WithPath(location.Path + "\\" + name));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            { issue(WindowsMsg.RegistryKeyNotSearchedText(new PathValue(location.Path, PathSyntax.Windows), ErrorText.ForPeople(ex))); }
        }

        try
        {
            using var root = WindowsRegistryProvider.Open(q.Root, false);
            Visit(root, q.Root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            issue(WindowsMsg.RegistryKeyNotSearchedText(new PathValue(q.Root.Path, PathSyntax.Windows), ErrorText.ForPeople(ex)));
        }
        if (limited) issue(WindowsMsg.RegistrySearchAtLimitText(MaxKeys, MaxValues, MaxMatches));
        return new RegistrySearchReport(keys, values, matches, links, limited);
    }

    /// <summary>A value or subkey by the path of its key, for a message.</summary>
    private static PathValue RegistryPath(Location key, string name) => new($"{key.Path}\\{name}", PathSyntax.Windows);

    private static string Relative(Location root, Location parent) =>
        parent.Path.Length <= root.Path.Length ? "" : parent.Path[(root.Path.Length + 1)..];

    [return: Technical]
    private static string TypedText(RegistryValueData data)
    {
        if (data.Type is 1 or 2 or 7)
        {
            if ((data.Data.Length & 1) != 0) return "";
            var text = Encoding.Unicode.GetString(data.Data);
            return Encoding.Unicode.GetBytes(text).AsSpan().SequenceEqual(data.Data) ? text.Replace('\0', '\n') : "";
        }
        if (data.Type == 4 && data.Data.Length == 4)
        {
            var n = BitConverter.ToUInt32(data.Data);
            return $"{n} 0x{n:X8}";
        }
        if (data.Type == 11 && data.Data.Length == 8)
        {
            var n = BitConverter.ToUInt64(data.Data);
            return $"{n} 0x{n:X16}";
        }
        return "";
    }
}
