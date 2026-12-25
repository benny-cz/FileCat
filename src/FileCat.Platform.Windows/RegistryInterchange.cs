using System.Text;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Platform.Windows.Messages;

namespace FileCat.Platform.Windows;

/// <summary>Bounded, lossless Registry export. A .reg file does not carry WOW64 view or ACLs.</summary>
public static class RegistryInterchange
{
    public sealed record Selection(Location Key, string? Value, string? ExportPath = null);

    public static void Export(Location keyLocation, string? valueName, string destination, CancellationToken ct = default) =>
        ExportMany([(keyLocation, valueName)], destination, ct);

    /// <summary>
    /// Exports several keys (with their subtrees) and single values of one view into one .reg file. Everything is read
    /// twice, and nothing is published if any part changed meanwhile.
    /// </summary>
    public static void ExportMany(IReadOnlyList<(Location Key, string? Value)> items, string destination, CancellationToken ct = default) =>
        ExportSelections(items.Select(item => new Selection(item.Key, item.Value)).ToArray(), destination, ct);

    public static void ExportSelections(IReadOnlyList<Selection> items, string destination, CancellationToken ct = default)
    {
        if (items.Count == 0) throw Fault.Attach(new ArgumentException(WindowsMsg.ChooseSomethingToExport, nameof(items)), WindowsMsg.ChooseSomethingToExportText);
        foreach (var item in items)
            if (item.Key.Scheme != Schemes.Registry || item.Key.Path.Length == 0)
                throw Fault.Attach(new ArgumentException(WindowsMsg.ChooseConcreteRegistryKey, nameof(items)), WindowsMsg.ChooseConcreteRegistryKeyText);
        // l10n: technical (the token of the default view)
        if (items.Select(i => i.Key.Session ?? "default").Distinct().Count() > 1)
            throw Fault.Attach(new ArgumentException(WindowsMsg.RegFileHoldsOneRegistryView, nameof(items)), WindowsMsg.RegFileHoldsOneRegistryViewText);
        if (Path.GetExtension(destination).Equals(".reg", StringComparison.OrdinalIgnoreCase) is false)
            throw Fault.Attach(new ArgumentException(WindowsMsg.RegistryExportRequiresRegDestination, nameof(destination)), WindowsMsg.RegistryExportRequiresRegDestinationText);

        var parts = new List<(Selection Item, RegistryTreeSnapshot? Tree, RegistryValueData? Data)>();
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            if (item.Value is null)
            {
                var tree = RegistryTree.Scan(item.Key, ct);
                if (tree.LinkCount > 0)
                    throw Fault.New<NotSupportedException>(WindowsMsg.PathContainsRegistryLinksExportingThemText(new PathValue(item.Key.Path, PathSyntax.Windows)));
                parts.Add((item, tree, null));
            }
            else
            {
                using var key = WindowsRegistryProvider.Open(item.Key, false);
                var value = RegistryRaw.Read(key, item.Value);
                if (value.Data.Length != value.Length) throw Fault.New<IOException>(WindowsMsg.SelectedRegistryValueExceedsSizeExportText(64L << 20));
                parts.Add((item, null, value));
            }
        }

        string fullDestination = Path.GetFullPath(destination);
        Directory.CreateDirectory(Path.GetDirectoryName(fullDestination)!);
        string temp = Path.Combine(Path.GetDirectoryName(fullDestination)!, ".filecat-reg-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024,
                FileOptions.SequentialScan | FileOptions.WriteThrough))
            using (var writer = new StreamWriter(stream, new UnicodeEncoding(false, true), 64 * 1024, leaveOpen: true))
            {
                // l10n: technical (a .reg file is the same in every language)
                writer.WriteLine("Windows Registry Editor Version 5.00");
                writer.WriteLine();
                // l10n: technical (a .reg file is the same in every language)
                writer.WriteLine($"{RegistryImport.ViewMarker}{RegistryImport.ViewToken(items[0].Key.Session)}. Choose the same view when importing.");
                // l10n: technical (a .reg file is the same in every language)
                writer.WriteLine("; Security descriptors are not included.");
                writer.WriteLine();

                foreach (var (item, tree, data) in parts)
                {
                    string exportPath = item.ExportPath ?? item.Key.Path;
                    if (tree is null)
                    {
                        WriteKeyHeader(writer, exportPath);
                        WriteValue(writer, item.Value!, data!);
                        writer.WriteLine();
                        continue;
                    }
                    foreach (var entry in tree.Keys)
                    {
                        ct.ThrowIfCancellationRequested();
                        string suffix = entry.RelativePath.Length == 0 ? string.Empty : "\\" + entry.RelativePath;
                        var location = item.Key.WithPath(item.Key.Path + suffix);
                        using var key = WindowsRegistryProvider.Open(location, false);
                        WriteKeyHeader(writer, exportPath + suffix);
                        foreach (var name in RegistryRaw.ValueNames(key))
                        {
                            ct.ThrowIfCancellationRequested();
                            var value = RegistryRaw.Read(key, name);
                            if (value.Data.Length != value.Length)
                                throw Fault.New<IOException>(WindowsMsg.RegistryValueExceedsSizeExportLimitText(64L << 20));
                            WriteValue(writer, name, value);
                        }
                        writer.WriteLine();
                    }
                }
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            ct.ThrowIfCancellationRequested();
            foreach (var (item, tree, data) in parts)
            {
                if (tree is not null && RegistryTree.Digest(RegistryTree.Scan(item.Key, ct)) != RegistryTree.Digest(tree))
                    throw Fault.New<RegistryConflictException>(WindowsMsg.PathChangedDuringExportNoFileText(new PathValue(item.Key.Path, PathSyntax.Windows)));
                if (data is not null)
                {
                    using var key = WindowsRegistryProvider.Open(item.Key, false);
                    var now = RegistryRaw.Read(key, item.Value!);
                    if (now.Type != data.Type || !now.Data.AsSpan().SequenceEqual(data.Data))
                        throw Fault.New<RegistryConflictException>(WindowsMsg.RegistryValueChangedDuringExportNoText);
                }
            }
            File.Move(temp, fullDestination, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static void WriteKeyHeader(TextWriter writer, string path)
    {
        var slash = path.IndexOf('\\');
        var root = slash < 0 ? path : path[..slash];
        // l10n: technical (the Registry's own names of its roots)
        var fullRoot = root switch
        {
            "HKCU" => "HKEY_CURRENT_USER", "HKLM" => "HKEY_LOCAL_MACHINE",
            "HKCR" => "HKEY_CLASSES_ROOT", "HKU" => "HKEY_USERS",
            "HKCC" => "HKEY_CURRENT_CONFIG", _ => null,
        };
        if (fullRoot is null) throw Fault.New<ArgumentException>(Windows2Msg.RegistryRootUnknownText);
        writer.WriteLine($"[{fullRoot}{(slash < 0 ? "" : path[slash..])}]");
    }

    private static void WriteValue(TextWriter writer, string name, RegistryValueData value)
    {
        writer.Write(name.Length == 0 ? "@=" : "\"" + name.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"=");
        // l10n: technical (the notation of values in a .reg file)
        writer.Write(value.Type switch
        {
            3 => "hex:",
            4 when value.Data.Length == 4 => "dword:",
            _ => $"hex({value.Type:x}):",
        });
        if (value.Type == 4 && value.Data.Length == 4)
        {
            writer.WriteLine(BitConverter.ToUInt32(value.Data).ToString("x8"));
            return;
        }
        for (int i = 0; i < value.Data.Length; i++)
        {
            if (i > 0) writer.Write(',');
            if (i > 0 && i % 24 == 0) writer.Write("\\\r\n  ");
            writer.Write(value.Data[i].ToString("x2"));
        }
        writer.WriteLine();
    }
}
