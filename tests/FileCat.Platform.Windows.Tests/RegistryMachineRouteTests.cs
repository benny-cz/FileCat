using System.ComponentModel;
using System.Security.AccessControl;
using System.Security;
using System.Security.Principal;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;
using Microsoft.Win32;

namespace FileCat.Platform.Windows.Tests;

/// <summary>TV-05 machine-hive checks. Only an opted-in administrator in a disposable Windows VM runs these.</summary>
public sealed class RegistryMachineRouteTests
{
    private sealed class Log : IRegistryStepLog
    {
        public int Intents;
        public int Intent(string op, string path, string? target = null) => ++Intents;
        public void Done(int step, StepOutcome outcome, string? message = null) { }
        public void Issue(JobIssue issue) { }
    }

    private static void RequireMachineFixture()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "TV-05 machine hives require Windows.");
        Assert.SkipWhen(Environment.GetEnvironmentVariable("FILECAT_TEST_TV05_MACHINE") != "1",
            "Set FILECAT_TEST_TV05_MACHINE=1 only in a disposable Windows VM.");
        Assert.SkipWhen(!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator),
            "TV-05 machine-hive fixtures require an elevated VM administrator.");
    }

    [Fact]
    public void Machine_views_keep_raw_bytes_and_reject_a_racing_writer_and_restricted_token()
    {
        RequireMachineFixture();
        string branch = "SOFTWARE\\FileCat-TV05-" + Guid.NewGuid().ToString("N");
        using var machine32 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
        using var machine64 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        byte[] bytes32 = [0, 0xff, 0x32];
        byte[] bytes64 = [0, 0xfe, 0x64];
        byte[] raced = [0, 0xfd, 0x42];
        byte[] desired = [0, 0xfc, 0x77];
        try
        {
            using (var key32 = machine32.CreateSubKey(branch, writable: true)!) RegistryRaw.Set(key32, "raw", 3, bytes32);
            using (var key64 = machine64.CreateSubKey(branch, writable: true)!) RegistryRaw.Set(key64, "raw", 3, bytes64);
            var path = "HKLM\\" + branch;
            var in32 = new Location(Schemes.Registry, path, session: "32");
            var in64 = new Location(Schemes.Registry, path, session: "64");
            using (var key = WindowsRegistryProvider.Open(in32, writable: false))
                Assert.Equal(bytes32, RegistryRaw.Read(key, "raw").Data);
            using (var key = WindowsRegistryProvider.Open(in64, writable: false))
                Assert.Equal(bytes64, RegistryRaw.Read(key, "raw").Data);

            // A second handle changes the machine value after review but before FileCat's expected-value check.
            var log = new Log();
            var stale = new RegistryChange(RegistryAction.SetValue, in64, "raw", new(3, bytes64), new(3, desired));
            Assert.Throws<RegistryConflictException>(() => RegistryChangeRunner.Apply(stale, log, () =>
            {
                Task.Run(() =>
                {
                    using var writerBase = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                    using var writer = writerBase.OpenSubKey(branch, writable: true)!;
                    RegistryRaw.Set(writer, "raw", 3, raced);
                }).GetAwaiter().GetResult();
            }, TestContext.Current.CancellationToken));
            Assert.Equal(0, log.Intents);
            using (var key = machine64.OpenSubKey(branch)!) Assert.Equal(raced, RegistryRaw.Read(key, "raw").Data);

            var reviewed = stale with { Expected = new(3, raced) };
            var inverse = RegistryChangeRunner.Apply(reviewed, new Log(), () => { }, TestContext.Current.CancellationToken);
            using (var key = machine64.OpenSubKey(branch)!) Assert.Equal(desired, RegistryRaw.Read(key, "raw").Data);
            Assert.NotNull(inverse);
            RegistryChangeRunner.Apply(inverse, new Log(), () => { }, TestContext.Current.CancellationToken);
            using (var key = machine64.OpenSubKey(branch)!) Assert.Equal(raced, RegistryRaw.Read(key, "raw").Data);

            // The same scope must refuse a normal user token even though its elevated creator can write it.
            Exception? denial = null;
            RegistryStandardUserTests.AsStandardUser(() =>
            {
                try
                {
                    RegistryChangeRunner.Apply(new RegistryChange(RegistryAction.SetValue, in64, "raw",
                        new(3, raced), new(3, desired)), new Log(), () => { }, TestContext.Current.CancellationToken);
                }
                catch (Exception ex) { denial = ex; }
            });
            Assert.True(denial is UnauthorizedAccessException or Win32Exception or SecurityException,
                $"Expected a native access refusal, got {denial?.GetType().Name ?? "success"}.");
            using (var key = machine64.OpenSubKey(branch)!) Assert.Equal(raced, RegistryRaw.Read(key, "raw").Data);
        }
        finally
        {
            machine32.DeleteSubKeyTree(branch, throwOnMissingSubKey: false);
            machine64.DeleteSubKeyTree(branch, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void Class_and_current_config_aliases_write_only_through_the_chosen_backing_key()
    {
        RequireMachineFixture();
        string name = "FileCat-TV05-" + Guid.NewGuid().ToString("N");
        string classesBranch = "SOFTWARE\\Classes\\" + name;
        string userClassesBranch = "Software\\Classes\\" + name;
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        try
        {
            using (var key = machine.CreateSubKey(classesBranch, writable: true)!) RegistryRaw.Set(key, "origin", 3, [1]);
            using (var key = Registry.CurrentUser.CreateSubKey(userClassesBranch, writable: true)!) RegistryRaw.Set(key, "origin", 3, [2]);
            using (var key = Registry.CurrentConfig.CreateSubKey(name, writable: true)!) RegistryRaw.Set(key, "origin", 3, [3]);

            string sid = WindowsIdentity.GetCurrent().User!.Value;
            var classes = new Location(Schemes.Registry, "HKCR\\" + name, session: "64");
            var targets = RegistryAliases.WritableTargets(classes);
            Assert.Equal(2, targets.Count);
            Assert.Contains(targets, t => t.Target.Path == "HKU\\" + sid + "_Classes\\" + name);
            Assert.Contains(targets, t => t.Target.Path == "HKLM\\SOFTWARE\\Classes\\" + name);
            Assert.Throws<InvalidOperationException>(() => WindowsRegistryProvider.Open(classes, writable: true));

            var machineTarget = Assert.Single(targets, t => t.Target.Path.StartsWith("HKLM\\", StringComparison.Ordinal));
            RegistryChangeRunner.Apply(new RegistryChange(RegistryAction.SetValue, machineTarget.Target, "origin",
                new(3, [1]), new(3, [4])), new Log(), () => { }, TestContext.Current.CancellationToken);
            using (var key = machine.OpenSubKey(classesBranch)!) Assert.Equal([4], RegistryRaw.Read(key, "origin").Data);
            using (var key = Registry.CurrentUser.OpenSubKey(userClassesBranch)!) Assert.Equal([2], RegistryRaw.Read(key, "origin").Data);

            var currentConfig = new Location(Schemes.Registry, "HKCC\\" + name, session: "64");
            var backing = Assert.Single(RegistryAliases.WritableTargets(currentConfig)).Target;
            Assert.StartsWith("HKLM\\SYSTEM\\", backing.Path, StringComparison.Ordinal);
            Assert.Throws<InvalidOperationException>(() => WindowsRegistryProvider.Open(currentConfig, writable: true));
            RegistryChangeRunner.Apply(new RegistryChange(RegistryAction.SetValue, backing, "origin",
                new(3, [3]), new(3, [5])), new Log(), () => { }, TestContext.Current.CancellationToken);
            using (var key = Registry.CurrentConfig.OpenSubKey(name)!) Assert.Equal([5], RegistryRaw.Read(key, "origin").Data);
        }
        finally
        {
            Registry.CurrentConfig.DeleteSubKeyTree(name, throwOnMissingSubKey: false);
            Registry.CurrentUser.DeleteSubKeyTree(userClassesBranch, throwOnMissingSubKey: false);
            machine.DeleteSubKeyTree(classesBranch, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void Machine_subtree_link_is_not_traversed_and_its_target_survives()
    {
        RequireMachineFixture();
        string branch = "SOFTWARE\\FileCat-TV05-" + Guid.NewGuid().ToString("N");
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        try
        {
            using var root = machine.CreateSubKey(branch, writable: true)!;
            using (var target = root.CreateSubKey("target", writable: true)!) RegistryRaw.Set(target, "keep", 3, [0x51]);
            using (var zone = root.CreateSubKey("zone", writable: true)!)
                Assert.True(RegistryHardeningTests.TryCreateLink(zone, "link", @"\REGISTRY\MACHINE\" + branch + @"\target"),
                    "The elevated disposable VM must admit the machine Registry link fixture.");

            var parent = new Location(Schemes.Registry, "HKLM\\" + branch, session: "64");
            var zoneLocation = parent.WithPath(parent.Path + "\\zone");
            var tree = RegistryTree.Scan(zoneLocation, TestContext.Current.CancellationToken);
            Assert.Equal(1, tree.LinkCount);
            Assert.Throws<RegistryLinkException>(() =>
            {
                using var link = WindowsRegistryProvider.Open(
                    zoneLocation.WithPath(zoneLocation.Path + "\\link"), writable: false);
            });
            RegistryChangeRunner.Apply(new RegistryChange(RegistryAction.DeleteKey, parent, "zone",
                TreeDigest: RegistryTree.Digest(tree)), new Log(), () => { }, TestContext.Current.CancellationToken);

            using (var removed = root.OpenSubKey("zone")) Assert.Null(removed);
            using (var target = root.OpenSubKey("target")!) Assert.Equal([0x51], RegistryRaw.Read(target, "keep").Data);
        }
        finally
        {
            // If an assertion fails, delete the link itself before deleting its parent; never follow its target.
            using (var root = machine.OpenSubKey(branch, writable: true))
            using (var zone = root?.OpenSubKey("zone", writable: true))
                if (zone is not null && RegistryRaw.SubKeyExists(zone, "link"))
                {
                    using var link = RegistryRaw.OpenForDelete(zone, "link");
                    if (RegistryRaw.IsLink(link)) RegistryRaw.DeleteOpenKey(link);
                }
            machine.DeleteSubKeyTree(branch, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void Explicit_machine_acl_denial_rejects_a_write_without_changing_the_value()
    {
        RequireMachineFixture();
        string branch = "SOFTWARE\\FileCat-TV05-" + Guid.NewGuid().ToString("N");
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        var deny = new RegistryAccessRule(WindowsIdentity.GetCurrent().User!, RegistryRights.SetValue, AccessControlType.Deny);
        using (var created = machine.CreateSubKey(branch, writable: true)!) RegistryRaw.Set(created, "raw", 3, [0x31]);
        try
        {
            using (var key = machine.OpenSubKey(branch, RegistryKeyPermissionCheck.ReadWriteSubTree,
                RegistryRights.ChangePermissions | RegistryRights.ReadKey)!)
            {
                var security = key.GetAccessControl();
                security.AddAccessRule(deny);
                key.SetAccessControl(security);
            }

            var location = new Location(Schemes.Registry, "HKLM\\" + branch, session: "64");
            var log = new Log();
            Exception? refusal = Record.Exception(() => RegistryChangeRunner.Apply(
                new RegistryChange(RegistryAction.SetValue, location, "raw", new(3, [0x31]), new(3, [0x32])),
                log, () => { }, TestContext.Current.CancellationToken));
            Assert.True(refusal is UnauthorizedAccessException or Win32Exception or SecurityException,
                $"Expected a native ACL refusal, got {refusal?.GetType().Name ?? "success"}.");
            Assert.Equal(0, log.Intents);
            using var unchanged = machine.OpenSubKey(branch)!;
            Assert.Equal([0x31], RegistryRaw.Read(unchanged, "raw").Data);
        }
        finally
        {
            using (var key = machine.OpenSubKey(branch, RegistryKeyPermissionCheck.ReadWriteSubTree,
                RegistryRights.ChangePermissions | RegistryRights.ReadKey))
                if (key is not null)
                {
                    var security = key.GetAccessControl();
                    security.RemoveAccessRule(deny);
                    key.SetAccessControl(security);
                }
            machine.DeleteSubKeyTree(branch, throwOnMissingSubKey: false);
        }
    }
}
