using FileCat.Core.Permissions;
using FileCat.Core.Records;
using FileCat.Core.Resources;
using FileCat.Platform.Windows.Permissions;

namespace FileCat.Platform.Windows.Tests;

public sealed class WindowsTerminalPermissionReaderTests
{
    /// <summary>Folder rights that only their subfolders inherit are the one combination that Explorer names in two ways.</summary>
    [Theory]
    [InlineData(0x001F01FF, 0, false, WindowsAccessKind.FullControl, "Full control")]
    [InlineData(0x10000000, 0, false, WindowsAccessKind.FullControl, "Full control")]
    [InlineData(0x001301BF, 3, true, WindowsAccessKind.Modify, "Modify")]
    [InlineData(0x001200A9, 0, false, WindowsAccessKind.ReadAndExecute, "Read and execute")]
    [InlineData(0x001200A9, 2, false, WindowsAccessKind.ReadAndExecute, "Read and execute")]
    [InlineData(0x001200A9, 3, true, WindowsAccessKind.ReadAndExecute, "Read and execute")]
    [InlineData(0x001200A9, 2, true, WindowsAccessKind.ListFolderContents, "List folder contents")]
    [InlineData(0x00120089, 0, false, WindowsAccessKind.Read, "Read")]
    [InlineData(0x00020089, 0, false, WindowsAccessKind.Read, "Read")]
    [InlineData(0x00000001, 0, false, WindowsAccessKind.Special, "Special")]
    [InlineData(0x00000000, 0, true, WindowsAccessKind.Special, "Special")]
    public void A_basic_combination_of_rights_has_a_kind_and_todays_name(uint mask, byte flags, bool directory, WindowsAccessKind kind, string name)
    {
        var found = WindowsTerminalPermissionReader.AccessKind(mask, flags, directory);
        Assert.Equal((kind, name), (found, found.DisplayName()));
    }

    [Fact]
    public void Reads_the_descriptor_of_the_properties_object()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Native NTFS inspection requires Windows."); return; }
        using var folder = new TempFolder("filecat-tui-acl-");
        if (new DriveInfo(folder.Root.FullName).DriveFormat != "NTFS") { Assert.Skip("A fixed NTFS volume is required."); return; }
        string path = Path.Join(folder.FullName, "original.bin");
        File.WriteAllBytes(path, [0x41, 0x00, 0x61]);
        var source = ItemRef.ForFileSystemPath(path, EntryKind.File);
        var facts = new WindowsFileRecords().ReadMetadata(path, TestContext.Current.CancellationToken).Summary;

        using var inspection = WindowsTerminalPermissionReader.Inspect(source, facts, TestContext.Current.CancellationToken);
        var snapshot = inspection.Snapshot;
        Assert.Equal(PermissionModel.WindowsDescriptor, snapshot.Model);
        Assert.Equal("NTFS", snapshot.Binding?.FileSystem);
        Assert.Equal(PermissionReadStatus.Present, snapshot.Owner.Status);
        Assert.Equal(PermissionReadStatus.Present, snapshot.Access.Status);
        Assert.IsType<WindowsDacl>(snapshot.Access.Value?.Acl);
        Assert.Equal([0x41, 0x00, 0x61], File.ReadAllBytes(path));
    }

    [Fact]
    public void A_replaced_name_cannot_be_reported_as_the_observed_object()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Native NTFS inspection requires Windows."); return; }
        using var folder = new TempFolder("filecat-tui-acl-stale-");
        if (new DriveInfo(folder.Root.FullName).DriveFormat != "NTFS") { Assert.Skip("A fixed NTFS volume is required."); return; }
        string path = Path.Join(folder.FullName, "original.bin");
        string incoming = Path.Join(folder.FullName, "incoming.bin");
        File.WriteAllText(path, "original");
        var source = ItemRef.ForFileSystemPath(path, EntryKind.File);
        var facts = new WindowsFileRecords().ReadMetadata(path, TestContext.Current.CancellationToken).Summary;
        File.WriteAllText(incoming, "replacement");
        File.Move(incoming, path, overwrite: true);

        using var inspection = WindowsTerminalPermissionReader.Inspect(source, facts, TestContext.Current.CancellationToken);
        Assert.Null(inspection.Snapshot.Binding);
        Assert.Equal(PermissionReadStatus.Stale, inspection.Snapshot.Access.Status);
        Assert.Equal("replacement", File.ReadAllText(path));
    }

    [Fact]
    public void A_link_description_never_opens_its_target_as_a_regular_entry()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Native NTFS inspection requires Windows."); return; }
        using var folder = new TempFolder("filecat-tui-acl-link-");
        string path = Path.Join(folder.FullName, "ordinary.bin");
        File.WriteAllText(path, "untouched");
        var source = ItemRef.ForFileSystemPath(path, EntryKind.File);
        var facts = new WindowsFileRecords().ReadMetadata(path, TestContext.Current.CancellationToken).Summary;
        Assert.Throws<NotSupportedException>(() => WindowsTerminalPermissionReader.Inspect(source,
            facts with { Kind = FileObjectKind.SymbolicLink }, TestContext.Current.CancellationToken));
        Assert.Equal("untouched", File.ReadAllText(path));
    }

    /// <summary>The reader decides by what the identity is, not by the words that name its source.</summary>
    [Fact]
    public void An_identity_that_is_no_file_ID_of_Windows_is_refused()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Native NTFS inspection requires Windows."); return; }
        using var folder = new TempFolder("filecat-tui-acl-identity-");
        string path = Path.Join(folder.FullName, "ordinary.bin");
        File.WriteAllText(path, "untouched");
        var source = ItemRef.ForFileSystemPath(path, EntryKind.File);
        var facts = new WindowsFileRecords().ReadMetadata(path, TestContext.Current.CancellationToken).Summary;
        var identity = Assert.IsType<DetailsIdentity>(facts.Identity.Value);
        Assert.True(identity.WindowsFileId);
        var refusal = Assert.Throws<NotSupportedException>(() => WindowsTerminalPermissionReader.Inspect(source,
            facts with { Identity = facts.Identity with { Value = identity with { WindowsFileId = false } } }, TestContext.Current.CancellationToken));
        Assert.Contains("native file ID", refusal.Message, StringComparison.Ordinal);
    }

    private sealed class TempFolder(string prefix) : IDisposable
    {
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory(prefix);
        internal string FullName => _folder.FullName;
        internal DirectoryInfo Root => _folder.Root;
        public void Dispose() => _folder.Delete(recursive: true);
    }
}
