using System.Diagnostics;
using System.Runtime.InteropServices;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Permissions;

namespace FileCat.Terminal.Tests;

public sealed partial class TerminalPropertiesTests
{
    [Fact]
    public void Linux_directory_default_acl_is_distinct_from_access_and_visible_in_recovery()
    {
        LinuxX64Lanes.Require("Linux permission editing");
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Bound POSIX ACL inspection requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("acl-default-view");
        string path = Path.Join(fixture.Source, "inherited");
        Directory.CreateDirectory(path);
        RunAclTool("setfacl", "-d", "-m", "u:23456:r--,m::r--", path);
        string before = NativeAcl(path);
        Assert.Contains("default:user:23456:r--", before, StringComparison.Ordinal);
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("inherited", StringComparison.Ordinal)));
        fixture.Key("End"); fixture.Key("A");
        Assert.True(fixture.WaitFor(frame => frame.Contains("PROPERTIES / LOCAL ENTRY", StringComparison.Ordinal) &&
            frame.Contains("Identity  device", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("L");
        Assert.True(fixture.WaitFor(frame => frame.Contains("POSIX ACLs / LINUX", StringComparison.Ordinal) &&
            frame.Contains("DEFAULT ACL / FUTURE CHILDREN", StringComparison.Ordinal)), fixture.Frame());
        if (!fixture.Frame().Contains("Binding  ext4", StringComparison.Ordinal))
        { Assert.Skip("A writable ext4 filesystem is required."); return; }
        Assert.Contains("default:user:23456", fixture.Frame(120, 40), StringComparison.Ordinal);
        Assert.Contains("Default rules affect new children", fixture.Frame(120, 40), StringComparison.Ordinal);
        Assert.Contains("X Remove", fixture.Frame(60, 18), StringComparison.Ordinal);
        string narrow = fixture.Frame(60, 18);
        for (int i = 0; i < 5 && !narrow.Contains("default:user:23456", StringComparison.Ordinal); i++)
        { fixture.Key("PageDown"); narrow = fixture.Frame(60, 18); }
        Assert.Contains("default:user:23456", narrow, StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Equal(before, NativeAcl(path));
        Assert.False(Directory.Exists(Path.Join(fixture.Paths!.Journals, "permissions")));

        fixture.Key("M");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Observed", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("0700"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REVIEW MODE CHANGE", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Y");
        Assert.True(fixture.WaitIdle(() => fixture.Session!.Jobs.Any(job => job.Kind == JobKind.Permissions &&
            job.State.IsFinished())), fixture.Frame());
        Assert.Equal(PermissionVerdict.Verified, Assert.Single(Assert.Single(fixture.Session!.Jobs,
            job => job.Kind == JobKind.Permissions).PermissionResults).Verdict);
        Assert.Contains("default:user:23456:r--", NativeAcl(path), StringComparison.Ordinal);
        string journal = Assert.Single(Directory.EnumerateFiles(Path.Join(fixture.Paths.Journals, "permissions"), "*.fcj"));
        File.WriteAllLines(journal, File.ReadAllLines(journal)[..^1]);
        fixture.Key("F12"); fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("INTERRUPTED JOBS / READ ONLY", StringComparison.Ordinal) &&
            frame.Contains("Call 1", StringComparison.Ordinal)), fixture.Frame());
        // The retained call in words: its parts and its outcome, never an enum's name such as "Mode" or "Verified" (L-58).
        Assert.Matches(@"Call 1 target 1 [a-z][a-z ,]*: (no outcome recorded|[A-Z][a-z]+( [a-z]+)*)", fixture.Frame(120, 40));
        Assert.Contains("R Inspect", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("R");
        Assert.True(SpinWait.SpinUntil(() => fixture.Frame(120, 40).Contains("Current default ACL  5 entries", StringComparison.Ordinal),
            TimeSpan.FromSeconds(10)), fixture.Frame(120, 40));
        Assert.Contains("default:user:23456  r--", fixture.Frame(120, 40), StringComparison.Ordinal);
        Assert.Contains("matches the recorded native identity", fixture.Frame(120, 40), StringComparison.Ordinal);
        Assert.Contains("Matches the last retained expected security revision", fixture.Frame(120, 40), StringComparison.Ordinal);
        RunAclTool("setfacl", "-n", "-d", "-m", "m::---", path);
        fixture.Key("R");
        Assert.True(SpinWait.SpinUntil(() => fixture.Frame(120, 40).Contains(
            "Differs from the last retained before and expected security revisions", StringComparison.Ordinal),
            TimeSpan.FromSeconds(10)), fixture.Frame(120, 40));
        Assert.Contains("default:user:23456  r--  effective ---", fixture.Frame(120, 40), StringComparison.Ordinal);
        Assert.Contains("matches the recorded native identity", fixture.Frame(120, 40), StringComparison.Ordinal);
    }

    [Fact]
    public void Linux_default_acl_grant_reviews_future_children_and_verifies_native_inheritance()
    {
        LinuxX64Lanes.Require("Linux permission editing");
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Bound POSIX ACL changes require Linux."); return; }
        using var fixture = new TerminalSessionFixture("acl-default-grant");
        string path = Path.Join(fixture.Source, "inherited");
        Directory.CreateDirectory(path);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
        string existing = Path.Join(path, "existing.bin");
        File.WriteAllText(existing, "before");
        string existingAcl = NativeAcl(existing);
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("inherited", StringComparison.Ordinal)));
        fixture.Key("End"); fixture.Key("A");
        Assert.True(fixture.WaitFor(frame => frame.Contains("PROPERTIES / LOCAL ENTRY", StringComparison.Ordinal) &&
            frame.Contains("Identity  device", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("L");
        Assert.True(fixture.WaitFor(frame => frame.Contains("DEFAULT ACL / FUTURE CHILDREN", StringComparison.Ordinal)), fixture.Frame());
        if (!fixture.Frame().Contains("Binding  ext4", StringComparison.Ordinal))
        { Assert.Skip("A writable ext4 filesystem is required."); return; }
        Assert.Contains("No default ACL", fixture.Frame(), StringComparison.Ordinal);
        Assert.DoesNotContain("X Remove", fixture.Frame(60, 18), StringComparison.Ordinal);
        fixture.Key("D");
        Assert.True(fixture.WaitFor(frame => frame.Contains("EXT4 / ADD DEFAULT RULE", StringComparison.Ordinal) &&
            frame.Contains("Numeric UID >", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("12345"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REVIEW EXT4 DEFAULT RULE", StringComparison.Ordinal) &&
            frame.Contains("Named user UID  12345", StringComparison.Ordinal)), fixture.Frame());
        string narrow = fixture.Frame(60, 18);
        Assert.Contains("Y Apply", narrow, StringComparison.Ordinal);
        Assert.Contains("Default entries  0 before", narrow, StringComparison.Ordinal);
        Assert.Contains("future children only", fixture.Frame(120, 40), StringComparison.Ordinal);
        Assert.Empty(fixture.Session!.Jobs);
        // Esc goes back one level (M-56): to the default rule form, read again, with the UID kept; two more return to the ACL
        // page and to Properties.
        fixture.Key("Escape");
        Assert.True(fixture.WaitFor(frame => frame.Contains("EXT4 / ADD DEFAULT RULE", StringComparison.Ordinal) &&
            frame.Contains("Numeric UID > 12345", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        fixture.Key("Escape");
        Assert.Contains("PROPERTIES / LOCAL ENTRY", fixture.Frame(), StringComparison.Ordinal);
        Assert.Equal(existingAcl, NativeAcl(existing));
        Assert.DoesNotContain("default:", NativeAcl(path), StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Join(fixture.Paths!.Journals, "permissions")));

        fixture.Key("L");
        Assert.True(fixture.WaitFor(frame => frame.Contains("DEFAULT ACL / FUTURE CHILDREN", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("D");
        Assert.True(fixture.WaitFor(frame => frame.Contains("EXT4 / ADD DEFAULT RULE", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("12345"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REVIEW EXT4 DEFAULT RULE", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Y");
        Assert.True(fixture.WaitIdle(() => fixture.Session!.Jobs.Any(job => job.Kind == JobKind.Permissions &&
            job.State.IsFinished())), fixture.Frame());
        var job = Assert.Single(fixture.Session!.Jobs, job => job.Kind == JobKind.Permissions);
        Assert.Equal(PermissionVerdict.Verified, Assert.Single(job.PermissionResults).Verdict);
        fixture.Key("F12"); fixture.Key("D");
        Assert.Contains("Default ACL · Verified changed", fixture.Frame(), StringComparison.Ordinal);
        Assert.Contains("default:user:12345:r--", NativeAcl(path), StringComparison.Ordinal);
        string future = Path.Join(path, "future.bin");
        File.WriteAllText(future, "after");
        Assert.Contains("user:12345:r--", NativeAcl(future), StringComparison.Ordinal);
        Assert.Equal(existingAcl, NativeAcl(existing));
        string journal = File.ReadAllText(Assert.Single(Directory.EnumerateFiles(
            Path.Join(fixture.Paths.Journals, "permissions"), "*.fcj")));
        Assert.Contains("\"t\":\"permission-outcome\"", journal, StringComparison.Ordinal);
        Assert.Contains("\"t\":\"end\"", journal, StringComparison.Ordinal);
    }

    [Fact]
    public void Linux_default_acl_grant_refuses_a_replaced_directory()
    {
        LinuxX64Lanes.Require("Linux permission editing");
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Bound POSIX ACL changes require Linux."); return; }
        using var fixture = new TerminalSessionFixture("acl-default-replaced");
        string path = Path.Join(fixture.Source, "inherited");
        Directory.CreateDirectory(path);
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("inherited", StringComparison.Ordinal)));
        fixture.Key("End"); fixture.Key("A");
        Assert.True(fixture.WaitFor(frame => frame.Contains("PROPERTIES / LOCAL ENTRY", StringComparison.Ordinal) &&
            frame.Contains("Identity  device", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("L");
        Assert.True(fixture.WaitFor(frame => frame.Contains("DEFAULT ACL / FUTURE CHILDREN", StringComparison.Ordinal)), fixture.Frame());
        if (!fixture.Frame().Contains("Binding  ext4", StringComparison.Ordinal))
        { Assert.Skip("A writable ext4 filesystem is required."); return; }
        fixture.Key("D");
        Assert.True(fixture.WaitFor(frame => frame.Contains("EXT4 / ADD DEFAULT RULE", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("12345"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REVIEW EXT4 DEFAULT RULE", StringComparison.Ordinal)), fixture.Frame());
        string retired = Path.Join(fixture.Root, "retired-directory");
        Directory.Move(path, retired);
        Directory.CreateDirectory(path);
        fixture.Key("Y");
        Assert.True(fixture.WaitIdle(() => fixture.Session!.Jobs.Any(job => job.Kind == JobKind.Permissions &&
            job.State.IsFinished())), fixture.Frame());
        var job = Assert.Single(fixture.Session!.Jobs, job => job.Kind == JobKind.Permissions);
        Assert.Equal(PermissionVerdict.Conflict, Assert.Single(job.PermissionResults).Verdict);
        Assert.DoesNotContain("default:", NativeAcl(retired), StringComparison.Ordinal);
        Assert.DoesNotContain("default:", NativeAcl(path), StringComparison.Ordinal);
    }

    [Fact]
    public void Linux_default_acl_removal_reviews_inheritance_and_preserves_existing_child()
    {
        LinuxX64Lanes.Require("Linux permission editing");
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Bound POSIX ACL changes require Linux."); return; }
        using var fixture = new TerminalSessionFixture("acl-default-remove");
        string path = Path.Join(fixture.Source, "inherited");
        Directory.CreateDirectory(path);
        RunAclTool("setfacl", "-d", "-m", "u:23456:r--,m::r--", path);
        string existing = Path.Join(path, "existing.bin");
        File.WriteAllText(existing, "before");
        string beforeDirectory = NativeAcl(path), beforeChild = NativeAcl(existing);
        Assert.Contains("user:23456:r--", beforeChild, StringComparison.Ordinal);
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("inherited", StringComparison.Ordinal)));
        fixture.Key("End"); fixture.Key("A");
        Assert.True(fixture.WaitFor(frame => frame.Contains("PROPERTIES / LOCAL ENTRY", StringComparison.Ordinal) &&
            frame.Contains("Identity  device", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("L");
        Assert.True(fixture.WaitFor(frame => frame.Contains("DEFAULT ACL / FUTURE CHILDREN", StringComparison.Ordinal)), fixture.Frame());
        if (!fixture.Frame().Contains("Binding  ext4", StringComparison.Ordinal))
        { Assert.Skip("A writable ext4 filesystem is required."); return; }
        fixture.Key("X");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REVIEW REMOVE DEFAULT ACL", StringComparison.Ordinal)), fixture.Frame());
        string review = fixture.Frame(120, 40);
        Assert.Contains("New children stop inheriting", review, StringComparison.Ordinal);
        Assert.Contains("Default entries  5 before → 0 after", review, StringComparison.Ordinal);
        Assert.Contains("Mask  r-- before → none after", review, StringComparison.Ordinal);
        Assert.Contains("Y Apply", fixture.Frame(60, 18), StringComparison.Ordinal);
        // Esc goes back one level (M-56): the removal came from the ACL page, which reads the directory again.
        fixture.Key("Escape");
        Assert.True(fixture.WaitFor(frame => frame.Contains("POSIX ACLs / LINUX", StringComparison.Ordinal) &&
            frame.Contains("DEFAULT ACL / FUTURE CHILDREN", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal(beforeDirectory, NativeAcl(path));
        Assert.Equal(beforeChild, NativeAcl(existing));
        Assert.False(Directory.Exists(Path.Join(fixture.Paths!.Journals, "permissions")));

        fixture.Key("X");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REVIEW REMOVE DEFAULT ACL", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Y");
        Assert.True(fixture.WaitIdle(() => fixture.Session!.Jobs.Any(job => job.Kind == JobKind.Permissions &&
            job.State.IsFinished())), fixture.Frame());
        var job = Assert.Single(fixture.Session!.Jobs, job => job.Kind == JobKind.Permissions);
        Assert.Equal(PermissionVerdict.Verified, Assert.Single(job.PermissionResults).Verdict);
        fixture.Key("F12"); fixture.Key("D");
        Assert.Contains("Default ACL · Verified changed", fixture.Frame(), StringComparison.Ordinal);
        Assert.DoesNotContain("default:", NativeAcl(path), StringComparison.Ordinal);
        Assert.Equal(beforeChild, NativeAcl(existing));
        string future = Path.Join(path, "future.bin");
        File.WriteAllText(future, "after");
        Assert.DoesNotContain("user:23456:", NativeAcl(future), StringComparison.Ordinal);
        string journal = File.ReadAllText(Assert.Single(Directory.EnumerateFiles(
            Path.Join(fixture.Paths.Journals, "permissions"), "*.fcj")));
        Assert.Contains("\"t\":\"permission-outcome\"", journal, StringComparison.Ordinal);
        Assert.Contains("\"t\":\"end\"", journal, StringComparison.Ordinal);
    }

    [Fact]
    public void Esc_while_a_rule_is_prepared_reads_the_acl_again_and_N_works()
    {
        LinuxX64Lanes.Require("Linux permission editing");
        // Esc on the rule form while its rule is being prepared cancels the preparation and reads the ACL again (M-71).
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Bound POSIX ACL changes require Linux."); return; }
        using var fixture = new TerminalSessionFixture("acl-esc-while-preparing");
        string path = Path.Join(fixture.Source, "acl-target.bin");
        File.WriteAllBytes(path, [0x41]);
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("acl-target.bin", StringComparison.Ordinal)));
        fixture.Key("End"); fixture.Key("A");
        // L needs the entry's facts, which follow the page's title.
        Assert.True(fixture.WaitFor(frame => frame.Contains("PROPERTIES / LOCAL ENTRY", StringComparison.Ordinal) &&
            frame.Contains("Mode  -", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("L");
        Assert.True(fixture.WaitFor(frame => frame.Contains("POSIX ACLs / LINUX", StringComparison.Ordinal) &&
            frame.Contains("owner::", StringComparison.Ordinal)), fixture.Frame());
        if (!fixture.Frame().Contains("Binding  ext4", StringComparison.Ordinal))
        { Assert.Skip("A writable ext4 filesystem is required."); return; }
        string before = NativeAcl(path);
        fixture.Key("N");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Numeric UID >", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("12345");
        fixture.Key("Enter");
        fixture.Key("Escape"); // The preparation's result has not reached the page: no frame was drawn since Enter.
        Assert.True(fixture.WaitFor(frame => frame.Contains("POSIX ACLs / LINUX", StringComparison.Ordinal) &&
            frame.Contains("owner::", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("N");
        Assert.True(fixture.WaitFor(frame => frame.Contains("EXT4 / ADD ACCESS RULE", StringComparison.Ordinal) &&
            frame.Contains("Numeric UID >", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal(before, NativeAcl(path));
        Assert.False(Directory.Exists(Path.Join(fixture.Paths!.Journals, "permissions")));
    }

    [Fact]
    public void Linux_named_acl_grant_cancel_then_apply_matches_native_ext4_state()
    {
        LinuxX64Lanes.Require("Linux permission editing");
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Bound POSIX ACL changes require Linux."); return; }
        using var fixture = new TerminalSessionFixture("acl-grant");
        string path = Path.Join(fixture.Source, "acl-target.bin");
        File.WriteAllBytes(path, [0x41, 0x00, 0x61]);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("acl-target.bin", StringComparison.Ordinal)));
        fixture.Key("End"); fixture.Key("A");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Mode  -rw-r----- (640)", StringComparison.Ordinal)));
        fixture.Key("L");
        Assert.True(fixture.WaitFor(frame => frame.Contains("POSIX ACLs / LINUX", StringComparison.Ordinal) &&
            frame.Contains("owner::", StringComparison.Ordinal)), fixture.Frame());
        if (!fixture.Frame().Contains("Binding  ext4", StringComparison.Ordinal))
        { Assert.Skip("A writable ext4 filesystem is required."); return; }
        Assert.Contains("No extended access ACL", fixture.Frame(), StringComparison.Ordinal);
        Assert.Contains("access mask none", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("N");
        Assert.True(fixture.WaitFor(frame => frame.Contains("EXT4 / ADD ACCESS RULE", StringComparison.Ordinal) &&
            frame.Contains("Numeric UID >", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("One inode. One access rule.", fixture.Frame(), StringComparison.Ordinal);
        fixture.Type("12345"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REVIEW EXT4 ACCESS RULE", StringComparison.Ordinal) &&
            frame.Contains("Named user UID  12345", StringComparison.Ordinal)), fixture.Frame());
        string narrow = fixture.Frame(60, 18);
        Assert.Contains("Y Apply", narrow, StringComparison.Ordinal);
        Assert.Contains("Esc writes nothing.", narrow, StringComparison.Ordinal);
        Assert.Contains("effective after mask", narrow, StringComparison.Ordinal);
        Assert.Contains("Mask  none before → r-- after", narrow, StringComparison.Ordinal);
        Assert.Empty(fixture.Session!.Jobs);
        Assert.Contains("Esc Back", narrow, StringComparison.Ordinal);
        // Esc goes back one level at a time (M-56): to the form, which reads the file again and keeps the UID typed, then to
        // the ACL page, then to Properties.
        fixture.Key("Escape");
        Assert.True(fixture.WaitFor(frame => frame.Contains("EXT4 / ADD ACCESS RULE", StringComparison.Ordinal) &&
            frame.Contains("Numeric UID > 12345", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        Assert.Contains("POSIX ACLs / LINUX", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Contains("PROPERTIES / LOCAL ENTRY", fixture.Frame(), StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Join(fixture.Paths!.Journals, "permissions")));
        Assert.DoesNotContain("user:12345:", NativeAcl(path), StringComparison.Ordinal);

        fixture.Key("L");
        Assert.True(fixture.WaitFor(frame => frame.Contains("owner::", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("N");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Numeric UID >", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("12345"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REVIEW EXT4 ACCESS RULE", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Y");
        Assert.True(fixture.WaitIdle(() => fixture.Session!.Jobs.Any(job => job.Kind == JobKind.Permissions &&
            job.State.IsFinished())), fixture.Frame());
        var job = Assert.Single(fixture.Session!.Jobs, job => job.Kind == JobKind.Permissions);
        Assert.Equal(PermissionVerdict.Verified, Assert.Single(job.PermissionResults).Verdict);
        fixture.Key("F12"); fixture.Key("D");
        Assert.Contains("Access ACL · Verified changed", fixture.Frame(), StringComparison.Ordinal);
        Assert.Contains("user:12345:r--", NativeAcl(path), StringComparison.Ordinal);
        Assert.Equal([0x41, 0x00, 0x61], File.ReadAllBytes(path));
        string journalPath = Assert.Single(Directory.EnumerateFiles(
            Path.Join(fixture.Paths.Journals, "permissions"), "*.fcj"));
        string journal = File.ReadAllText(journalPath);
        Assert.Contains("\"t\":\"permission-intent\"", journal, StringComparison.Ordinal);
        Assert.Contains("\"t\":\"permission-outcome\"", journal, StringComparison.Ordinal);
        Assert.Contains("\"t\":\"end\"", journal, StringComparison.Ordinal);

        // A crash before the durable end leaves a read-only recovery entry. Compare its historical ACL revision
        // with a fresh native read of the same inode, then prove a replacement is identified as different.
        File.WriteAllLines(journalPath, File.ReadAllLines(journalPath)[..^1]);
        Assert.Single(PermissionJournalRecovery.ScanUnix(fixture.Paths.Journals, TestContext.Current.CancellationToken));
        fixture.Key("Escape"); fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("INTERRUPTED JOBS / READ ONLY", StringComparison.Ordinal) &&
            frame.Contains("Call 1", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("R");
        Assert.True(SpinWait.SpinUntil(() => fixture.Frame(120, 40).Contains(
            "Security revision  Matches the last retained expected security revision", StringComparison.Ordinal),
            TimeSpan.FromSeconds(10)), fixture.Frame(120, 40));
        string recovery = fixture.Frame(120, 40);
        Assert.Contains("Current access ACL  5 entries", recovery, StringComparison.Ordinal);
        Assert.Contains("user:12345  r--", recovery, StringComparison.Ordinal);
        Assert.Contains("matches the recorded native identity", recovery, StringComparison.Ordinal);
        RunAclTool("setfacl", "-n", "-m", "m::---", path);
        fixture.Key("R");
        Assert.True(SpinWait.SpinUntil(() => fixture.Frame(120, 40).Contains(
            "Security revision  Differs from the last retained before and expected security revisions", StringComparison.Ordinal),
            TimeSpan.FromSeconds(10)), fixture.Frame(120, 40));
        Assert.Contains("matches the recorded native identity", fixture.Frame(120, 40), StringComparison.Ordinal);
        string replacement = Path.Join(fixture.Root, "fresh-acl-target.bin");
        File.WriteAllText(replacement, "sentinel");
        File.Move(replacement, path, overwrite: true);
        fixture.Key("R");
        Assert.True(SpinWait.SpinUntil(() => fixture.Frame(120, 40).Contains(
            "DIFFERS from the recorded native identity", StringComparison.Ordinal),
            TimeSpan.FromSeconds(10)), fixture.Frame(120, 40));
        Assert.DoesNotContain("user:12345:", NativeAcl(path), StringComparison.Ordinal);
    }

    [Fact]
    public void Linux_named_acl_grant_refuses_a_replaced_original()
    {
        LinuxX64Lanes.Require("Linux permission editing");
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Bound POSIX ACL changes require Linux."); return; }
        using var fixture = new TerminalSessionFixture("acl-stale");
        string path = Path.Join(fixture.Source, "acl-target.bin");
        File.WriteAllText(path, "original");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("acl-target.bin", StringComparison.Ordinal)));
        fixture.Key("End"); fixture.Key("A");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Mode  ", StringComparison.Ordinal) &&
            frame.Contains("Identity  device", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("L");
        Assert.True(fixture.WaitFor(frame => frame.Contains("owner::", StringComparison.Ordinal)), fixture.Frame());
        if (!fixture.Frame().Contains("Binding  ext4", StringComparison.Ordinal))
        { Assert.Skip("A writable ext4 filesystem is required."); return; }
        fixture.Key("N");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Numeric UID >", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("12345"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REVIEW EXT4 ACCESS RULE", StringComparison.Ordinal)), fixture.Frame());
        string replacement = Path.Join(fixture.Root, "fresh.bin");
        File.WriteAllText(replacement, "sentinel");
        File.Move(replacement, path, overwrite: true);
        fixture.Key("Y");
        Assert.True(fixture.WaitIdle(() => fixture.Session!.Jobs.Any(job => job.Kind == JobKind.Permissions &&
            job.State.IsFinished())), fixture.Frame());
        var job = Assert.Single(fixture.Session!.Jobs, job => job.Kind == JobKind.Permissions);
        Assert.Equal(PermissionVerdict.Conflict, Assert.Single(job.PermissionResults).Verdict);
        Assert.Equal("sentinel", File.ReadAllText(path));
        Assert.DoesNotContain("user:12345:", NativeAcl(path), StringComparison.Ordinal);
    }

    [Fact]
    public void Linux_named_access_removal_reviews_one_group_and_preserves_directory_defaults()
    {
        LinuxX64Lanes.Require("Linux permission editing");
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Bound POSIX ACL changes require Linux."); return; }
        using var fixture = new TerminalSessionFixture("acl-remove-named");
        string path = Path.Join(fixture.Source, "acl-folder");
        Directory.CreateDirectory(path);
        RunAclTool("setfacl", "-m", "u:12345:r-x,g:23456:r-x", path);
        RunAclTool("setfacl", "-d", "-m", "u:34567:r--", path);
        string child = Path.Join(path, "existing.txt");
        File.WriteAllText(child, "existing child");
        string before = NativeAcl(path), childBefore = NativeAcl(child);
        string[] defaultBefore = before.Split('\n').Where(line => line.StartsWith("default:", StringComparison.Ordinal)).ToArray();
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("acl-folder", StringComparison.Ordinal)));
        fixture.Key("End"); fixture.Key("A");
        Assert.True(fixture.WaitFor(frame => frame.Contains("PROPERTIES / LOCAL ENTRY", StringComparison.Ordinal) &&
            frame.Contains("Identity  device", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("L");
        Assert.True(fixture.WaitFor(frame => frame.Contains("POSIX ACLs / LINUX", StringComparison.Ordinal) &&
            frame.Contains("group:23456", StringComparison.Ordinal)), fixture.Frame());
        if (!fixture.Frame().Contains("Binding  ext4", StringComparison.Ordinal))
        { Assert.Skip("A writable ext4 filesystem is required."); return; }
        Assert.Contains("U Remove", fixture.Frame(60, 18), StringComparison.Ordinal);
        fixture.Key("U");
        Assert.True(fixture.WaitFor(frame => frame.Contains("EXT4 / REMOVE ACCESS RULE", StringComparison.Ordinal) &&
            frame.Contains("Numeric UID >", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Tab");
        Assert.Contains("Numeric GID >", fixture.Frame(), StringComparison.Ordinal);
        fixture.Type("23456"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REVIEW REMOVE ACCESS RULE", StringComparison.Ordinal) &&
            frame.Contains("Named group GID  23456", StringComparison.Ordinal)), fixture.Frame());
        string narrow = fixture.Frame(60, 18);
        Assert.Contains("Remove  r-x  ·  effective before mask", narrow, StringComparison.Ordinal);
        Assert.Contains("Esc writes nothing", narrow, StringComparison.Ordinal);
        Assert.Empty(fixture.Session!.Jobs);
        // Esc goes back one level (M-56): to the removal form, read again, with the group kind and the GID kept; two more
        // return to the ACL page and to Properties.
        fixture.Key("Escape");
        Assert.True(fixture.WaitFor(frame => frame.Contains("EXT4 / REMOVE ACCESS RULE", StringComparison.Ordinal) &&
            frame.Contains("Numeric GID > 23456", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal(before, NativeAcl(path));
        Assert.Equal(childBefore, NativeAcl(child));
        Assert.False(Directory.Exists(Path.Join(fixture.Paths!.Journals, "permissions")));
        fixture.Key("Escape");
        fixture.Key("Escape");
        Assert.Contains("PROPERTIES / LOCAL ENTRY", fixture.Frame(), StringComparison.Ordinal);

        fixture.Key("L");
        Assert.True(fixture.WaitFor(frame => frame.Contains("group:23456", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("U"); fixture.Key("Tab"); fixture.Type("23456"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REVIEW REMOVE ACCESS RULE", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Y");
        Assert.True(fixture.WaitIdle(() => fixture.Session!.Jobs.Any(job => job.Kind == JobKind.Permissions &&
            job.State.IsFinished())), fixture.Frame());
        var job = Assert.Single(fixture.Session!.Jobs, job => job.Kind == JobKind.Permissions);
        Assert.Equal(PermissionVerdict.Verified, Assert.Single(job.PermissionResults).Verdict);
        string after = NativeAcl(path);
        Assert.DoesNotContain("group:23456:", after, StringComparison.Ordinal);
        Assert.Contains("user:12345:r-x", after, StringComparison.Ordinal);
        Assert.Equal(defaultBefore, after.Split('\n').Where(line => line.StartsWith("default:", StringComparison.Ordinal)).ToArray());
        Assert.Equal(childBefore, NativeAcl(child));
        Assert.Equal("existing child", File.ReadAllText(child));
        fixture.Key("F12"); fixture.Key("D");
        Assert.Contains("Access ACL · Verified changed", fixture.Frame(), StringComparison.Ordinal);
        string journalPath = Assert.Single(Directory.EnumerateFiles(
            Path.Join(fixture.Paths.Journals, "permissions"), "*.fcj"));
        string journal = File.ReadAllText(journalPath);
        Assert.Contains("\"t\":\"permission-outcome\"", journal, StringComparison.Ordinal);
        Assert.Contains("\"t\":\"end\"", journal, StringComparison.Ordinal);
        File.WriteAllLines(journalPath, File.ReadAllLines(journalPath)[..^1]);
        fixture.Key("Escape"); fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("INTERRUPTED JOBS / READ ONLY", StringComparison.Ordinal) &&
            frame.Contains("Call 1", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("R");
        Assert.True(SpinWait.SpinUntil(() => fixture.Frame(120, 40).Contains(
            "Security revision  Matches the last retained expected security revision", StringComparison.Ordinal),
            TimeSpan.FromSeconds(10)), fixture.Frame(120, 40));
        string recovery = fixture.Frame(120, 40);
        Assert.Contains("Current access ACL  5 entries", recovery, StringComparison.Ordinal);
        Assert.Contains("default:user:34567", recovery, StringComparison.Ordinal);
        Assert.DoesNotContain("group:23456", recovery, StringComparison.Ordinal);
    }

    [Fact]
    public void Linux_named_group_grant_reviews_the_existing_mask_before_apply()
    {
        LinuxX64Lanes.Require("Linux permission editing");
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Bound POSIX ACL changes require Linux."); return; }
        using var fixture = new TerminalSessionFixture("acl-mask");
        string path = Path.Join(fixture.Source, "acl-target.bin");
        File.WriteAllText(path, "original bytes");
        RunAclTool("setfacl", "-n", "-m", "u:23456:r--,m::r--", path);
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("acl-target.bin", StringComparison.Ordinal)));
        fixture.Key("End"); fixture.Key("A");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Identity  device", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("L");
        Assert.True(fixture.WaitFor(frame => frame.Contains("mask::", StringComparison.Ordinal) &&
            frame.Contains("user:23456", StringComparison.Ordinal)), fixture.Frame());
        if (!fixture.Frame().Contains("Binding  ext4", StringComparison.Ordinal))
        { Assert.Skip("A writable ext4 filesystem is required."); return; }
        fixture.Key("N");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Numeric UID >", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Tab");
        Assert.Contains("Numeric GID >", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Up"); fixture.Key("Up"); fixture.Key("Up");
        Assert.Contains("rwx (7)", fixture.Frame(), StringComparison.Ordinal);
        fixture.Type("34567"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REVIEW EXT4 ACCESS RULE", StringComparison.Ordinal) &&
            frame.Contains("Named group GID  34567", StringComparison.Ordinal)), fixture.Frame());
        string narrow = fixture.Frame(60, 18);
        Assert.Contains("Requested  rwx  ·  effective after mask r--", narrow, StringComparison.Ordinal);
        Assert.Contains("Mask  r-- before → r-- after", narrow, StringComparison.Ordinal);
        fixture.Key("Y");
        Assert.True(fixture.WaitIdle(() => fixture.Session!.Jobs.Any(job => job.Kind == JobKind.Permissions &&
            job.State.IsFinished())), fixture.Frame());
        var job = Assert.Single(fixture.Session!.Jobs, job => job.Kind == JobKind.Permissions);
        Assert.Equal(PermissionVerdict.Verified, Assert.Single(job.PermissionResults).Verdict);
        string acl = NativeAcl(path);
        Assert.Contains("group:34567:rwx", acl, StringComparison.Ordinal);
        Assert.Contains("mask::r--", acl, StringComparison.Ordinal);
        Assert.Equal("original bytes", File.ReadAllText(path));
    }

    private static string NativeAcl(string path) => RunAclTool("getfacl", "-ncp", path);

    private static string RunAclTool(string executable, params string[] arguments)
    {
        var start = new ProcessStartInfo(executable) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        string output = process.StandardOutput.ReadToEnd(), error = process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(10_000) && process.ExitCode == 0, error);
        return output;
    }
    [Fact]
    public void Extra_data_lists_bounded_names_and_sizes_and_rechecks_a_replaced_file()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("extra-data");
        string path = Path.Join(fixture.Source, "notes.bin");
        File.WriteAllText(path, "original bytes");
        string attribute = "user.filecat.answer";
        byte[] value = "hello"u8.ToArray();
        Assert.Equal(0, LinuxSet(path, attribute, value, value.Length, 0));
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.bin", StringComparison.Ordinal)));
        fixture.Key("End");
        fixture.Key("A");
        Assert.True(fixture.WaitFor(frame => frame.Contains("PROPERTIES / LOCAL ENTRY", StringComparison.Ordinal) &&
            frame.Contains("Identity  device", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("H Extra data", fixture.Frame(), StringComparison.OrdinalIgnoreCase);
        fixture.Key("H");
        Assert.True(fixture.WaitFor(frame => frame.Contains("EXTRA DATA / NAMES + SIZES", StringComparison.Ordinal) &&
            frame.Contains(attribute, StringComparison.Ordinal) && frame.Contains("held current item", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("No supplementary values were read", StringComparison.Ordinal) &&
            frame.Contains("held inode", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        fixture.Key("Enter");
        Assert.Contains("Exact name  \"" + attribute + "\"", fixture.Frame(60, 18), StringComparison.Ordinal);
        Assert.Contains("5 bytes", fixture.Frame(60, 18), StringComparison.Ordinal);
        fixture.Key("Escape");

        string replacement = Path.Join(fixture.Root, "fresh.bin");
        File.WriteAllText(replacement, "fresh bytes");
        File.Move(replacement, path, overwrite: true);
        fixture.Key("R");
        Assert.True(fixture.WaitFor(frame => frame.Contains("No extra items", StringComparison.Ordinal) &&
            frame.Contains("No extra data visible", StringComparison.Ordinal)), fixture.Frame());
        Assert.DoesNotContain(attribute, fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Contains("PROPERTIES / LOCAL ENTRY", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Equal("fresh bytes", File.ReadAllText(path));
        Assert.Empty(fixture.Journals());
    }

    [LibraryImport("libc", EntryPoint = "lsetxattr", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int LinuxSet(string path, string name, byte[] value, nint size, int flags);

    [Fact]
    public void Alt_Enter_reads_a_local_entry_and_R_reads_its_new_identity()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("properties");
        string path = Path.Join(fixture.Source, "data.bin");
        File.WriteAllBytes(path, new byte[1234]);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("data.bin", StringComparison.Ordinal)));
        fixture.Key("End");
        fixture.Key("A");
        ulong first = UnixFiles.Stat(path)!.Value.Inode;
        Assert.True(fixture.WaitFor(frame => frame.Contains("PROPERTIES / LOCAL ENTRY", StringComparison.Ordinal) &&
            frame.Contains("1,234 bytes", StringComparison.Ordinal) &&
            frame.Contains("-rw-r----- (640)", StringComparison.Ordinal) &&
            frame.Contains($"inode {first}", StringComparison.Ordinal)), fixture.Frame());
        // The device and inode as stat(1) and find -inum write them (the eighteenth review: hex and a grouped inode).
        ulong device = UnixFiles.Stat(path)!.Value.Device;
        Assert.Contains($"Identity  device {device >> 32}:{device & 0xffffffff}  inode {first}", fixture.Frame(),
            StringComparison.Ordinal);

        // The screen remains a snapshot until R; it must not describe a replacement as the old item.
        string replacement = Path.Join(fixture.Root, "replacement");
        File.WriteAllBytes(replacement, new byte[27]);
        File.Move(replacement, path, overwrite: true);
        ulong second = UnixFiles.Stat(path)!.Value.Inode;
        Assert.NotEqual(first, second);
        fixture.Key("R");
        Assert.True(fixture.WaitFor(frame => frame.Contains("27 bytes", StringComparison.Ordinal) &&
            frame.Contains($"inode {second}", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        Assert.Contains("ACTIVE", fixture.Frame(), StringComparison.Ordinal);
        Assert.Equal(27, new FileInfo(path).Length);
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void Alt_Enter_describes_a_broken_link_without_following_it()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("link-properties");
        string target = Path.Join(fixture.Destination, "missing.txt");
        string link = Path.Join(fixture.Source, "orphan");
        File.CreateSymbolicLink(link, target);
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("orphan", StringComparison.Ordinal)));
        fixture.Key("End");
        fixture.Key("Enter", KeyMods.Alt);
        Assert.True(fixture.WaitFor(frame => frame.Contains("Type  symbolic link", StringComparison.Ordinal) &&
            frame.Contains("Link target", StringComparison.Ordinal) &&
            frame.Contains("missing.txt", StringComparison.Ordinal) &&
            frame.Contains("not followed", StringComparison.Ordinal)), fixture.Frame());
        Assert.Null(UnixFiles.Stat(target));
        Assert.NotNull(UnixFiles.Stat(link));
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void One_mark_takes_precedence_and_several_marks_ask_for_one_item()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("marked-properties");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        File.WriteAllText(Path.Join(fixture.Source, "z.txt"), "z");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("z.txt", StringComparison.Ordinal)));
        fixture.Key("Home");
        fixture.Key("Down");
        fixture.Key("Space"); // mark a.txt; focus advances to z.txt
        fixture.Key("Enter", KeyMods.Alt);
        Assert.True(fixture.WaitFor(frame => frame.Contains("PROPERTIES / LOCAL ENTRY", StringComparison.Ordinal) &&
            frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        fixture.Key("A", KeyMods.Ctrl); // both files marked
        fixture.Key("Enter", KeyMods.Alt);
        string panel = fixture.Frame();
        Assert.Contains("Keep one mark", panel, StringComparison.Ordinal);
        Assert.Contains("ACTIVE", panel, StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void Linux_mode_review_cancel_then_apply_records_verified_original()
    {
        LinuxX64Lanes.Require("Linux permission editing");
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Bound mode changes require Linux."); return; }
        using var fixture = new TerminalSessionFixture("mode-review");
        string path = Path.Join(fixture.Source, "data.bin");
        File.WriteAllBytes(path, [0x41, 0x00, 0x61]);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("data.bin", StringComparison.Ordinal)));
        fixture.Key("End");
        fixture.Key("A");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Mode  -rw-r----- (640)", StringComparison.Ordinal)));
        fixture.Key("M");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Observed  0640", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("0600");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REVIEW MODE CHANGE", StringComparison.Ordinal) &&
            frame.Contains("After    0600", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead, File.GetUnixFileMode(path));
        Assert.Contains("Esc Back", fixture.Frame(), StringComparison.Ordinal);
        // Esc goes back one level (M-56): to the mode field, read again, with the mode typed; then to Properties.
        fixture.Key("Escape");
        Assert.True(fixture.WaitFor(frame => frame.Contains("New octal mode > 0600", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        Assert.Contains("PROPERTIES / LOCAL ENTRY", fixture.Frame(), StringComparison.Ordinal);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead, File.GetUnixFileMode(path));
        Assert.False(Directory.Exists(Path.Join(fixture.Paths!.Journals, "permissions")));

        fixture.Key("M");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Observed  0640", StringComparison.Ordinal)));
        fixture.Type("0600");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REVIEW MODE CHANGE", StringComparison.Ordinal)));
        fixture.Key("Y");
        Assert.True(fixture.WaitIdle(() => fixture.Session!.Jobs.Any(job => job.Kind == FileCat.Core.Jobs.JobKind.Permissions &&
            job.State.IsFinished())), fixture.Frame());
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        var job = Assert.Single(fixture.Session!.Jobs, job => job.Kind == JobKind.Permissions);
        Assert.Equal(FileCat.Core.Permissions.PermissionVerdict.Verified, Assert.Single(job.PermissionResults).Verdict);
        string journal = Assert.Single(Directory.EnumerateFiles(Path.Join(fixture.Paths.Journals, "permissions"), "*.fcj"));
        string receipt = File.ReadAllText(journal);
        Assert.Contains("\"t\":\"permission-intent\"", receipt, StringComparison.Ordinal);
        Assert.Contains("\"t\":\"permission-outcome\"", receipt, StringComparison.Ordinal);
        Assert.Contains("\"t\":\"end\"", receipt, StringComparison.Ordinal);
        Assert.Equal(new byte[] { 0x41, 0x00, 0x61 }, File.ReadAllBytes(path));

        // Simulate process death after the native result but before the durable end.
        File.WriteAllLines(journal, File.ReadAllLines(journal)[..^1]);
        Assert.Single(PermissionJournalRecovery.ScanUnix(fixture.Paths.Journals, TestContext.Current.CancellationToken));
        fixture.Key("F12");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Operations", StringComparison.Ordinal)));
        fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("INTERRUPTED JOBS / READ ONLY", StringComparison.Ordinal) &&
            frame.Contains("Permissions and ownership", StringComparison.Ordinal) &&
            frame.Contains("Call 1", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("R");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Current mode 0600", StringComparison.Ordinal) &&
            frame.Contains("matches the recorded native identity", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        string replacement = Path.Join(fixture.Root, "current-replacement");
        File.WriteAllText(replacement, "new object");
        File.SetUnixFileMode(replacement, UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        File.Move(replacement, path, overwrite: true);
        fixture.Key("R");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Current mode 0444", StringComparison.Ordinal) &&
            frame.Contains("DIFFERS from the recorded native identity", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal("new object", File.ReadAllText(path));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead, File.GetUnixFileMode(path));
    }

    [Fact]
    public void Linux_mode_review_refuses_replaced_name_before_native_write()
    {
        LinuxX64Lanes.Require("Linux permission editing");
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Bound mode changes require Linux."); return; }
        using var fixture = new TerminalSessionFixture("mode-replaced");
        string path = Path.Join(fixture.Source, "data.bin");
        File.WriteAllText(path, "original");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("data.bin", StringComparison.Ordinal)));
        fixture.Key("End");
        fixture.Key("A");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Mode  -rw------- (600)", StringComparison.Ordinal)));
        fixture.Key("M");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Observed  0600", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("0644");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REVIEW MODE CHANGE", StringComparison.Ordinal)));
        string replacement = Path.Join(fixture.Root, "replacement");
        File.WriteAllText(replacement, "sentinel");
        File.SetUnixFileMode(replacement, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(replacement, path, overwrite: true);
        fixture.Key("Y");
        Assert.True(fixture.WaitIdle(() => fixture.Session!.Jobs.Any(job => job.Kind == FileCat.Core.Jobs.JobKind.Permissions &&
            job.State.IsFinished())), fixture.Frame());
        Assert.Equal("sentinel", File.ReadAllText(path));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        var job = Assert.Single(fixture.Session!.Jobs, job => job.Kind == JobKind.Permissions);
        Assert.Equal(FileCat.Core.Permissions.PermissionVerdict.Conflict, Assert.Single(job.PermissionResults).Verdict);
    }

    [Fact]
    public void Linux_mode_review_shows_the_end_of_a_long_original_path_before_approval()
    {
        LinuxX64Lanes.Require("Linux permission editing");
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Bound mode changes require Linux."); return; }
        using var fixture = new TerminalSessionFixture("mode-long-path");
        string name = new string('x', 140) + ".bin";
        string path = Path.Join(fixture.Source, name);
        File.WriteAllText(path, "original");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        fixture.Start();
        // The panel cuts the long name in its middle and keeps its end (M-67).
        Assert.True(fixture.WaitFor(frame => frame.Contains("xxxxxx.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("A");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Mode  -rw-r----- (640)", StringComparison.Ordinal)));
        fixture.Key("M");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Observed  0640", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("0600");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REVIEW MODE CHANGE", StringComparison.Ordinal)), fixture.Frame());
        string review = fixture.Frame();
        Assert.Contains("Exact original path", review, StringComparison.Ordinal);
        Assert.Contains(".bin\"", review, StringComparison.Ordinal);
        Assert.Contains("Y Apply", review, StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead, File.GetUnixFileMode(path));
        Assert.Empty(fixture.Journals());
    }
}
