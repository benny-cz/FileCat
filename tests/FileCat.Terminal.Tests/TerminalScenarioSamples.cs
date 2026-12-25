using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using FileCat.Core.Archives;
using FileCat.Core.Content;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Platform.Windows;
using FileCat.Tests;
using Microsoft.Win32;

namespace FileCat.Terminal.Tests;

/// <summary>Where a scenario's session keeps its files, for what a page needs beyond the two sample folders.</summary>
/// <param name="Registry">The path of a key below HKEY_CURRENT_USER that is the scenario's own and goes away with its session.</param>
internal sealed record TerminalScenarioPlaces(string Left, string Right, string Journals, string HexRecovery, string Registry);

/// <summary>
/// What some scenarios find beside the two sample folders, written before their session starts. As there, content is digits
/// and marks only.
/// </summary>
internal static class TerminalScenarioSamples
{
    /// <summary>An image of a FAT12 volume that holds deleted files.</summary>
    internal static void DiskImage(TerminalScenarioPlaces places) => Unpack("fat12.img.gz", Path.Join(places.Left, "image09.img"));

    /// <summary>An image of a whole disk, which has a row for each volume.</summary>
    internal static void PartitionedImage(TerminalScenarioPlaces places) => Unpack("disk-mbr.img.gz", Path.Join(places.Left, "disk12.img"));

    private static void Unpack(string packed, string path)
    {
        using var source = new GZipStream(File.OpenRead(Path.Join(AppContext.BaseDirectory, "TestData", "Recovery", packed)), CompressionMode.Decompress);
        using var image = File.Create(path);
        source.CopyTo(image);
    }

    /// <summary>An archive that asks for its password before it shows a name.</summary>
    internal static void LockedArchive(TerminalScenarioPlaces places) =>
        ArchivePasswordReadFixture.Create(Path.Join(places.Left, "locked10.7z"), rar: false, hidden: true);

    /// <summary>A file whose change in place stopped after the first of two ranges, with the journal that can finish or undo it.</summary>
    internal static void InterruptedHexSave(TerminalScenarioPlaces places)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(places.HexRecovery);
        else Directory.CreateDirectory(places.HexRecovery, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using var file = new ProtectedHexFile(Path.Join(places.Left, "data04.bin"));
        using var overlay = new HexPatchOverlay(file);
        overlay.Write(16, [0x37]);
        overlay.Write(48, [0x38, 0x39]);
        try
        {
            HexSaveJournal.Save(file, overlay, places.HexRecovery, step => { if (step == 1) throw new IOException("1111"); });
        }
        catch (HexSaveInterruptedException) { return; }
        throw new InvalidOperationException("The save was not interrupted.");
    }

    /// <summary>The journal of an archive update whose process ended while it was writing the new archive.</summary>
    internal static void InterruptedArchive(TerminalScenarioPlaces places)
    {
        if (OperatingSystem.IsWindows()) return;
        string archive = Path.Join(places.Right, "archive11.tar"), folder = Path.Join(places.Right, ".filecat-archive-stage-12");
        Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string stage = Path.Join(folder, "stage13.tar");
        byte[] old = "1111 2222"u8.ToArray();
        File.WriteAllBytes(archive, old);
        File.WriteAllBytes(stage, "3333"u8);
        File.SetUnixFileMode(stage, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        string Identity(string path) => UnixFiles.Stat(path)?.Identity.ToString() ?? throw new InvalidOperationException("No identity: " + path);
        var request = new JobRequest { Kind = JobKind.ArchiveUpdate, Archive = new ArchivePlan(archive, null, [], Profile: new(ArchiveWriteFormat.Tar)) };
        using var journal = JobJournal.Create(places.Journals, new Job(request, LocalizedText.Rendered("1111 2222"), "device", [], []));
        var reserved = new ArchiveTransactionFacts(Guid.NewGuid(), 1, new(ArchiveWriteFormat.Tar), ArchiveTransactionPhase.Reserved, archive,
            Identity(folder), new(Identity(archive), old.Length, Convert.ToHexString(SHA256.HashData(old))), stage, null);
        journal.ArchiveTransaction(reserved);
        var bound = reserved.BindCreatedStage(Identity(stage));
        journal.ArchiveTransaction(bound);
        journal.ArchiveTransaction(bound.AdvancePreparation(ArchiveTransactionPhase.Rebuilding));
    }

    /// <summary>A Registry key with a key and three values in it, and another with nothing.</summary>
    internal static void RegistryKeys(TerminalScenarioPlaces places)
    {
        if (!OperatingSystem.IsWindows()) return;
        Registry.CurrentUser.CreateSubKey(places.Registry + @"\dst").Dispose();
        using var source = Registry.CurrentUser.CreateSubKey(places.Registry + @"\src");
        source.CreateSubKey("key04").Dispose();
        source.SetValue("a01", "1111 2222 3333");
        source.SetValue("b02", 1111, RegistryValueKind.DWord);
        source.SetValue("c03", new[] { "1111", "2222" }, RegistryValueKind.MultiString);
    }

    internal static void RemoveRegistryKeys(TerminalScenarioPlaces places)
    {
        if (OperatingSystem.IsWindows()) Registry.CurrentUser.DeleteSubKeyTree(places.Registry, throwOnMissingSubKey: false);
    }

    /// <summary>A file with an access rule of its own beside the ones it inherits.</summary>
    internal static void ExplicitRule(TerminalScenarioPlaces places)
    {
        if (OperatingSystem.IsWindows()) AddRule(Path.Join(places.Left, "alpha01.txt"));

        [SupportedOSPlatform("windows")]
        static void AddRule(string path)
        {
            var file = new FileInfo(path);
            var rules = file.GetAccessControl(AccessControlSections.Access);
            rules.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.BuiltinGuestsSid, null), FileSystemRights.Read, AccessControlType.Allow));
            file.SetAccessControl(rules);
        }
    }

    /// <summary>A file and a folder with an access rule for an account of their own, the folder also with rules for new items.</summary>
    internal static void NamedAccessRules(TerminalScenarioPlaces places)
    {
        SetRules("-m", "u:23456:r--", Path.Join(places.Left, "alpha01.txt"));
        SetRules("-m", "u:23456:r-x", Path.Join(places.Left, "dir01"));
        SetRules("-d", "-m", "u:23456:r-x", Path.Join(places.Left, "dir01"));

        static void SetRules(params string[] arguments)
        {
            using var tool = Process.Start(new ProcessStartInfo("setfacl", arguments) { RedirectStandardError = true })!;
            string problem = tool.StandardError.ReadToEnd();
            tool.WaitForExit();
            if (tool.ExitCode != 0)
                throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"setfacl {tool.ExitCode}: {problem}"));
        }
    }
}
