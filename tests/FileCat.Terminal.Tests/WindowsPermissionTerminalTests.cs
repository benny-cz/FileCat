using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.RegularExpressions;
using FileCat.Core.Analysis;
using FileCat.Core.Archives;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Permissions;
using FileCat.Core.Records;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Platform.Windows;
using FileCat.Platform.Windows.Permissions;
using Microsoft.Win32;

namespace FileCat.Terminal.Tests;

public sealed partial class WindowsPermissionTerminalTests
{
    private const string Interactive = "S-1-5-4", Users = "S-1-5-32-545", Guests = "S-1-5-32-546";
    private const uint ReadMask = 0x120089, ReadAndExecuteMask = 0x1200A9;

    [Fact]
    public void Mtp_panel_browses_without_admitting_device_mutations_or_creating_a_journal()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("MTP browsing requires Windows."); return; }
        using var paths = new WindowsTestPaths();
        string returnFolder = Path.Join(paths.Left, "return");
        Directory.CreateDirectory(returnFolder);
        string targetFolder = Path.Join(paths.Right, "target");
        Directory.CreateDirectory(targetFolder);
        var pending = new ConcurrentQueue<Action>();
        var owner = new OwnerDispatcher(action => pending.Enqueue(action));
        using var session = new LocalTerminalSession(paths, owner);
        string Frame(int width = 80, int height = 24)
        {
            while (pending.TryDequeue(out var callback)) callback();
            return session.Render(width, height).AsMonospaceText();
        }
        void Key(string key, KeyMods mods = KeyMods.None) => session.OnKey(new KeyChord(key, mods), null);
        try
        {
            Key("L", KeyMods.Ctrl); Key("U", KeyMods.Ctrl); session.OnPaste("mtp:"); Key("Enter");
            Assert.Contains("Phones and cameras", Frame(), StringComparison.Ordinal);
            Assert.Contains("MTP READ ONLY", Frame(60, 18), StringComparison.Ordinal);
            Key("Tab"); Key("L", KeyMods.Ctrl); Key("U", KeyMods.Ctrl);
            session.OnPaste(targetFolder); Key("Enter"); Key("Tab");
            Key("F5");
            string rootCopy = Frame();
            Assert.True(rootCopy.Contains("Mark or focus device files or folders to copy", StringComparison.Ordinal),
                string.Join(" | ", rootCopy.Split('\n').TakeLast(4)));
            Key("F8");
            Assert.Contains("Open a storage and focus one device file before F8", Frame(), StringComparison.Ordinal);
            Key("F7");
            Assert.Contains("Device changes need a reviewed MTP route", Frame(), StringComparison.Ordinal);
            Key("R");
            Assert.Contains("Reading the device listing again", Frame(), StringComparison.Ordinal);
            Key("C");
            Assert.Contains("Read this device listing again", Frame(), StringComparison.Ordinal);
            Assert.DoesNotContain("Review copy", Frame(), StringComparison.Ordinal);
            Key("Escape");
            Key("Tab");
            Assert.Contains("TARGET device rejects writes", Frame(60, 18), StringComparison.Ordinal);
            Key("C");
            Assert.DoesNotContain("Review copy to TARGET", Frame(), StringComparison.Ordinal);
            Key("Escape");
            Key("F5");
            Assert.Contains("TARGET device unchanged", Frame(), StringComparison.Ordinal);
            Key("F6");
            Assert.Contains("TARGET device unchanged", Frame(), StringComparison.Ordinal);
            Key("Tab");
            Key("L", KeyMods.Ctrl); Key("U", KeyMods.Ctrl); session.OnPaste("mtp:untrusted-id"); Key("Enter");
            Assert.Contains("Use mtp: to list devices", Frame(), StringComparison.Ordinal);
            Key("L", KeyMods.Ctrl); Key("U", KeyMods.Ctrl); session.OnPaste(returnFolder); Key("Enter");
            string returned = Frame();
            Assert.True(returned.Contains("Opened", StringComparison.Ordinal), string.Join(" | ", returned.Split('\n').TakeLast(4)));
            Assert.Empty(session.Jobs);
            Assert.Empty(Directory.EnumerateFiles(paths.Journals, "*.fcj", SearchOption.AllDirectories));
        }
        finally { owner.Stop(); }
    }

    [Fact]
    public void Registry_panel_opens_typed_keys_and_refuses_file_mutations_without_a_journal()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Registry browsing requires Windows."); return; }
        using var paths = new WindowsTestPaths();
        string returnFolder = Path.Join(paths.Left, "return");
        Directory.CreateDirectory(returnFolder);
        Directory.CreateDirectory(Path.Join(returnFolder, "HKCU"));
        var pending = new ConcurrentQueue<Action>();
        var owner = new OwnerDispatcher(action => pending.Enqueue(action));
        using var session = new LocalTerminalSession(paths, owner);
        string Frame(int width = 80, int height = 24)
        {
            while (pending.TryDequeue(out var callback)) callback();
            return session.Render(width, height).AsMonospaceText();
        }
        bool Wait(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(15));
        void Key(string key, KeyMods mods = KeyMods.None) => session.OnKey(new KeyChord(key, mods), null);
        try
        {
            Assert.True(Wait(frame => frame.Contains("ACTIVE", StringComparison.Ordinal)), Frame());
            Key("L", KeyMods.Ctrl); Key("U", KeyMods.Ctrl); session.OnPaste("reg:"); Key("Enter");
            Assert.True(Wait(frame => frame.Contains("Registry", StringComparison.Ordinal) &&
                frame.Contains("HKCU", StringComparison.Ordinal)), Frame());
            Key("Home"); Key("A");
            Assert.Contains("REGISTRY / READ-ONLY EVIDENCE", Frame(60, 18), StringComparison.Ordinal);
            Assert.Contains("No Registry value or key is changed", Frame(80, 24), StringComparison.Ordinal);
            Key("Escape");
            Key("L", KeyMods.Ctrl); Key("U", KeyMods.Ctrl);
            session.OnPaste("reg:HKCU\\Software"); Key("Enter");
            Assert.True(Wait(frame => frame.Contains("[1:Software]", StringComparison.Ordinal) &&
                frame.Contains("Registry", StringComparison.Ordinal)), Frame());
            Assert.True(SpinWait.SpinUntil(() => { Frame(); return session.ActiveListingReady; },
                TimeSpan.FromSeconds(15)), Frame());
            Assert.Contains("Registry HKCU F7 New key", Frame(60, 18), StringComparison.Ordinal);
            Key("F5");
            Assert.Contains("Registry file actions are unavailable", Frame(), StringComparison.Ordinal);
            Key("F8");
            Assert.Contains("Registry file actions are unavailable", Frame(), StringComparison.Ordinal);
            Key("T");
            Assert.Contains("REGISTRY / NEW VALUE NAME", Frame(), StringComparison.Ordinal);
            Key("Escape");
            Assert.Empty(session.Jobs);
            Assert.Empty(Directory.EnumerateFiles(paths.Journals, "*.fcj", SearchOption.AllDirectories));
            Key("L", KeyMods.Ctrl); Key("U", KeyMods.Ctrl);
            session.OnPaste(returnFolder); Key("Enter");
            Assert.True(Wait(frame => frame.Contains("[1:return]", StringComparison.Ordinal)), Frame());
            Key("L", KeyMods.Ctrl); Key("U", KeyMods.Ctrl); session.OnPaste("HKCU"); Key("Enter");
            Assert.True(Wait(frame => frame.Contains("[1:HKCU]", StringComparison.Ordinal) &&
                !frame.Contains("Registry ›", StringComparison.Ordinal)), Frame());
            Key("L", KeyMods.Ctrl); Key("U", KeyMods.Ctrl); session.OnPaste(returnFolder); Key("Enter");
            Assert.True(Wait(frame => frame.Contains("[1:return]", StringComparison.Ordinal)), Frame());
            Key("Tab");
            Key("L", KeyMods.Ctrl); Key("U", KeyMods.Ctrl); session.OnPaste("reg:"); Key("Enter");
            Assert.True(Wait(frame => frame.Contains("ACTIVE R", StringComparison.Ordinal) &&
                frame.Contains("HKCU", StringComparison.Ordinal)), Frame());
            Key("Tab"); Key("F5");
            Assert.Contains("Registry panel cannot receive file transfers", Frame(), StringComparison.Ordinal);
            Assert.Empty(session.Jobs);
            Assert.Empty(Directory.EnumerateFiles(paths.Journals, "*.fcj", SearchOption.AllDirectories));
        }
        finally { owner.Stop(); }
    }

    [Fact]
    public void Registry_create_key_reviews_exact_HKCU_target_journals_and_undoes_only_the_empty_key()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Registry mutation requires Windows."); return; }
        string fixture = @"Software\FileCat-Tests\TerminalRegistryCreate-" + Guid.NewGuid().ToString("N");
        using (Registry.CurrentUser.CreateSubKey(fixture)) { }
        try
        {
            using var paths = new WindowsTestPaths();
            var pending = new ConcurrentQueue<Action>();
            var owner = new OwnerDispatcher(action => pending.Enqueue(action));
            using var session = new LocalTerminalSession(paths, owner);
            string Frame(int width = 80, int height = 24)
            {
                while (pending.TryDequeue(out var callback)) callback();
                return session.Render(width, height).AsMonospaceText();
            }
            bool Wait(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(15));
            void Key(string key, KeyMods mods = KeyMods.None) => session.OnKey(new KeyChord(key, mods), null);
            void NewKey(string name)
            {
                Key("F7");
                Assert.True(Frame().Contains("REGISTRY / NEW HKCU KEY", StringComparison.Ordinal), Frame());
                session.OnPaste(name);
                Assert.Contains(name, Frame(), StringComparison.Ordinal);
                Key("Enter");
            }
            try
            {
                Assert.True(Wait(frame => frame.Contains("ACTIVE", StringComparison.Ordinal)), Frame());
                Key("L", KeyMods.Ctrl); Key("U", KeyMods.Ctrl);
                session.OnPaste(@"reg:HKCU\" + fixture); Key("Enter");
                Assert.True(Wait(frame => frame.Contains("F7 New HKCU key", StringComparison.Ordinal)), Frame());
                Assert.True(SpinWait.SpinUntil(() => { Frame(); return session.ActiveListingReady; },
                    TimeSpan.FromSeconds(15)), Frame());
                NewKey("cancelled");
                string compactReview = Frame(60, 18);
                Assert.Contains("REGISTRY / REVIEW NEW KEY", compactReview, StringComparison.Ordinal);
                Assert.Contains("PARENT key", compactReview, StringComparison.Ordinal);
                Key("End");
                Assert.Contains("OUTCOME", Frame(60, 18), StringComparison.Ordinal);
                Key("Home");
                string review = Frame(120, 40);
                Assert.Contains(TerminalText.PathEvidence(@"HKCU\" + fixture + @"\cancelled"),
                    review, StringComparison.Ordinal);
                Assert.Contains("CONFLICT  Existing key refuses", review, StringComparison.Ordinal);
                session.OnPaste("Y");
                Assert.Contains("REGISTRY / REVIEW NEW KEY", Frame(), StringComparison.Ordinal);
                Key("Escape"); Key("Escape");
                using (var missing = Registry.CurrentUser.OpenSubKey(fixture + @"\cancelled")) Assert.Null(missing);
                Assert.Empty(session.Jobs);
                Assert.Empty(Directory.EnumerateFiles(paths.Journals, "*.fcj", SearchOption.AllDirectories));

                using (var parent = Registry.CurrentUser.OpenSubKey(fixture, writable: true)!)
                using (parent.CreateSubKey("occupied")) { }
                NewKey("occupied");
                Assert.Contains("already exists", Frame(), StringComparison.Ordinal);
                Key("Escape");
                Assert.Empty(session.Jobs);

                NewKey("raced");
                Assert.Contains("REGISTRY / REVIEW NEW KEY", Frame(), StringComparison.Ordinal);
                using (Registry.CurrentUser.CreateSubKey(fixture + @"\raced")) { }
                Key("Y");
                string changed = Frame();
                Assert.True(changed.Contains("already exists", StringComparison.Ordinal) ||
                    changed.Contains("listing changed", StringComparison.Ordinal), changed);
                Key("Escape"); Key("Escape");
                Assert.Empty(session.Jobs);
                Registry.CurrentUser.DeleteSubKeyTree(fixture + @"\raced", throwOnMissingSubKey: false);

                NewKey("created");
                Assert.Contains("REGISTRY / REVIEW NEW KEY", Frame(), StringComparison.Ordinal);
                Key("Y");
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    Frame();
                    return session.Jobs.Any(job => job.Kind == JobKind.Registry && job.State.IsFinished());
                }, TimeSpan.FromSeconds(20)), Frame());
                var created = Assert.Single(session.Jobs, job => job.Kind == JobKind.Registry);
                Assert.Equal(JobState.Completed, created.State);
                Assert.True(created.CanUndo);
                using (var actual = Registry.CurrentUser.OpenSubKey(fixture + @"\created")) Assert.NotNull(actual);
                string journal = File.ReadAllText(Assert.Single(Directory.EnumerateFiles(paths.Journals, "job-*.fcj")));
                Assert.Contains("reg-create-key", journal, StringComparison.Ordinal);
                Assert.Contains("\"t\":\"end\"", journal, StringComparison.Ordinal);

                Key("Z", KeyMods.Ctrl);
                Assert.Contains("Delete key", Frame(), StringComparison.Ordinal);
                Key("Enter");
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    Frame();
                    return session.Jobs.Count(job => job.Kind == JobKind.Registry && job.State.IsFinished()) == 2;
                }, TimeSpan.FromSeconds(20)), Frame());
                using (var removed = Registry.CurrentUser.OpenSubKey(fixture + @"\created")) Assert.Null(removed);
                Assert.Equal(2, Directory.EnumerateFiles(paths.Journals, "job-*.fcj").Count());

                Assert.True(SpinWait.SpinUntil(() => { Frame(); return session.ActiveListingReady; },
                    TimeSpan.FromSeconds(15)), Frame());
                NewKey("guarded"); Key("Y");
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    Frame();
                    return session.Jobs.Count(job => job.Kind == JobKind.Registry && job.State.IsFinished()) == 3;
                }, TimeSpan.FromSeconds(20)), Frame());
                using (var key = Registry.CurrentUser.OpenSubKey(fixture + @"\guarded", writable: true)!)
                    key.SetValue("changed-after-create", "keep me");
                Key("Z", KeyMods.Ctrl); Key("Enter");
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    Frame();
                    return session.Jobs.Count(job => job.Kind == JobKind.Registry && job.State.IsFinished()) == 4;
                }, TimeSpan.FromSeconds(20)), Frame());
                var refusedUndo = Assert.Single(session.Jobs, job => job.Kind == JobKind.Registry &&
                    job.Request.UndoPlan is not null && job.State == JobState.Failed);
                Assert.Contains(refusedUndo.ReadIssues(0, 10), issue =>
                    issue.Message.ToString().Contains("changed since confirmation", StringComparison.OrdinalIgnoreCase));
                using (var kept = Registry.CurrentUser.OpenSubKey(fixture + @"\guarded"))
                    Assert.Equal("keep me", kept?.GetValue("changed-after-create"));
            }
            finally { owner.Stop(); }
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(fixture, throwOnMissingSubKey: false); }
    }

    [Fact]
    public void Registry_value_delete_requires_exact_snapshot_and_word_then_restores_only_that_value()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Registry mutation requires Windows."); return; }
        string fixture = @"Software\FileCat-Tests\TerminalRegistryValue-" + Guid.NewGuid().ToString("N");
        byte[] before = [0x00, 0x1B, 0xFF];
        byte[] changed = [0x10, 0x20, 0x30, 0x40];
        using (var key = Registry.CurrentUser.CreateSubKey(fixture)!)
        {
            key.SetValue("data", before, RegistryValueKind.Binary);
            key.SetValue("keep", "neighbor");
            using (key.CreateSubKey("child")) { }
        }
        try
        {
            using var paths = new WindowsTestPaths();
            var pending = new ConcurrentQueue<Action>();
            var owner = new OwnerDispatcher(action => pending.Enqueue(action));
            using var session = new LocalTerminalSession(paths, owner);
            string Frame(int width = 80, int height = 24)
            {
                while (pending.TryDequeue(out var callback)) callback();
                return session.Render(width, height).AsMonospaceText();
            }
            bool Wait(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(15));
            void Key(string key, KeyMods mods = KeyMods.None) => session.OnKey(new KeyChord(key, mods), null);
            void FocusValue()
            {
                Key("S"); session.OnPaste("data"); Key("Enter");
                Assert.True(Wait(frame => frame.Contains("Found \"data\"", StringComparison.Ordinal) ||
                    frame.Contains("Only \"data\"", StringComparison.Ordinal)), Frame());
            }
            void OpenDeletion()
            {
                Key("F8");
                Assert.True(Wait(frame => frame.Contains("EXACT bytes", StringComparison.Ordinal) &&
                    frame.Contains("REG_BINARY", StringComparison.Ordinal)), Frame());
            }
            try
            {
                Assert.True(Wait(frame => frame.Contains("ACTIVE", StringComparison.Ordinal)), Frame());
                Key("L", KeyMods.Ctrl); Key("U", KeyMods.Ctrl);
                session.OnPaste(@"reg:HKCU\" + fixture); Key("Enter");
                Assert.True(SpinWait.SpinUntil(() => { Frame(); return session.ActiveListingReady; },
                    TimeSpan.FromSeconds(15)), Frame());
                FocusValue(); OpenDeletion();
                Assert.Contains(Convert.ToHexString(SHA256.HashData(before)), Frame(120, 40), StringComparison.Ordinal);
                Key("End"); Assert.Contains("OUTCOME", Frame(60, 18), StringComparison.Ordinal); Key("Home");
                // The one rule (M-44): the word, then Enter; Enter alone, or a bare Y, deletes nothing.
                Key("Enter");
                Assert.Contains("Type delete", Frame(), StringComparison.Ordinal);
                session.OnPaste("DELETE\nF8");
                Assert.Empty(session.Jobs);
                Key("Escape");
                using (var key = Registry.CurrentUser.OpenSubKey(fixture)!)
                    Assert.Equal(before, Assert.IsType<byte[]>(key.GetValue("data")));
                Assert.Empty(Directory.EnumerateFiles(paths.Journals, "*.fcj", SearchOption.AllDirectories));

                OpenDeletion(); session.OnPaste("DELETE");
                using (var key = Registry.CurrentUser.OpenSubKey(fixture, writable: true)!)
                    key.SetValue("data", changed, RegistryValueKind.Binary);
                Key("Enter");
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    Frame();
                    return session.Jobs.Any(job => job.Kind == JobKind.Registry && job.State.IsFinished());
                }, TimeSpan.FromSeconds(20)), Frame());
                var refused = Assert.Single(session.Jobs, job => job.Kind == JobKind.Registry);
                Assert.Equal(JobState.Failed, refused.State);
                Assert.Contains(refused.ReadIssues(0, 10), issue =>
                    issue.Message.ToString().Contains("changed since it was read", StringComparison.OrdinalIgnoreCase));
                using (var key = Registry.CurrentUser.OpenSubKey(fixture)!)
                    Assert.Equal(changed, Assert.IsType<byte[]>(key.GetValue("data")));

                Assert.True(SpinWait.SpinUntil(() => { Frame(); return session.ActiveListingReady; },
                    TimeSpan.FromSeconds(15)), Frame());
                FocusValue(); OpenDeletion(); session.OnPaste("DELETE"); Key("Enter");
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    Frame();
                    return session.Jobs.Count(job => job.Kind == JobKind.Registry && job.State.IsFinished()) == 2;
                }, TimeSpan.FromSeconds(20)), Frame());
                Assert.Contains(session.Jobs, job => job.Kind == JobKind.Registry && job.State == JobState.Completed);
                using (var key = Registry.CurrentUser.OpenSubKey(fixture)!)
                {
                    Assert.Null(key.GetValue("data"));
                    Assert.Equal("neighbor", key.GetValue("keep"));
                    using var child = key.OpenSubKey("child"); Assert.NotNull(child);
                }
                Assert.Contains(Directory.EnumerateFiles(paths.Journals, "job-*.fcj"), path =>
                    File.ReadAllText(path).Contains("reg-delete-value", StringComparison.Ordinal));

                Key("Z", KeyMods.Ctrl); Key("Enter");
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    Frame();
                    return session.Jobs.Count(job => job.Kind == JobKind.Registry && job.State.IsFinished()) == 3;
                }, TimeSpan.FromSeconds(20)), Frame());
                using (var key = Registry.CurrentUser.OpenSubKey(fixture)!)
                {
                    Assert.Equal(changed, Assert.IsType<byte[]>(key.GetValue("data")));
                    Assert.Equal(RegistryValueKind.Binary, key.GetValueKind("data"));
                    Assert.Equal("neighbor", key.GetValue("keep"));
                }
            }
            finally { owner.Stop(); }
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(fixture, throwOnMissingSubKey: false); }
    }

    [Fact]
    public void Registry_new_value_reviews_type_and_bytes_refuses_conflicts_and_undoes_exact_creation()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Registry mutation requires Windows."); return; }
        string fixture = @"Software\FileCat-Tests\TerminalRegistryNewValue-" + Guid.NewGuid().ToString("N");
        using (var key = Registry.CurrentUser.CreateSubKey(fixture)!) key.SetValue("occupied", "keep");
        try
        {
            using var paths = new WindowsTestPaths();
            var pending = new ConcurrentQueue<Action>();
            var owner = new OwnerDispatcher(action => pending.Enqueue(action));
            using var session = new LocalTerminalSession(paths, owner);
            string Frame(int width = 80, int height = 24)
            {
                while (pending.TryDequeue(out var callback)) callback();
                return session.Render(width, height).AsMonospaceText();
            }
            bool Wait(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(15));
            void Key(string key, KeyMods mods = KeyMods.None) => session.OnKey(new KeyChord(key, mods), null);
            void Name(string name)
            {
                Key("T"); Assert.Contains("REGISTRY / NEW VALUE NAME", Frame(), StringComparison.Ordinal);
                session.OnPaste(name); Key("Enter");
                Assert.Contains("REGISTRY / NEW VALUE DATA", Frame(), StringComparison.Ordinal);
            }
            try
            {
                Assert.True(Wait(frame => frame.Contains("ACTIVE", StringComparison.Ordinal)), Frame());
                Key("L", KeyMods.Ctrl); Key("U", KeyMods.Ctrl);
                session.OnPaste(@"reg:HKCU\" + fixture); Key("Enter");
                Assert.True(SpinWait.SpinUntil(() => { Frame(); return session.ActiveListingReady; },
                    TimeSpan.FromSeconds(15)), Frame());
                Name("draft");
                session.OnPaste("\uD800"); Key("Enter");
                Assert.Contains("invalid Unicode", Frame(), StringComparison.Ordinal);
                Key("U", KeyMods.Ctrl); session.OnPaste("hello"); Key("Enter");
                Assert.Contains("REGISTRY / REVIEW NEW VALUE", Frame(60, 18), StringComparison.Ordinal);
                Assert.Contains("REG_SZ", Frame(120, 40), StringComparison.Ordinal);
                Key("End"); Assert.Contains("OUTCOME", Frame(60, 18), StringComparison.Ordinal); Key("Home");
                session.OnPaste("Y");
                Assert.Contains("REGISTRY / REVIEW NEW VALUE", Frame(), StringComparison.Ordinal);
                Key("Escape"); Key("Escape"); Key("Escape");
                using (var key = Registry.CurrentUser.OpenSubKey(fixture)!) Assert.Null(key.GetValue("draft"));
                Assert.Empty(session.Jobs);
                Assert.Empty(Directory.EnumerateFiles(paths.Journals, "*.fcj", SearchOption.AllDirectories));

                Key("T"); session.OnPaste("occupied"); Key("Enter");
                Assert.Contains("already exists", Frame(), StringComparison.Ordinal);
                Key("Escape");
                Assert.Empty(session.Jobs);

                Name("number"); Key("Tab"); session.OnPaste("0x2A"); Key("Enter");
                string review = Frame(120, 40);
                Assert.Contains("REG_DWORD", review, StringComparison.Ordinal);
                Assert.Contains(Convert.ToHexString(SHA256.HashData(BitConverter.GetBytes(42u))), review,
                    StringComparison.Ordinal);
                Assert.Contains("CONFLICT  Existing value refuses", review, StringComparison.Ordinal);
                Key("Y");
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    Frame(); return session.Jobs.Any(job => job.Kind == JobKind.Registry && job.State.IsFinished());
                }, TimeSpan.FromSeconds(20)), Frame());
                var created = Assert.Single(session.Jobs, job => job.Kind == JobKind.Registry);
                Assert.Equal(JobState.Completed, created.State);
                Assert.True(created.CanUndo);
                using (var key = Registry.CurrentUser.OpenSubKey(fixture)!)
                {
                    var exact = RegistryRaw.Read(key, "number");
                    Assert.Equal(4u, exact.Type);
                    Assert.Equal(BitConverter.GetBytes(42u), exact.Data);
                    Assert.Equal("keep", key.GetValue("occupied"));
                }
                string journal = File.ReadAllText(Assert.Single(Directory.EnumerateFiles(paths.Journals, "job-*.fcj")));
                Assert.Contains("reg-set", journal, StringComparison.Ordinal);

                Key("Z", KeyMods.Ctrl);
                Assert.Contains("Delete value", Frame(), StringComparison.Ordinal);
                Key("Enter");
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    Frame(); return session.Jobs.Count(job => job.Kind == JobKind.Registry && job.State.IsFinished()) == 2;
                }, TimeSpan.FromSeconds(20)), Frame());
                using (var key = Registry.CurrentUser.OpenSubKey(fixture)!) Assert.Null(key.GetValue("number"));

                Assert.True(SpinWait.SpinUntil(() => { Frame(); return session.ActiveListingReady; },
                    TimeSpan.FromSeconds(15)), Frame());
                Name("blob"); Key("Tab"); Key("Tab"); session.OnPaste("00 FF 2A"); Key("Enter");
                Assert.Contains("REG_BINARY", Frame(120, 40), StringComparison.Ordinal);
                Key("Y");
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    Frame(); return session.Jobs.Count(job => job.Kind == JobKind.Registry && job.State.IsFinished()) == 3;
                }, TimeSpan.FromSeconds(20)), Frame());
                using (var key = Registry.CurrentUser.OpenSubKey(fixture)!)
                {
                    var exact = RegistryRaw.Read(key, "blob");
                    Assert.Equal(3u, exact.Type);
                    Assert.Equal([0x00, 0xFF, 0x2A], exact.Data);
                }
                Key("Z", KeyMods.Ctrl); Key("Enter");
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    Frame(); return session.Jobs.Count(job => job.Kind == JobKind.Registry && job.State.IsFinished()) == 4;
                }, TimeSpan.FromSeconds(20)), Frame());
                using (var key = Registry.CurrentUser.OpenSubKey(fixture)!) Assert.Null(key.GetValue("blob"));
                Assert.True(SpinWait.SpinUntil(() => { Frame(); return session.ActiveListingReady; },
                    TimeSpan.FromSeconds(15)), Frame());
                Name("race"); session.OnPaste("text"); Key("Enter");
                using (var key = Registry.CurrentUser.OpenSubKey(fixture, writable: true)!) key.SetValue("race", "outside");
                Key("Y");
                string changed = Frame();
                Assert.True(changed.Contains("already exists", StringComparison.Ordinal) ||
                    changed.Contains("listing changed", StringComparison.Ordinal), changed);
                Assert.Equal(4, session.Jobs.Count);
                using (var key = Registry.CurrentUser.OpenSubKey(fixture)!) Assert.Equal("outside", key.GetValue("race"));
                Key("Escape"); Key("Escape"); Key("Escape");
            }
            finally { owner.Stop(); }
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(fixture, throwOnMissingSubKey: false); }
    }

    [Fact]
    public void Registry_F4_edits_only_exact_captured_value_and_guarded_undo_restores_it()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Registry mutation requires Windows."); return; }
        string fixture = @"Software\FileCat-Tests\TerminalRegistryEditValue-" + Guid.NewGuid().ToString("N");
        byte[] original = [0x00, 0x1B, 0xFF];
        byte[] outside = [0x10, 0x20];
        byte[] desired = [0xA1, 0xB2, 0xC3];
        using (var key = Registry.CurrentUser.CreateSubKey(fixture)!)
        {
            key.SetValue("data", original, RegistryValueKind.Binary);
            key.SetValue("keep", "neighbor");
        }
        try
        {
            using var paths = new WindowsTestPaths();
            var pending = new ConcurrentQueue<Action>();
            var owner = new OwnerDispatcher(action => pending.Enqueue(action));
            using var session = new LocalTerminalSession(paths, owner);
            string Frame(int width = 80, int height = 24)
            {
                while (pending.TryDequeue(out var callback)) callback();
                return session.Render(width, height).AsMonospaceText();
            }
            bool Wait(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(15));
            void Key(string key, KeyMods mods = KeyMods.None) => session.OnKey(new KeyChord(key, mods), null);
            void FocusValue()
            {
                Key("S"); session.OnPaste("data"); Key("Enter");
                Assert.True(Wait(frame => frame.Contains("Found \"data\"", StringComparison.Ordinal) ||
                    frame.Contains("Only \"data\"", StringComparison.Ordinal)), Frame());
            }
            void OpenEdit()
            {
                Key("F4");
                Assert.True(Wait(frame => frame.Contains("REGISTRY / EDIT VALUE DATA", StringComparison.Ordinal) &&
                    frame.Contains("raw hex bytes", StringComparison.Ordinal)), Frame());
            }
            void NewBytes(string hex)
            {
                Key("U", KeyMods.Ctrl); session.OnPaste(hex); Key("Enter");
                Assert.Contains("REGISTRY / REVIEW VALUE EDIT", Frame(60, 18), StringComparison.Ordinal);
            }
            try
            {
                Assert.True(Wait(frame => frame.Contains("ACTIVE", StringComparison.Ordinal)), Frame());
                Key("L", KeyMods.Ctrl); Key("U", KeyMods.Ctrl);
                session.OnPaste(@"reg:HKCU\" + fixture); Key("Enter");
                Assert.True(SpinWait.SpinUntil(() => { Frame(); return session.ActiveListingReady; },
                    TimeSpan.FromSeconds(15)), Frame());
                FocusValue(); OpenEdit();
                Key("Enter");
                Assert.Contains("type and bytes are unchanged", Frame(), StringComparison.Ordinal);
                NewBytes("A1 B2 C3");
                string review = Frame(120, 40);
                Assert.Contains(Convert.ToHexString(SHA256.HashData(original)), review, StringComparison.Ordinal);
                Assert.Contains(Convert.ToHexString(SHA256.HashData(desired)), review, StringComparison.Ordinal);
                Assert.Contains("TARGET value", review, StringComparison.Ordinal);
                Assert.Contains("REG_BINARY (preserved)", review, StringComparison.Ordinal);
                // Both the old and the new data show (M-63).
                Assert.Contains("OLD bytes  00 1B FF", review, StringComparison.Ordinal);
                Assert.Contains("NEW bytes  A1 B2 C3", review, StringComparison.Ordinal);
                Key("End"); Assert.Contains("OUTCOME", Frame(60, 18), StringComparison.Ordinal);
                Key("Escape"); Key("Escape");
                Assert.Empty(session.Jobs);
                Assert.Empty(Directory.EnumerateFiles(paths.Journals, "*.fcj", SearchOption.AllDirectories));
                using (var key = Registry.CurrentUser.OpenSubKey(fixture)!)
                    Assert.Equal(original, Assert.IsType<byte[]>(key.GetValue("data")));

                OpenEdit(); NewBytes("A1 B2 C3");
                using (var key = Registry.CurrentUser.OpenSubKey(fixture, writable: true)!)
                    key.SetValue("data", outside, RegistryValueKind.Binary);
                Key("Y");
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    Frame(); return session.Jobs.Any(job => job.Kind == JobKind.Registry && job.State.IsFinished());
                }, TimeSpan.FromSeconds(20)), Frame());
                var conflict = Assert.Single(session.Jobs, job => job.Kind == JobKind.Registry);
                Assert.Equal(JobState.Failed, conflict.State);
                Assert.Contains(conflict.ReadIssues(0, 10), issue =>
                    issue.Message.ToString().Contains("changed since it was read", StringComparison.OrdinalIgnoreCase));
                using (var key = Registry.CurrentUser.OpenSubKey(fixture)!)
                    Assert.Equal(outside, Assert.IsType<byte[]>(key.GetValue("data")));

                Assert.True(SpinWait.SpinUntil(() => { Frame(); return session.ActiveListingReady; },
                    TimeSpan.FromSeconds(15)), Frame());
                FocusValue(); OpenEdit(); NewBytes("A1 B2 C3"); Key("Y");
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    Frame(); return session.Jobs.Count(job => job.Kind == JobKind.Registry && job.State.IsFinished()) == 2;
                }, TimeSpan.FromSeconds(20)), Frame());
                var committed = Assert.Single(session.Jobs, job => job.Kind == JobKind.Registry &&
                    job.State == JobState.Completed);
                Assert.True(committed.CanUndo);
                using (var key = Registry.CurrentUser.OpenSubKey(fixture)!)
                {
                    var exact = RegistryRaw.Read(key, "data");
                    Assert.Equal(3u, exact.Type);
                    Assert.Equal(desired, exact.Data);
                    Assert.Equal("neighbor", key.GetValue("keep"));
                }
                Assert.Contains(Directory.EnumerateFiles(paths.Journals, "job-*.fcj"), path =>
                    File.ReadAllText(path).Contains("reg-set", StringComparison.Ordinal));

                Key("Z", KeyMods.Ctrl);
                Assert.Contains("Set value", Frame(), StringComparison.Ordinal);
                Key("Enter");
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    Frame(); return session.Jobs.Count(job => job.Kind == JobKind.Registry && job.State.IsFinished()) == 3;
                }, TimeSpan.FromSeconds(20)), Frame());
                using (var key = Registry.CurrentUser.OpenSubKey(fixture)!)
                {
                    var exact = RegistryRaw.Read(key, "data");
                    Assert.Equal(3u, exact.Type);
                    Assert.Equal(outside, exact.Data);
                    Assert.Equal("neighbor", key.GetValue("keep"));
                }
            }
            finally { owner.Stop(); }
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(fixture, throwOnMissingSubKey: false); }
    }

    [Fact]
    public void Registry_F4_review_of_a_string_value_shows_the_old_and_the_new_text()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Registry mutation requires Windows."); return; }
        string fixture = @"Software\FileCat-Tests\TerminalRegistryEditText-" + Guid.NewGuid().ToString("N");
        using (var key = Registry.CurrentUser.CreateSubKey(fixture)!) key.SetValue("greeting", "old words");
        try
        {
            using var paths = new WindowsTestPaths();
            var pending = new ConcurrentQueue<Action>();
            var owner = new OwnerDispatcher(action => pending.Enqueue(action));
            using var session = new LocalTerminalSession(paths, owner);
            string Frame(int width = 80, int height = 24)
            {
                while (pending.TryDequeue(out var callback)) callback();
                return session.Render(width, height).AsMonospaceText();
            }
            bool Wait(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(15));
            void Key(string key, KeyMods mods = KeyMods.None) => session.OnKey(new KeyChord(key, mods), null);
            try
            {
                Assert.True(Wait(frame => frame.Contains("ACTIVE", StringComparison.Ordinal)), Frame());
                Key("L", KeyMods.Ctrl); Key("U", KeyMods.Ctrl);
                session.OnPaste(@"reg:HKCU\" + fixture); Key("Enter");
                Assert.True(SpinWait.SpinUntil(() => { Frame(); return session.ActiveListingReady; }, TimeSpan.FromSeconds(15)), Frame());
                Key("S"); session.OnPaste("greeting"); Key("Enter");
                Assert.True(Wait(frame => frame.Contains("Found \"greeting\"", StringComparison.Ordinal) ||
                    frame.Contains("Only \"greeting\"", StringComparison.Ordinal)), Frame());
                Key("F4");
                Assert.True(Wait(frame => frame.Contains("REGISTRY / EDIT VALUE DATA", StringComparison.Ordinal) &&
                    frame.Contains("old words", StringComparison.Ordinal)), Frame());
                Key("U", KeyMods.Ctrl); session.OnPaste("new words"); Key("Enter");
                string review = Frame(120, 40);
                Assert.Contains("REGISTRY / REVIEW VALUE EDIT", review, StringComparison.Ordinal);
                // The old text and the new, both, before Y (M-63).
                Assert.Contains("OLD data  old words", review, StringComparison.Ordinal);
                Assert.Contains("NEW data  new words", review, StringComparison.Ordinal);
                Key("Escape"); Key("Escape");
                Assert.Empty(session.Jobs);
                using var key = Registry.CurrentUser.OpenSubKey(fixture)!;
                Assert.Equal("old words", key.GetValue("greeting"));
            }
            finally { owner.Stop(); }
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(fixture, throwOnMissingSubKey: false); }
    }

    [Fact]
    public void Registry_F2_renames_only_captured_value_and_undo_restores_the_original_name()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Registry mutation requires Windows."); return; }
        string fixture = @"Software\FileCat-Tests\TerminalRegistryRenameValue-" + Guid.NewGuid().ToString("N");
        byte[] before = [0x00, 0x1B, 0xFF];
        byte[] outside = [0x10, 0x20];
        using (var key = Registry.CurrentUser.CreateSubKey(fixture)!)
        {
            key.SetValue("data", before, RegistryValueKind.Binary);
            key.SetValue("keep", "neighbor");
        }
        try
        {
            using var paths = new WindowsTestPaths();
            var pending = new ConcurrentQueue<Action>();
            var owner = new OwnerDispatcher(action => pending.Enqueue(action));
            using var session = new LocalTerminalSession(paths, owner);
            string Frame(int width = 80, int height = 24)
            {
                while (pending.TryDequeue(out var callback)) callback();
                return session.Render(width, height).AsMonospaceText();
            }
            bool Wait(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(15));
            void Key(string key, KeyMods mods = KeyMods.None) => session.OnKey(new KeyChord(key, mods), null);
            void FocusValue()
            {
                Key("S"); session.OnPaste("data"); Key("Enter");
                Assert.True(Wait(frame => frame.Contains("Found \"data\"", StringComparison.Ordinal) ||
                    frame.Contains("Only \"data\"", StringComparison.Ordinal)), Frame());
            }
            void OpenRename()
            {
                Key("F2");
                Assert.True(Wait(frame => frame.Contains("REGISTRY / RENAME VALUE", StringComparison.Ordinal) &&
                    frame.Contains("REG_BINARY", StringComparison.Ordinal)), Frame());
            }
            try
            {
                Assert.True(Wait(frame => frame.Contains("ACTIVE", StringComparison.Ordinal)), Frame());
                Key("L", KeyMods.Ctrl); Key("U", KeyMods.Ctrl);
                session.OnPaste(@"reg:HKCU\" + fixture); Key("Enter");
                Assert.True(SpinWait.SpinUntil(() => { Frame(); return session.ActiveListingReady; },
                    TimeSpan.FromSeconds(15)), Frame());
                FocusValue(); OpenRename();
                session.OnPaste("data"); Key("Enter");
                Assert.Contains("same value", Frame(), StringComparison.Ordinal);
                Key("U", KeyMods.Ctrl); session.OnPaste("keep"); Key("Enter");
                Assert.Contains("already exists", Frame(), StringComparison.Ordinal);
                Key("U", KeyMods.Ctrl); session.OnPaste("renamed"); Key("Enter");
                Assert.Contains("REGISTRY / REVIEW VALUE RENAME", Frame(60, 18), StringComparison.Ordinal);
                string review = Frame(120, 40);
                Assert.Contains(Convert.ToHexString(SHA256.HashData(before)), review, StringComparison.Ordinal);
                Assert.Contains("SOURCE value", review, StringComparison.Ordinal);
                Assert.Contains("TARGET value", review, StringComparison.Ordinal);
                Assert.Contains("PARTIAL", review, StringComparison.Ordinal);
                Key("End"); Assert.Contains("OUTCOME", Frame(60, 18), StringComparison.Ordinal);
                Key("Escape"); Key("Escape");
                Assert.Empty(session.Jobs);
                Assert.Empty(Directory.EnumerateFiles(paths.Journals, "*.fcj", SearchOption.AllDirectories));

                OpenRename(); session.OnPaste("renamed"); Key("Enter");
                using (var key = Registry.CurrentUser.OpenSubKey(fixture, writable: true)!)
                    key.SetValue("data", outside, RegistryValueKind.Binary);
                Key("Y");
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    Frame(); return session.Jobs.Any(job => job.Kind == JobKind.Registry && job.State.IsFinished());
                }, TimeSpan.FromSeconds(20)), Frame());
                Assert.Equal(JobState.Failed, Assert.Single(session.Jobs, job => job.Kind == JobKind.Registry).State);
                using (var key = Registry.CurrentUser.OpenSubKey(fixture)!)
                {
                    Assert.Equal(outside, Assert.IsType<byte[]>(key.GetValue("data")));
                    Assert.Null(key.GetValue("renamed"));
                }

                Assert.True(SpinWait.SpinUntil(() => { Frame(); return session.ActiveListingReady; },
                    TimeSpan.FromSeconds(15)), Frame());
                FocusValue(); OpenRename(); session.OnPaste("renamed"); Key("Enter"); Key("Y");
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    Frame(); return session.Jobs.Count(job => job.Kind == JobKind.Registry && job.State.IsFinished()) == 2;
                }, TimeSpan.FromSeconds(20)), Frame());
                var renamed = Assert.Single(session.Jobs, job => job.Kind == JobKind.Registry &&
                    job.State == JobState.Completed);
                Assert.True(renamed.CanUndo);
                using (var key = Registry.CurrentUser.OpenSubKey(fixture)!)
                {
                    Assert.Null(key.GetValue("data"));
                    var exact = RegistryRaw.Read(key, "renamed");
                    Assert.Equal(3u, exact.Type);
                    Assert.Equal(outside, exact.Data);
                    Assert.Equal("neighbor", key.GetValue("keep"));
                }
                Assert.Contains(Directory.EnumerateFiles(paths.Journals, "job-*.fcj"), path =>
                    File.ReadAllText(path).Contains("reg-rename-delete-source", StringComparison.Ordinal));

                Key("Z", KeyMods.Ctrl);
                Assert.Contains("Rename value", Frame(), StringComparison.Ordinal);
                Key("Enter");
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    Frame(); return session.Jobs.Count(job => job.Kind == JobKind.Registry && job.State.IsFinished()) == 3;
                }, TimeSpan.FromSeconds(20)), Frame());
                using (var key = Registry.CurrentUser.OpenSubKey(fixture)!)
                {
                    var exact = RegistryRaw.Read(key, "data");
                    Assert.Equal(3u, exact.Type);
                    Assert.Equal(outside, exact.Data);
                    Assert.Null(key.GetValue("renamed"));
                    Assert.Equal("neighbor", key.GetValue("keep"));
                }
            }
            finally { owner.Stop(); }
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(fixture, throwOnMissingSubKey: false); }
    }

    [Fact]
    public void Registry_F2_key_rename_reviews_the_subtree_and_undoes_only_the_same_tree()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Registry mutation requires Windows."); return; }
        string fixture = @"Software\FileCat-Tests\TerminalRegistryRenameKey-" + Guid.NewGuid().ToString("N");
        using (var parent = Registry.CurrentUser.CreateSubKey(fixture)!)
        {
            using (var source = parent.CreateSubKey("source")!)
            {
                source.SetValue("data", new byte[] { 0x00, 0x1B, 0xFF }, RegistryValueKind.Binary);
                using var nested = source.CreateSubKey("nested")!;
                nested.SetValue("number", 42, RegistryValueKind.DWord);
            }
            using (parent.CreateSubKey("occupied")) { }
        }
        try
        {
            using var paths = new WindowsTestPaths();
            var pending = new ConcurrentQueue<Action>();
            var owner = new OwnerDispatcher(action => pending.Enqueue(action));
            using var session = new LocalTerminalSession(paths, owner);
            string Frame(int width = 80, int height = 24)
            {
                while (pending.TryDequeue(out var callback)) callback();
                return session.Render(width, height).AsMonospaceText();
            }
            bool Wait(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(15));
            void Key(string key, KeyMods mods = KeyMods.None) => session.OnKey(new KeyChord(key, mods), null);
            void FocusKey()
            {
                Key("S"); session.OnPaste("source"); Key("Enter");
                Assert.True(Wait(frame => frame.Contains("Found \"source\"", StringComparison.Ordinal) ||
                    frame.Contains("Only \"source\"", StringComparison.Ordinal)), Frame());
            }
            void OpenRename()
            {
                Key("F2");
                Assert.True(Wait(frame => frame.Contains("REGISTRY / RENAME KEY", StringComparison.Ordinal) &&
                    frame.Contains("2 keys", StringComparison.Ordinal)), Frame());
            }
            try
            {
                Assert.True(Wait(frame => frame.Contains("ACTIVE", StringComparison.Ordinal)), Frame());
                Key("L", KeyMods.Ctrl); Key("U", KeyMods.Ctrl);
                session.OnPaste(@"reg:HKCU\" + fixture); Key("Enter");
                Assert.True(SpinWait.SpinUntil(() => { Frame(); return session.ActiveListingReady; },
                    TimeSpan.FromSeconds(15)), Frame());
                FocusKey(); OpenRename();
                session.OnPaste("source"); Key("Enter");
                Assert.Contains("same key", Frame(), StringComparison.Ordinal);
                Key("U", KeyMods.Ctrl); session.OnPaste("occupied"); Key("Enter");
                Assert.Contains("already exists", Frame(), StringComparison.Ordinal);
                Key("U", KeyMods.Ctrl); session.OnPaste("renamed"); Key("Enter");
                Assert.Contains("REGISTRY / REVIEW KEY RENAME", Frame(60, 18), StringComparison.Ordinal);
                string review = Frame(120, 40);
                Assert.Contains("SOURCE key", review, StringComparison.Ordinal);
                Assert.Contains("TARGET key", review, StringComparison.Ordinal);
                Assert.Contains("2 keys", review, StringComparison.Ordinal);
                Assert.Contains("2 values", review, StringComparison.Ordinal);
                Assert.Contains("SHA-256 subtree", review, StringComparison.Ordinal);
                Key("End"); Assert.Contains("OUTCOME", Frame(60, 18), StringComparison.Ordinal);
                Key("Escape"); Key("Escape");
                Assert.Empty(session.Jobs);
                Assert.Empty(Directory.EnumerateFiles(paths.Journals, "*.fcj", SearchOption.AllDirectories));

                OpenRename(); session.OnPaste("renamed"); Key("Enter"); Key("Y");
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    Frame(); return session.Jobs.Any(job => job.Kind == JobKind.Registry && job.State.IsFinished());
                }, TimeSpan.FromSeconds(20)), Frame());
                var renamed = Assert.Single(session.Jobs, job => job.Kind == JobKind.Registry);
                Assert.Equal(JobState.Completed, renamed.State);
                Assert.True(renamed.CanUndo);
                using (var parent = Registry.CurrentUser.OpenSubKey(fixture)!)
                {
                    Assert.Null(parent.OpenSubKey("source"));
                    using var moved = parent.OpenSubKey("renamed")!;
                    Assert.Equal([0x00, 0x1B, 0xFF], Assert.IsType<byte[]>(moved.GetValue("data")));
                    using var nested = moved.OpenSubKey("nested")!;
                    Assert.Equal(42, nested.GetValue("number"));
                    Assert.NotNull(parent.OpenSubKey("occupied"));
                }
                Assert.Contains(Directory.EnumerateFiles(paths.Journals, "job-*.fcj"), path =>
                    File.ReadAllText(path).Contains("reg-rename-key", StringComparison.Ordinal));

                Key("Z", KeyMods.Ctrl);
                Assert.Contains("Rename key", Frame(), StringComparison.Ordinal);
                Key("Enter");
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    Frame(); return session.Jobs.Count(job => job.Kind == JobKind.Registry && job.State.IsFinished()) == 2;
                }, TimeSpan.FromSeconds(20)), Frame());
                using (var parent = Registry.CurrentUser.OpenSubKey(fixture)!)
                {
                    Assert.Null(parent.OpenSubKey("renamed"));
                    using var restored = parent.OpenSubKey("source")!;
                    Assert.Equal([0x00, 0x1B, 0xFF], Assert.IsType<byte[]>(restored.GetValue("data")));
                    using var nested = restored.OpenSubKey("nested")!;
                    Assert.Equal(42, nested.GetValue("number"));
                    Assert.NotNull(parent.OpenSubKey("occupied"));
                }
            }
            finally { owner.Stop(); }
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(fixture, throwOnMissingSubKey: false); }
    }

    [Fact]
    public void Registry_F8_key_delete_requires_whole_tree_review_and_permanent_word()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Registry mutation requires Windows."); return; }
        string fixture = @"Software\FileCat-Tests\TerminalRegistryDeleteKey-" + Guid.NewGuid().ToString("N");
        using (var parent = Registry.CurrentUser.CreateSubKey(fixture)!)
        {
            using (var source = parent.CreateSubKey("source")!)
            {
                source.SetValue("data", new byte[] { 0x00, 0x1B, 0xFF }, RegistryValueKind.Binary);
                using var nested = source.CreateSubKey("nested")!;
                nested.SetValue("number", 42, RegistryValueKind.DWord);
            }
            using (var kept = parent.CreateSubKey("keep")!) kept.SetValue("neighbor", "unchanged");
        }
        try
        {
            using var paths = new WindowsTestPaths();
            var pending = new ConcurrentQueue<Action>();
            var owner = new OwnerDispatcher(action => pending.Enqueue(action));
            using var session = new LocalTerminalSession(paths, owner);
            string Frame(int width = 80, int height = 24)
            {
                while (pending.TryDequeue(out var callback)) callback();
                return session.Render(width, height).AsMonospaceText();
            }
            bool Wait(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(15));
            void Key(string key, KeyMods mods = KeyMods.None) => session.OnKey(new KeyChord(key, mods), null);
            void FocusKey()
            {
                Key("S"); session.OnPaste("source"); Key("Enter");
                Assert.True(Wait(frame => frame.Contains("Found \"source\"", StringComparison.Ordinal) ||
                    frame.Contains("Only \"source\"", StringComparison.Ordinal)), Frame());
            }
            void OpenDeletion()
            {
                Key("F8");
                Assert.True(Wait(frame => frame.Contains("REGISTRY / DELETE KEY SUBTREE", StringComparison.Ordinal) &&
                    frame.Contains("2 keys", StringComparison.Ordinal)), Frame());
            }
            try
            {
                Assert.True(Wait(frame => frame.Contains("ACTIVE", StringComparison.Ordinal)), Frame());
                Key("L", KeyMods.Ctrl); Key("U", KeyMods.Ctrl);
                session.OnPaste(@"reg:HKCU\" + fixture); Key("Enter");
                Assert.True(SpinWait.SpinUntil(() => { Frame(); return session.ActiveListingReady; },
                    TimeSpan.FromSeconds(15)), Frame());
                FocusKey(); OpenDeletion();
                string review = Frame(120, 40);
                Assert.Contains("TARGET key", review, StringComparison.Ordinal);
                Assert.Contains("2 keys", review, StringComparison.Ordinal);
                Assert.Contains("2 values", review, StringComparison.Ordinal);
                Assert.Contains("SHA-256 subtree", review, StringComparison.Ordinal);
                Assert.Contains("No Undo", review, StringComparison.Ordinal);
                Key("End"); Assert.Contains("OUTCOME", Frame(60, 18), StringComparison.Ordinal);
                // The one rule (M-44): the word, then Enter; Enter alone, or a bare Y, deletes nothing.
                Key("Enter");
                Assert.Contains("Type delete", Frame(), StringComparison.Ordinal);
                session.OnPaste("DELETE\nF8");
                Assert.Empty(session.Jobs);
                Key("Escape");
                using (var parent = Registry.CurrentUser.OpenSubKey(fixture)!)
                    Assert.NotNull(parent.OpenSubKey("source"));
                Assert.Empty(Directory.EnumerateFiles(paths.Journals, "*.fcj", SearchOption.AllDirectories));

                OpenDeletion(); session.OnPaste("delete"); Key("Enter");
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    Frame(); return session.Jobs.Any(job => job.Kind == JobKind.Registry && job.State.IsFinished());
                }, TimeSpan.FromSeconds(20)), Frame());
                var deletion = Assert.Single(session.Jobs, job => job.Kind == JobKind.Registry);
                Assert.Equal(JobState.Completed, deletion.State);
                Assert.False(deletion.CanUndo);
                using (var parent = Registry.CurrentUser.OpenSubKey(fixture)!)
                {
                    Assert.Null(parent.OpenSubKey("source"));
                    using var kept = parent.OpenSubKey("keep")!;
                    Assert.Equal("unchanged", kept.GetValue("neighbor"));
                }
                string journal = File.ReadAllText(Assert.Single(Directory.EnumerateFiles(paths.Journals, "job-*.fcj")));
                Assert.Contains("reg-delete-key", journal, StringComparison.Ordinal);
                Assert.Contains("\"t\":\"end\"", journal, StringComparison.Ordinal);
            }
            finally { owner.Stop(); }
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(fixture, throwOnMissingSubKey: false); }
    }

    [Fact]
    public void Registry_F5_copies_exact_value_to_HKCU_target_and_undoes_only_the_copy()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Registry mutation requires Windows."); return; }
        string fixture = @"Software\FileCat-Tests\TerminalRegistryCopyValue-" + Guid.NewGuid().ToString("N");
        byte[] sourceBytes = [0x00, 0x1B, 0xFF];
        using (var parent = Registry.CurrentUser.CreateSubKey(fixture)!)
        {
            using (var left = parent.CreateSubKey("left")!) left.SetValue("data", sourceBytes, RegistryValueKind.Binary);
            using (var right = parent.CreateSubKey("right")!)
            {
                right.SetValue("data", "occupied");
                right.SetValue("keep", "neighbor");
            }
        }
        try
        {
            using var paths = new WindowsTestPaths();
            var pending = new ConcurrentQueue<Action>();
            var owner = new OwnerDispatcher(action => pending.Enqueue(action));
            using var session = new LocalTerminalSession(paths, owner);
            string Frame(int width = 80, int height = 24)
            {
                while (pending.TryDequeue(out var callback)) callback();
                return session.Render(width, height).AsMonospaceText();
            }
            bool Wait(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(15));
            void Key(string key, KeyMods mods = KeyMods.None) => session.OnKey(new KeyChord(key, mods), null);
            void Navigate(string keyPath)
            {
                Key("L", KeyMods.Ctrl); Key("U", KeyMods.Ctrl);
                session.OnPaste(@"reg:HKCU\" + keyPath); Key("Enter");
                Assert.True(SpinWait.SpinUntil(() => { Frame(); return session.ActiveListingReady; },
                    TimeSpan.FromSeconds(15)), Frame());
            }
            void FocusValue()
            {
                Key("End");
                Assert.Contains(">  data", Frame(), StringComparison.Ordinal);
            }
            void OpenCopy()
            {
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    Frame();
                    Key("F5");
                    string frame = Frame();
                    return frame.Contains("REGISTRY / REVIEW VALUE COPY", StringComparison.Ordinal) &&
                        frame.Contains("REG_BINARY", StringComparison.Ordinal);
                }, TimeSpan.FromSeconds(15)), Frame());
            }
            try
            {
                Assert.True(Wait(frame => frame.Contains("ACTIVE", StringComparison.Ordinal)), Frame());
                Navigate(fixture + @"\left");
                Key("Tab"); Navigate(fixture + @"\right");
                Key("Tab"); FocusValue(); OpenCopy();
                string review = Frame(120, 40);
                Assert.Contains("SOURCE value", review, StringComparison.Ordinal);
                Assert.Contains("TARGET value", review, StringComparison.Ordinal);
                Assert.Contains(Convert.ToHexString(SHA256.HashData(sourceBytes)), review, StringComparison.Ordinal);
                Assert.Contains("F5 never overwrites", Frame(), StringComparison.Ordinal);
                Key("End"); Assert.Contains("OUTCOME", Frame(60, 18), StringComparison.Ordinal);
                Key("Y");
                Assert.Empty(session.Jobs);
                Key("Escape");
                Assert.Empty(Directory.EnumerateFiles(paths.Journals, "*.fcj", SearchOption.AllDirectories));
                using (var right = Registry.CurrentUser.OpenSubKey(fixture + @"\right")!)
                    Assert.Equal("occupied", right.GetValue("data"));

                using (var right = Registry.CurrentUser.OpenSubKey(fixture + @"\right", writable: true)!)
                    right.DeleteValue("data");
                Key("Tab"); Key("R");
                Assert.True(SpinWait.SpinUntil(() => { Frame(); return session.ActiveListingReady; },
                    TimeSpan.FromSeconds(15)), Frame());
                Key("Tab"); FocusValue(); OpenCopy();
                Assert.DoesNotContain("F5 never overwrites", Frame(), StringComparison.Ordinal);
                Key("Y");
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    Frame(); return session.Jobs.Any(job => job.Kind == JobKind.Registry && job.State.IsFinished());
                }, TimeSpan.FromSeconds(20)), Frame());
                var copied = Assert.Single(session.Jobs, job => job.Kind == JobKind.Registry);
                Assert.Equal(JobState.Completed, copied.State);
                Assert.True(copied.CanUndo);
                using (var parent = Registry.CurrentUser.OpenSubKey(fixture)!)
                {
                    using var left = parent.OpenSubKey("left")!;
                    using var right = parent.OpenSubKey("right")!;
                    Assert.Equal(sourceBytes, RegistryRaw.Read(left, "data").Data);
                    var exact = RegistryRaw.Read(right, "data");
                    Assert.Equal(3u, exact.Type);
                    Assert.Equal(sourceBytes, exact.Data);
                    Assert.Equal("neighbor", right.GetValue("keep"));
                }
                Assert.Contains(Directory.EnumerateFiles(paths.Journals, "job-*.fcj"), path =>
                    File.ReadAllText(path).Contains("reg-copy-value", StringComparison.Ordinal));

                Key("Z", KeyMods.Ctrl);
                Assert.Contains("Delete value", Frame(), StringComparison.Ordinal);
                Key("Enter");
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    Frame(); return session.Jobs.Count(job => job.Kind == JobKind.Registry && job.State.IsFinished()) == 2;
                }, TimeSpan.FromSeconds(20)), Frame());
                using (var parent = Registry.CurrentUser.OpenSubKey(fixture)!)
                {
                    using var left = parent.OpenSubKey("left")!;
                    using var right = parent.OpenSubKey("right")!;
                    Assert.Equal(sourceBytes, RegistryRaw.Read(left, "data").Data);
                    Assert.Null(right.GetValue("data"));
                    Assert.Equal("neighbor", right.GetValue("keep"));
                }
            }
            finally { owner.Stop(); }
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(fixture, throwOnMissingSubKey: false); }
    }

    [Fact]
    public void Registry_F5_copies_guarded_key_subtree_to_HKCU_target_and_undoes_only_the_copy()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Registry mutation requires Windows."); return; }
        string fixture = @"Software\FileCat-Tests\TerminalRegistryCopyKey-" + Guid.NewGuid().ToString("N");
        using (var parent = Registry.CurrentUser.CreateSubKey(fixture)!)
        {
            using (var left = parent.CreateSubKey("left")!)
            using (var source = left.CreateSubKey("source")!)
            {
                source.SetValue("data", new byte[] { 0x00, 0x1B, 0xFF }, RegistryValueKind.Binary);
                using var nested = source.CreateSubKey("nested")!;
                nested.SetValue("number", 42, RegistryValueKind.DWord);
            }
            using (var right = parent.CreateSubKey("right")!)
            {
                using (right.CreateSubKey("source")) { }
                right.SetValue("keep", "neighbor");
            }
        }
        try
        {
            using var paths = new WindowsTestPaths();
            var pending = new ConcurrentQueue<Action>();
            var owner = new OwnerDispatcher(action => pending.Enqueue(action));
            using var session = new LocalTerminalSession(paths, owner);
            string Frame(int width = 80, int height = 24)
            {
                while (pending.TryDequeue(out var callback)) callback();
                return session.Render(width, height).AsMonospaceText();
            }
            bool Wait(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(15));
            void Key(string key, KeyMods mods = KeyMods.None) => session.OnKey(new KeyChord(key, mods), null);
            void Navigate(string keyPath)
            {
                Key("L", KeyMods.Ctrl); Key("U", KeyMods.Ctrl);
                session.OnPaste(@"reg:HKCU\" + keyPath); Key("Enter");
                Assert.True(SpinWait.SpinUntil(() => { Frame(); return session.ActiveListingReady; },
                    TimeSpan.FromSeconds(15)), Frame());
            }
            void FocusKey()
            {
                Key("End");
                Assert.Contains(">  source", Frame(), StringComparison.Ordinal);
            }
            void OpenCopy()
            {
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    Frame(); Key("F5");
                    string frame = Frame();
                    return frame.Contains("REGISTRY / REVIEW KEY COPY", StringComparison.Ordinal) &&
                        frame.Contains("2 keys", StringComparison.Ordinal);
                }, TimeSpan.FromSeconds(15)), Frame());
            }
            try
            {
                Assert.True(Wait(frame => frame.Contains("ACTIVE", StringComparison.Ordinal)), Frame());
                Navigate(fixture + @"\left");
                Key("Tab"); Navigate(fixture + @"\right");
                Key("Tab"); FocusKey(); OpenCopy();
                string review = Frame(120, 40);
                Assert.Contains("SOURCE key", review, StringComparison.Ordinal);
                Assert.Contains("TARGET key", review, StringComparison.Ordinal);
                Assert.Contains("2 keys", review, StringComparison.Ordinal);
                Assert.Contains("2 values", review, StringComparison.Ordinal);
                Assert.Contains("SHA-256 subtree", review, StringComparison.Ordinal);
                Assert.Contains("F5 never overwrites", Frame(), StringComparison.Ordinal);
                Key("End"); Assert.Contains("OUTCOME", Frame(60, 18), StringComparison.Ordinal);
                Key("Y"); Assert.Empty(session.Jobs);
                Key("Escape");
                Assert.Empty(Directory.EnumerateFiles(paths.Journals, "*.fcj", SearchOption.AllDirectories));
                using (var right = Registry.CurrentUser.OpenSubKey(fixture + @"\right")!)
                    Assert.NotNull(right.OpenSubKey("source"));

                using (var right = Registry.CurrentUser.OpenSubKey(fixture + @"\right", writable: true)!)
                    right.DeleteSubKeyTree("source");
                Key("Tab"); Key("R");
                Assert.True(SpinWait.SpinUntil(() => { Frame(); return session.ActiveListingReady; },
                    TimeSpan.FromSeconds(15)), Frame());
                Key("Tab"); FocusKey(); OpenCopy();
                Assert.DoesNotContain("F5 never overwrites", Frame(), StringComparison.Ordinal);
                Key("Y");
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    Frame(); return session.Jobs.Any(job => job.Kind == JobKind.Registry && job.State.IsFinished());
                }, TimeSpan.FromSeconds(20)), Frame());
                var copied = Assert.Single(session.Jobs, job => job.Kind == JobKind.Registry);
                Assert.Equal(JobState.Completed, copied.State);
                Assert.True(copied.CanUndo);
                using (var parent = Registry.CurrentUser.OpenSubKey(fixture)!)
                {
                    using var left = parent.OpenSubKey(@"left\source")!;
                    using var right = parent.OpenSubKey(@"right\source")!;
                    Assert.Equal([0x00, 0x1B, 0xFF], RegistryRaw.Read(left, "data").Data);
                    Assert.Equal([0x00, 0x1B, 0xFF], RegistryRaw.Read(right, "data").Data);
                    using var nested = right.OpenSubKey("nested")!;
                    Assert.Equal(42, nested.GetValue("number"));
                    using var rightParent = parent.OpenSubKey("right")!;
                    Assert.Equal("neighbor", rightParent.GetValue("keep"));
                }
                Assert.Contains(Directory.EnumerateFiles(paths.Journals, "job-*.fcj"), path =>
                    File.ReadAllText(path).Contains("reg-copy-key", StringComparison.Ordinal));

                Key("Z", KeyMods.Ctrl);
                Assert.Contains("Delete key", Frame(), StringComparison.Ordinal);
                Key("Enter");
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    Frame(); return session.Jobs.Count(job => job.Kind == JobKind.Registry && job.State.IsFinished()) == 2;
                }, TimeSpan.FromSeconds(20)), Frame());
                using (var parent = Registry.CurrentUser.OpenSubKey(fixture)!)
                {
                    Assert.NotNull(parent.OpenSubKey(@"left\source"));
                    Assert.Null(parent.OpenSubKey(@"right\source"));
                    using var right = parent.OpenSubKey("right")!;
                    Assert.Equal("neighbor", right.GetValue("keep"));
                }
                Key("Tab"); Navigate(fixture + @"\left\source\nested");
                Key("Tab"); FocusKey();
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    Frame(); Key("F5");
                    return Frame().Contains("TARGET is inside the SOURCE subtree", StringComparison.Ordinal);
                }, TimeSpan.FromSeconds(15)), Frame());
                Assert.Equal(2, session.Jobs.Count);
            }
            finally { owner.Stop(); }
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(fixture, throwOnMissingSubKey: false); }
    }

    [Fact]
    public void Folder_grant_review_shows_noninheritance_and_journals_only_the_bound_folder()
    {
        if (!OperatingSystem.IsWindows() || ReviewedPermissionOperation.ProcessRefusal() is not null)
        { Assert.Skip("An ordinary Windows process is required."); return; }
        using var paths = new WindowsTestPaths();
        if (new DriveInfo(paths.Left).DriveFormat != "NTFS") { Assert.Skip("A fixed NTFS volume is required."); return; }
        string path = Path.Join(paths.Left, "grant-folder");
        Directory.CreateDirectory(path);
        string existing = Path.Join(path, "existing.bin");
        File.WriteAllText(existing, "before");
        byte[] existingSecurity = new FileInfo(existing).GetAccessControl().GetSecurityDescriptorBinaryForm();
        var source = ItemRef.ForFileSystemPath(path, EntryKind.Directory);
        var pending = new ConcurrentQueue<Action>();
        var owner = new OwnerDispatcher(action => pending.Enqueue(action));
        using var session = new LocalTerminalSession(paths, owner, jobFactory: (files, providers) =>
            new JobManager(files, providers, paths.Journals, ArchiveJobBackends.Empty, new NoStorageTransforms(),
                createPermissionJournal: (leaf, ct) =>
                    WindowsAnalysisPrivateDirectory.CreatePermissionJournal(paths.Journals, leaf, ct),
                mutationCoordinator: paths.MutationOwner));
        string Frame(int width = 80, int height = 24)
        {
            while (pending.TryDequeue(out var callback)) callback();
            return session.Render(width, height).AsMonospaceText();
        }
        bool Wait(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(15));
        void Key(string key) => session.OnKey(new KeyChord(key, KeyMods.None), null);
        const string sid = "S-1-5-21-1-2-3-424242";
        try
        {
            Assert.True(Wait(frame => frame.Contains("grant-folder", StringComparison.Ordinal)), Frame());
            Key("End"); Key("A");
            Assert.True(Wait(frame => frame.Contains("File system  NTFS", StringComparison.Ordinal)), Frame());
            Key("M");
            Assert.True(Wait(frame => frame.Contains("PERMISSIONS / WINDOWS NTFS", StringComparison.Ordinal) &&
                frame.Contains("Access rules", StringComparison.Ordinal) && frame.Contains("G Grant", StringComparison.Ordinal)), Frame());
            Key("G");
            Assert.True(Wait(frame => frame.Contains("NTFS / ADD ACCESS RULE", StringComparison.Ordinal) &&
                frame.Contains("Bound NTFS folder", StringComparison.Ordinal)), Frame());
            Assert.Contains("One folder. One rule. No children.", Frame(), StringComparison.Ordinal);
            session.OnPaste(sid); Key("Enter");
            Assert.True(Wait(frame => frame.Contains("REVIEW NTFS ACCESS RULE", StringComparison.Ordinal) &&
                frame.Contains(sid, StringComparison.Ordinal)), Frame());
            string review = Frame(120, 40);
            Assert.Contains("This bound NTFS folder only; no child or parent ACL", review, StringComparison.Ordinal);
            Assert.Contains("flags 0", review, StringComparison.Ordinal);
            Assert.Contains("Y Apply", Frame(60, 18), StringComparison.Ordinal);
            Assert.Contains("Esc Back", Frame(60, 18), StringComparison.Ordinal);
            // Esc goes back one level (M-56): to the form, read again, with the SID kept; then to the ACL page.
            Key("Escape");
            Assert.True(Wait(frame => frame.Contains("NTFS / ADD ACCESS RULE", StringComparison.Ordinal) &&
                frame.Contains("Account SID > " + sid, StringComparison.Ordinal)), Frame());
            Key("Escape");
            Assert.Contains("PERMISSIONS / WINDOWS NTFS", Frame(), StringComparison.Ordinal);
            Assert.Empty(session.Jobs);
            Assert.Empty(Directory.EnumerateFiles(paths.Journals, "*.fcj", SearchOption.AllDirectories));
            Assert.Equal(existingSecurity, new FileInfo(existing).GetAccessControl().GetSecurityDescriptorBinaryForm());

            Key("G");
            Assert.True(Wait(frame => frame.Contains("Bound NTFS folder", StringComparison.Ordinal)), Frame());
            session.OnPaste(sid); Key("Enter");
            Assert.True(Wait(frame => frame.Contains("REVIEW NTFS ACCESS RULE", StringComparison.Ordinal)), Frame());
            Key("Y");
            Assert.True(SpinWait.SpinUntil(() =>
            {
                Frame();
                return session.Jobs.Any(job => job.Kind == JobKind.Permissions && job.State.IsFinished());
            }, TimeSpan.FromSeconds(30)), Frame());
            var job = Assert.Single(session.Jobs, job => job.Kind == JobKind.Permissions);
            Assert.Equal(PermissionVerdict.Verified, Assert.Single(job.PermissionResults).Verdict);
            using (var after = WindowsTerminalPermissionReader.Inspect(source,
                new WindowsFileRecords().ReadMetadata(path, TestContext.Current.CancellationToken).Summary,
                TestContext.Current.CancellationToken))
                Assert.Contains(Assert.IsType<WindowsDacl>(after.Snapshot.Access.Value?.Acl).Entries,
                    entry => entry.Kind == WindowsAceKind.Allow && entry.Principal?.Id == sid && entry.Flags == 0);
            Assert.Equal(existingSecurity, new FileInfo(existing).GetAccessControl().GetSecurityDescriptorBinaryForm());
            string future = Path.Join(path, "future.bin");
            File.WriteAllText(future, "after");
            var futureSource = ItemRef.ForFileSystemPath(future, EntryKind.File);
            using (var child = WindowsTerminalPermissionReader.Inspect(futureSource,
                new WindowsFileRecords().ReadMetadata(future, TestContext.Current.CancellationToken).Summary,
                TestContext.Current.CancellationToken))
                Assert.DoesNotContain(Assert.IsType<WindowsDacl>(child.Snapshot.Access.Value?.Acl).Entries,
                    entry => entry.Principal?.Id == sid);
            string journal = File.ReadAllText(Assert.Single(Directory.EnumerateFiles(
                Path.Join(paths.Journals, "permissions"), "*.fcj")));
            Assert.Contains("\"t\":\"permission-outcome\"", journal, StringComparison.Ordinal);
            Assert.Contains("\"t\":\"end\"", journal, StringComparison.Ordinal);

            var folder = new DirectoryInfo(path);
            var protectedAcl = folder.GetAccessControl();
            protectedAcl.SetAccessRuleProtection(isProtected: true, preserveInheritance: true);
            folder.SetAccessControl(protectedAcl);
            Key("A");
            Assert.True(Wait(frame => frame.Contains("PROPERTIES / LOCAL ENTRY", StringComparison.Ordinal) &&
                frame.Contains("File system  NTFS", StringComparison.Ordinal)), Frame());
            Key("M");
            Assert.True(SpinWait.SpinUntil(() => Frame(120, 40).Contains("PERMISSIONS / WINDOWS NTFS", StringComparison.Ordinal) &&
                Frame(120, 40).Contains("Grant unavailable", StringComparison.Ordinal), TimeSpan.FromSeconds(15)), Frame(120, 40));
            Assert.DoesNotContain("G Grant", Frame(120, 40), StringComparison.Ordinal);
            Key("G");
            Assert.Contains("Grant unavailable", Frame(120, 40), StringComparison.Ordinal);
            Assert.Single(session.Jobs, job => job.Kind == JobKind.Permissions);
        }
        finally { owner.Stop(); }
    }

    [Fact]
    public void Grant_review_cancel_then_apply_changes_the_file_acl_and_journals_the_result()
    {
        if (!OperatingSystem.IsWindows() || ReviewedPermissionOperation.ProcessRefusal() is not null)
        { Assert.Skip("An ordinary Windows process is required."); return; }
        using var paths = new WindowsTestPaths();
        if (new DriveInfo(paths.Left).DriveFormat != "NTFS") { Assert.Skip("A fixed NTFS volume is required."); return; }
        string path = Path.Join(paths.Left, "grant-target.bin");
        File.WriteAllBytes(path, [0x41, 0x00, 0x61]);
        var source = ItemRef.ForFileSystemPath(path, EntryKind.File);
        var pending = new ConcurrentQueue<Action>();
        var owner = new OwnerDispatcher(action => pending.Enqueue(action));
        using var session = new LocalTerminalSession(paths, owner, jobFactory: (files, providers) =>
            new JobManager(files, providers, paths.Journals, ArchiveJobBackends.Empty, new NoStorageTransforms(),
                createPermissionJournal: (leaf, ct) =>
                    WindowsAnalysisPrivateDirectory.CreatePermissionJournal(paths.Journals, leaf, ct),
                mutationCoordinator: paths.MutationOwner));
        string Frame(int width = 80, int height = 24)
        {
            while (pending.TryDequeue(out var callback)) callback();
            return session.Render(width, height).AsMonospaceText();
        }
        bool Wait(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(15));
        void Key(string key) => session.OnKey(new KeyChord(key, KeyMods.None), null);
        try
        {
            Assert.True(Wait(frame => frame.Contains("grant-target.bin", StringComparison.Ordinal)));
            Key("End"); Key("A");
            Assert.True(Wait(frame => frame.Contains("File system  NTFS", StringComparison.Ordinal)), Frame());
            Key("M");
            Assert.True(Wait(frame => frame.Contains("PERMISSIONS / WINDOWS NTFS", StringComparison.Ordinal) &&
                frame.Contains("Access rules", StringComparison.Ordinal)), Frame());
            Key("G");
            Assert.True(Wait(frame => frame.Contains("NTFS / ADD ACCESS RULE", StringComparison.Ordinal) &&
                frame.Contains("Account SID >", StringComparison.Ordinal)), Frame());
            Assert.Contains("One file. One rule. One review.", Frame(), StringComparison.Ordinal);
            session.OnPaste("S-1-5-4");
            Key("Enter");
            Assert.True(Wait(frame => frame.Contains("REVIEW NTFS ACCESS RULE", StringComparison.Ordinal) &&
                frame.Contains("S-1-5-4", StringComparison.Ordinal)), Frame());
            string narrow = Frame(60, 18);
            Assert.Contains("Y Apply", narrow, StringComparison.Ordinal);
            Assert.Contains("Receipt  Private journal + native read-back of this file", narrow, StringComparison.Ordinal);
            Assert.Contains("Y submits this bound rule; Esc writes nothing.", narrow, StringComparison.Ordinal);
            Assert.Empty(session.Jobs);
            // Esc goes back one level (M-56): to the form, read again, with the SID kept; then to the ACL page.
            Key("Escape");
            Assert.True(Wait(frame => frame.Contains("NTFS / ADD ACCESS RULE", StringComparison.Ordinal) &&
                frame.Contains("Account SID > S-1-5-4", StringComparison.Ordinal)), Frame());
            Key("Escape");
            Assert.Contains("PERMISSIONS / WINDOWS NTFS", Frame(), StringComparison.Ordinal);
            Assert.Empty(Directory.EnumerateFiles(paths.Journals, "*.fcj", SearchOption.AllDirectories));

            Key("G");
            Assert.True(Wait(frame => frame.Contains("Account SID >", StringComparison.Ordinal)), Frame());
            session.OnPaste("S-1-5-4");
            Key("Enter");
            Assert.True(Wait(frame => frame.Contains("REVIEW NTFS ACCESS RULE", StringComparison.Ordinal)), Frame());
            Key("Y");
            Assert.True(SpinWait.SpinUntil(() =>
            {
                Frame();
                return session.Jobs.Any(job => job.Kind == JobKind.Permissions && job.State.IsFinished());
            }, TimeSpan.FromSeconds(30)), Frame());
            var job = Assert.Single(session.Jobs, job => job.Kind == JobKind.Permissions);
            Assert.Equal(PermissionVerdict.Verified, Assert.Single(job.PermissionResults).Verdict);
            Assert.Equal([0x41, 0x00, 0x61], File.ReadAllBytes(path));
            using (var after = WindowsTerminalPermissionReader.Inspect(source,
                new WindowsFileRecords().ReadMetadata(path, TestContext.Current.CancellationToken).Summary,
                TestContext.Current.CancellationToken))
                Assert.Contains(Assert.IsType<WindowsDacl>(after.Snapshot.Access.Value?.Acl).Entries,
                    entry => entry.Kind == WindowsAceKind.Allow && entry.Principal?.Id == "S-1-5-4" && entry.Flags == 0);
            string journalPath = Assert.Single(Directory.EnumerateFiles(
                Path.Join(paths.Journals, "permissions"), "*.fcj"));
            string journal = File.ReadAllText(journalPath);
            Assert.Contains("\"t\":\"permission-outcome\"", journal, StringComparison.Ordinal);
            Assert.Contains("\"t\":\"end\"", journal, StringComparison.Ordinal);
            File.WriteAllLines(journalPath, File.ReadAllLines(journalPath)[..^1]);
            Key("F12"); Key("I");
            Assert.True(Wait(frame => frame.Contains("INTERRUPTED JOBS / READ ONLY", StringComparison.Ordinal) &&
                frame.Contains("Call 1", StringComparison.Ordinal)), Frame());
            Key("R");
            Assert.True(SpinWait.SpinUntil(() => Frame(120, 40).Contains(
                "Security revision  Matches the last retained expected security revision", StringComparison.Ordinal),
                TimeSpan.FromSeconds(15)), Frame(120, 40));
            string recovery = Frame(120, 40);
            Assert.Contains("Current DACL", recovery, StringComparison.Ordinal);
            Assert.Contains("S-1-5-4", recovery, StringComparison.Ordinal);
            Assert.Contains("matches the recorded native identity", recovery, StringComparison.Ordinal);
            string narrowRecovery = Frame(60, 18);
            Assert.Contains("R Inspect", narrowRecovery, StringComparison.Ordinal);
            for (int i = 0; i < 8 && !Frame(60, 18).Contains("Security revision", StringComparison.Ordinal); i++)
                Key("PageDown");
            Assert.Contains("Security revision", Frame(60, 18), StringComparison.Ordinal);
        }
        finally { owner.Stop(); }
    }

    [Fact]
    public void Numbered_allow_removal_cancels_then_verifies_the_bound_file_and_recovery()
    {
        if (!OperatingSystem.IsWindows() || ReviewedPermissionOperation.ProcessRefusal() is not null)
        { Assert.Skip("An ordinary Windows process is required."); return; }
        using var paths = new WindowsTestPaths();
        if (new DriveInfo(paths.Left).DriveFormat != "NTFS") { Assert.Skip("A fixed NTFS volume is required."); return; }
        string path = Path.Join(paths.Left, "remove-target.bin");
        File.WriteAllBytes(path, [0x41, 0x00, 0x61]);
        const string sid = "S-1-5-4";
        var file = new FileInfo(path);
        var seeded = file.GetAccessControl();
        seeded.AddAccessRule(new FileSystemAccessRule(new System.Security.Principal.SecurityIdentifier(sid),
            FileSystemRights.Read, AccessControlType.Allow));
        file.SetAccessControl(seeded);
        byte[] beforeSecurity = file.GetAccessControl().GetSecurityDescriptorBinaryForm();
        var source = ItemRef.ForFileSystemPath(path, EntryKind.File);
        using var before = WindowsTerminalPermissionReader.Inspect(source,
            new WindowsFileRecords().ReadMetadata(path, TestContext.Current.CancellationToken).Summary,
            TestContext.Current.CancellationToken);
        var acl = Assert.IsType<WindowsDacl>(before.Snapshot.Access.Value?.Acl);
        int occurrence = Array.FindIndex(acl.Entries.ToArray(), entry => entry is
            { Kind: WindowsAceKind.Allow, Flags: 0 } && entry.Principal?.Id == sid) + 1;
        Assert.True(occurrence > 0);
        var pending = new ConcurrentQueue<Action>();
        var owner = new OwnerDispatcher(action => pending.Enqueue(action));
        using var session = new LocalTerminalSession(paths, owner, jobFactory: (files, providers) =>
            new JobManager(files, providers, paths.Journals, ArchiveJobBackends.Empty, new NoStorageTransforms(),
                createPermissionJournal: (leaf, ct) =>
                    WindowsAnalysisPrivateDirectory.CreatePermissionJournal(paths.Journals, leaf, ct),
                mutationCoordinator: paths.MutationOwner));
        string Frame(int width = 80, int height = 24)
        {
            while (pending.TryDequeue(out var callback)) callback();
            return session.Render(width, height).AsMonospaceText();
        }
        bool Wait(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(15));
        void Key(string key) => session.OnKey(new KeyChord(key, KeyMods.None), null);
        try
        {
            Assert.True(Wait(frame => frame.Contains("remove-target.bin", StringComparison.Ordinal)));
            Key("End"); Key("A");
            Assert.True(Wait(frame => frame.Contains("File system  NTFS", StringComparison.Ordinal)), Frame());
            Key("M");
            Assert.True(Wait(frame => frame.Contains("PERMISSIONS / WINDOWS NTFS", StringComparison.Ordinal) &&
                frame.Contains("U Remove", StringComparison.Ordinal)), Frame());
            Assert.Contains("Esc Properties", Frame(60, 18), StringComparison.Ordinal);
            Key("U");
            Assert.True(Wait(frame => frame.Contains("NTFS / REMOVE ACCESS RULE", StringComparison.Ordinal) &&
                frame.Contains("Rule number >", StringComparison.Ordinal)), Frame());
            session.OnPaste(occurrence.ToString()); Key("Enter");
            string removed = $"Remove  ALLOW  {AccountName(sid)} ({sid})";
            Assert.True(Wait(frame => frame.Contains("REVIEW REMOVE NTFS RULE", StringComparison.Ordinal) &&
                frame.Contains(removed, StringComparison.Ordinal)), Frame());
            string narrow = Frame(60, 18);
            Assert.Contains($"Position  rule {occurrence} of ", narrow, StringComparison.Ordinal);
            Assert.Contains("Esc writes nothing", narrow, StringComparison.Ordinal);
            Assert.Empty(session.Jobs);
            // Esc goes back one level (M-56): to the removal form, read again, with the rule number kept; then the ACL page.
            Key("Escape");
            Assert.True(Wait(frame => frame.Contains("NTFS / REMOVE ACCESS RULE", StringComparison.Ordinal) &&
                frame.Contains("Rule number > " + occurrence, StringComparison.Ordinal)), Frame());
            Key("Escape");
            Assert.Contains("PERMISSIONS / WINDOWS NTFS", Frame(), StringComparison.Ordinal);
            Assert.Equal(beforeSecurity, file.GetAccessControl().GetSecurityDescriptorBinaryForm());
            Assert.Empty(Directory.EnumerateFiles(paths.Journals, "*.fcj", SearchOption.AllDirectories));

            Key("U");
            Assert.True(Wait(frame => frame.Contains("Rule number >", StringComparison.Ordinal)), Frame());
            session.OnPaste(occurrence.ToString()); Key("Enter");
            Assert.True(Wait(frame => frame.Contains("REVIEW REMOVE NTFS RULE", StringComparison.Ordinal)), Frame());
            Key("Y");
            Assert.True(SpinWait.SpinUntil(() =>
            {
                Frame();
                return session.Jobs.Any(job => job.Kind == JobKind.Permissions && job.State.IsFinished());
            }, TimeSpan.FromSeconds(30)), Frame());
            var job = Assert.Single(session.Jobs, job => job.Kind == JobKind.Permissions);
            Assert.Equal(PermissionVerdict.Verified, Assert.Single(job.PermissionResults).Verdict);
            using (var after = WindowsTerminalPermissionReader.Inspect(source,
                new WindowsFileRecords().ReadMetadata(path, TestContext.Current.CancellationToken).Summary,
                TestContext.Current.CancellationToken))
                Assert.DoesNotContain(Assert.IsType<WindowsDacl>(after.Snapshot.Access.Value?.Acl).Entries,
                    entry => entry.Principal?.Id == sid && entry.Flags == 0);
            Assert.Equal([0x41, 0x00, 0x61], File.ReadAllBytes(path));
            Key("F12"); Key("D");
            Assert.Contains("Access ACL · Verified changed", Frame(), StringComparison.Ordinal);
            string journalPath = Assert.Single(Directory.EnumerateFiles(
                Path.Join(paths.Journals, "permissions"), "*.fcj"));
            Assert.Contains("\"t\":\"end\"", File.ReadAllText(journalPath), StringComparison.Ordinal);
            File.WriteAllLines(journalPath, File.ReadAllLines(journalPath)[..^1]);
            Key("Escape"); Key("I");
            Assert.True(Wait(frame => frame.Contains("INTERRUPTED JOBS / READ ONLY", StringComparison.Ordinal) &&
                frame.Contains("Call 1", StringComparison.Ordinal)), Frame());
            Key("R");
            Assert.True(SpinWait.SpinUntil(() => Frame(120, 40).Contains(
                "Security revision  Matches the last retained expected security revision", StringComparison.Ordinal),
                TimeSpan.FromSeconds(15)), Frame(120, 40));
            Assert.DoesNotContain(sid, Frame(120, 40), StringComparison.Ordinal);
        }
        finally { owner.Stop(); }
    }

    [Fact]
    public void Removal_after_a_rule_is_inserted_before_the_chosen_one_names_that_rule_and_removes_exactly_it()
    {
        if (!OperatingSystem.IsWindows() || ReviewedPermissionOperation.ProcessRefusal() is not null)
        { Assert.Skip("An ordinary Windows process is required."); return; }
        using var paths = new WindowsTestPaths();
        if (new DriveInfo(paths.Left).DriveFormat != "NTFS") { Assert.Skip("A fixed NTFS volume is required."); return; }
        string path = Path.Join(paths.Left, "renumbered.bin");
        File.WriteAllBytes(path, [0x41, 0x00, 0x61]);
        SetExplicitRules(path, Allow(Interactive, ReadMask), Allow(Users, ReadAndExecuteMask));
        string users = AccountName(Users), guests = AccountName(Guests);
        var pending = new ConcurrentQueue<Action>();
        var owner = new OwnerDispatcher(action => pending.Enqueue(action));
        using var session = new LocalTerminalSession(paths, owner, jobFactory: (files, providers) =>
            new JobManager(files, providers, paths.Journals, ArchiveJobBackends.Empty, new NoStorageTransforms(),
                createPermissionJournal: (leaf, ct) =>
                    WindowsAnalysisPrivateDirectory.CreatePermissionJournal(paths.Journals, leaf, ct),
                mutationCoordinator: paths.MutationOwner));
        string Frame(int width = 120, int height = 40)
        {
            while (pending.TryDequeue(out var callback)) callback();
            return session.Render(width, height).AsMonospaceText();
        }
        bool Wait(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(15));
        void Key(string key) => session.OnKey(new KeyChord(key, KeyMods.None), null);
        try
        {
            Assert.True(Wait(frame => frame.Contains("renumbered.bin", StringComparison.Ordinal)));
            Key("End"); Key("A");
            Assert.True(Wait(frame => frame.Contains("File system  NTFS", StringComparison.Ordinal)), Frame());
            Key("M");
            // The permissions page shows Users as rule 2.
            Assert.True(Wait(frame => frame.Contains($"  2. ALLOW  {users} ({Users})  explicit", StringComparison.Ordinal) &&
                frame.Contains("U Remove", StringComparison.Ordinal)), Frame());

            // Another security writer inserts a rule for Guests before the chosen one: Users becomes rule 3.
            SetExplicitRules(path, Allow(Interactive, ReadMask), Allow(Guests, ReadMask), Allow(Users, ReadAndExecuteMask));
            byte[] inserted = StoredAcl(path);
            int count = new RawAcl(inserted, 0).Count;
            Key("U");
            // The form lists the rules of its own capture by account, rights in words and inheritance, and says they
            // changed since the permissions page read them.
            Assert.True(Wait(frame => frame.Contains("NTFS / REMOVE ACCESS RULE", StringComparison.Ordinal) &&
                frame.Contains("Changed since the permissions page read it (", StringComparison.Ordinal) &&
                frame.Contains($"  2. ALLOW  {guests} ({Guests})", StringComparison.Ordinal) &&
                frame.Contains($"  3. ALLOW  {users} ({Users})", StringComparison.Ordinal) &&
                frame.Contains("Rule number >", StringComparison.Ordinal)), Frame());
            string form = Frame();
            Assert.Contains($"Bound NTFS file  ·  {count} access rules  ·  3 removable here", form, StringComparison.Ordinal);
            Assert.Contains("Read and execute  ·  mask 0x001200A9  ·  explicit, this file only", form, StringComparison.Ordinal);
            Assert.Contains("Read  ·  mask 0x00120089  ·  explicit, this file only", form, StringComparison.Ordinal);
            Assert.Contains("inherited, this file only", form, StringComparison.Ordinal);
            Assert.Contains("not removable here", form, StringComparison.Ordinal);

            // The number the permissions page showed for Users now names Guests: the form marks Guests, and the approval
            // names Guests by account and rights.
            session.OnPaste("2");
            Assert.Contains($">   2. ALLOW  {guests} ({Guests})", Frame(), StringComparison.Ordinal);
            Key("Enter");
            Assert.True(Wait(frame => frame.Contains("REVIEW REMOVE NTFS RULE", StringComparison.Ordinal) &&
                frame.Contains($"Remove  ALLOW  {guests} ({Guests})", StringComparison.Ordinal)), Frame());
            string renumbered = Frame(160, 60);
            Assert.Contains("Rights  Read  ·  mask 0x00120089", renumbered, StringComparison.Ordinal);
            Assert.DoesNotContain($"Remove  ALLOW  {users}", renumbered, StringComparison.Ordinal);
            Assert.Contains("Changed  The access rules changed after the permissions page read them", renumbered,
                StringComparison.Ordinal);
            // Esc goes back one level (M-56): to the removal form, read again, with the number kept; then the ACL page.
            Key("Escape");
            Assert.True(Wait(frame => frame.Contains("NTFS / REMOVE ACCESS RULE", StringComparison.Ordinal) &&
                frame.Contains("Rule number > 2", StringComparison.Ordinal)), Frame());
            Key("Escape");
            Assert.Contains("PERMISSIONS / WINDOWS NTFS", Frame(), StringComparison.Ordinal);
            Assert.Equal(inserted, StoredAcl(path));
            Assert.Empty(session.Jobs);
            Assert.Empty(Directory.EnumerateFiles(paths.Journals, "*.fcj", SearchOption.AllDirectories));

            // Chosen from the list the form shows (Down passes INTERACTIVE and Guests), the rule is named in the approval
            // with the DACL before and after, and Y removes exactly that entry.
            Key("U");
            Assert.True(Wait(frame => frame.Contains("Rule number >", StringComparison.Ordinal) &&
                frame.Contains($"  3. ALLOW  {users} ({Users})", StringComparison.Ordinal)), Frame());
            Key("Down"); Key("Down"); Key("Down");
            Assert.Contains($">   3. ALLOW  {users} ({Users})", Frame(), StringComparison.Ordinal);
            // The chosen rule stays in view when the terminal shrinks.
            string small = Frame(60, 18);
            Assert.Contains($">   3. ALLOW  {users} ({Users})", small, StringComparison.Ordinal);
            Assert.Contains("      Read and execute  ·  mask 0x001200A9", small, StringComparison.Ordinal);
            Key("Enter");
            Assert.True(Wait(frame => frame.Contains("REVIEW REMOVE NTFS RULE", StringComparison.Ordinal) &&
                frame.Contains($"Remove  ALLOW  {users} ({Users})", StringComparison.Ordinal)), Frame());
            string review = Frame(160, 60);
            Assert.Contains("Rights  Read and execute  ·  mask 0x001200A9", review, StringComparison.Ordinal);
            Assert.Contains("Inheritance  explicit, this file only  ·  flags 0x00", review, StringComparison.Ordinal);
            Assert.Contains($"Position  rule 3 of {count}  ·  no other entry is identical", review, StringComparison.Ordinal);
            Assert.Contains($"DACL before  {count} rules", review, StringComparison.Ordinal);
            Assert.Contains($"-   3. ALLOW  {users} ({Users})  ·  Read and execute  ·  explicit  ·  removed",
                review, StringComparison.Ordinal);
            Assert.Contains($"DACL after  {count - 1} rules", review, StringComparison.Ordinal);
            Assert.Contains($"    2. ALLOW  {guests} ({Guests})  ·  Read  ·  explicit\n", review, StringComparison.Ordinal);
            Assert.DoesNotContain($"ALLOW  {users}", review[review.IndexOf("DACL after", StringComparison.Ordinal)..],
                StringComparison.Ordinal);
            Assert.Contains("Bound DACL  SHA-256 " + Convert.ToHexString(SHA256.HashData(inserted)), review, StringComparison.Ordinal);
            Key("Y");
            Assert.True(SpinWait.SpinUntil(() =>
            {
                Frame();
                return session.Jobs.Any(job => job.Kind == JobKind.Permissions && job.State.IsFinished());
            }, TimeSpan.FromSeconds(30)), Frame());
            var job = Assert.Single(session.Jobs, job => job.Kind == JobKind.Permissions);
            Assert.Equal(PermissionVerdict.Verified, Assert.Single(job.PermissionResults).Verdict);
            Assert.Equal([(AceQualifier.AccessAllowed, Interactive, ReadMask), (AceQualifier.AccessAllowed, Guests, ReadMask)],
                StoredExplicitRules(path));
            Assert.Equal([0x41, 0x00, 0x61], File.ReadAllBytes(path));
        }
        finally { owner.Stop(); }
    }

    [Fact]
    public void Removal_whose_dacl_changes_after_its_approval_is_refused_and_writes_nothing()
    {
        if (!OperatingSystem.IsWindows() || ReviewedPermissionOperation.ProcessRefusal() is not null)
        { Assert.Skip("An ordinary Windows process is required."); return; }
        using var paths = new WindowsTestPaths();
        if (new DriveInfo(paths.Left).DriveFormat != "NTFS") { Assert.Skip("A fixed NTFS volume is required."); return; }
        string path = Path.Join(paths.Left, "approved.bin");
        File.WriteAllBytes(path, [0x41, 0x00, 0x61]);
        SetExplicitRules(path, Allow(Interactive, ReadMask), Allow(Users, ReadAndExecuteMask));
        string users = AccountName(Users);
        var pending = new ConcurrentQueue<Action>();
        var owner = new OwnerDispatcher(action => pending.Enqueue(action));
        using var session = new LocalTerminalSession(paths, owner, jobFactory: (files, providers) =>
            new JobManager(files, providers, paths.Journals, ArchiveJobBackends.Empty, new NoStorageTransforms(),
                createPermissionJournal: (leaf, ct) =>
                    WindowsAnalysisPrivateDirectory.CreatePermissionJournal(paths.Journals, leaf, ct),
                mutationCoordinator: paths.MutationOwner));
        string Frame(int width = 120, int height = 40)
        {
            while (pending.TryDequeue(out var callback)) callback();
            return session.Render(width, height).AsMonospaceText();
        }
        bool Wait(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(15));
        void Key(string key) => session.OnKey(new KeyChord(key, KeyMods.None), null);
        try
        {
            Assert.True(Wait(frame => frame.Contains("approved.bin", StringComparison.Ordinal)));
            Key("End"); Key("A");
            Assert.True(Wait(frame => frame.Contains("File system  NTFS", StringComparison.Ordinal)), Frame());
            Key("M");
            Assert.True(Wait(frame => frame.Contains("U Remove", StringComparison.Ordinal)), Frame());
            Key("U");
            Assert.True(Wait(frame => frame.Contains("Rule number >", StringComparison.Ordinal) &&
                frame.Contains($"  2. ALLOW  {users} ({Users})", StringComparison.Ordinal)), Frame());
            Assert.DoesNotContain("Changed since", Frame(), StringComparison.Ordinal);
            session.OnPaste("2"); Key("Enter");
            Assert.True(Wait(frame => frame.Contains($"Remove  ALLOW  {users} ({Users})", StringComparison.Ordinal)), Frame());
            Assert.DoesNotContain("Changed  ", Frame(160, 60), StringComparison.Ordinal);

            // While the approval is open, another writer inserts a rule before the approved one. The DACL no longer has
            // the bound digest, so Y removes nothing: the job refuses before the write.
            SetExplicitRules(path, Allow(Interactive, ReadMask), Allow(Guests, ReadMask), Allow(Users, ReadAndExecuteMask));
            byte[] changed = StoredAcl(path);
            Key("Y");
            Assert.True(SpinWait.SpinUntil(() =>
            {
                Frame();
                return session.Jobs.Any(job => job.Kind == JobKind.Permissions && job.State.IsFinished());
            }, TimeSpan.FromSeconds(30)), Frame());
            var job = Assert.Single(session.Jobs, job => job.Kind == JobKind.Permissions);
            Assert.Equal(PermissionVerdict.Conflict, Assert.Single(job.PermissionResults).Verdict);
            Assert.Equal(changed, StoredAcl(path));
            Assert.Equal([(AceQualifier.AccessAllowed, Interactive, ReadMask), (AceQualifier.AccessAllowed, Guests, ReadMask),
                (AceQualifier.AccessAllowed, Users, ReadAndExecuteMask)], StoredExplicitRules(path));
            Key("F12"); Key("D");
            Assert.Contains("Access ACL · Reviewed state changed", Frame(), StringComparison.Ordinal);
        }
        finally { owner.Stop(); }
    }

    [Fact]
    public void Properties_reads_bound_ntfs_acl_and_returns_without_a_job()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows terminal ACL inspection requires Windows."); return; }
        using var paths = new WindowsTestPaths();
        if (new DriveInfo(paths.Left).DriveFormat != "NTFS") { Assert.Skip("A fixed NTFS volume is required."); return; }
        string path = Path.Join(paths.Left, "acl-target.txt");
        File.WriteAllText(path, "original bytes");
        string ownerSid = Assert.IsType<SecurityIdentifier>(
            new FileInfo(path).GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier))).Value;
        var pending = new ConcurrentQueue<Action>();
        var owner = new OwnerDispatcher(action => pending.Enqueue(action));
        using var session = new LocalTerminalSession(paths, owner);
        string Frame()
        {
            while (pending.TryDequeue(out var callback)) callback();
            return session.Render(80, 24).AsMonospaceText();
        }
        bool Wait(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(15));
        void Key(string key) => session.OnKey(new KeyChord(key, KeyMods.None), null);
        try
        {
            Assert.True(Wait(frame => frame.Contains("acl-target.txt", StringComparison.Ordinal)));
            Key("End");
            Key("A");
            Assert.True(Wait(frame => frame.Contains("PROPERTIES / LOCAL ENTRY", StringComparison.Ordinal) &&
                frame.Contains("M Access rules", StringComparison.Ordinal) &&
                frame.Contains("File system  NTFS", StringComparison.Ordinal)), Frame());
            Key("M");
            Assert.True(Wait(frame => frame.Contains("PERMISSIONS / WINDOWS NTFS", StringComparison.Ordinal) &&
                frame.Contains("Owner", StringComparison.Ordinal) &&
                frame.Contains("Access rules", StringComparison.Ordinal)), Frame());
            // Name lookup is asynchronous, and a long resolved name can wrap before its SID.
            Assert.True(Wait(frame =>
            {
                string ownerField = Regex.Match(frame, @"(?ms)^Owner  (.*?)^Group  ").Groups[1].Value;
                string ownerText = string.Concat(ownerField.Where(c => !char.IsWhiteSpace(c)));
                return ownerText.Contains($"({ownerSid})", StringComparison.Ordinal);
            }), Frame());
            Assert.Contains("mask 0x", Frame(), StringComparison.Ordinal);
            Assert.Contains("Esc Properties", Frame(), StringComparison.Ordinal);
            Assert.Contains("Esc Properties", session.Render(60, 18).AsMonospaceText(), StringComparison.Ordinal);
            Key("Escape");
            Assert.Contains("PROPERTIES / LOCAL ENTRY", Frame(), StringComparison.Ordinal);
            Assert.Equal("original bytes", File.ReadAllText(path));
            Assert.Empty(session.Jobs);
            Assert.Empty(Directory.EnumerateFiles(paths.Journals, "*.fcj", SearchOption.AllDirectories));
        }
        finally { owner.Stop(); }
    }

    /// <summary>An account as Windows names it ("BUILTIN\Users"), in the system's language.</summary>
    [SupportedOSPlatform("windows")]
    private static string AccountName(string sid) => new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value;

    [SupportedOSPlatform("windows")]
    private static (AceQualifier Kind, string Sid, uint Mask) Allow(string sid, uint mask) => (AceQualifier.AccessAllowed, sid, mask);

    /// <summary>Store these explicit rules, in this order, as the DACL; Windows adds the inherited rules after them.</summary>
    [SupportedOSPlatform("windows")]
    private static void SetExplicitRules(string path, params (AceQualifier Kind, string Sid, uint Mask)[] rules)
    {
        var acl = new RawAcl(GenericAcl.AclRevision, rules.Length);
        for (int i = 0; i < rules.Length; i++)
            acl.InsertAce(i, new CommonAce(AceFlags.None, rules[i].Kind, unchecked((int)rules[i].Mask),
                new SecurityIdentifier(rules[i].Sid), false, null));
        byte[] bytes = new byte[acl.BinaryLength];
        acl.GetBinaryForm(bytes, 0);
        uint error = SetNamedSecurityInfo(path, 1 /* SE_FILE_OBJECT */, 4 /* DACL_SECURITY_INFORMATION */, 0, 0, bytes, 0);
        if (error != 0) throw new Win32Exception((int)error);
    }

    /// <summary>The DACL exactly as the file system stores it, read without FileCat.</summary>
    private static byte[] StoredAcl(string path)
    {
        _ = GetFileSecurity(path, 4 /* DACL_SECURITY_INFORMATION */, null, 0, out uint length);
        byte[] descriptor = new byte[length];
        Assert.True(GetFileSecurity(path, 4, descriptor, length, out _), $"GetFileSecurityW failed: {Marshal.GetLastPInvokeError()}");
        int offset = BinaryPrimitives.ReadInt32LittleEndian(descriptor.AsSpan(16));
        return descriptor.AsSpan(offset, BinaryPrimitives.ReadUInt16LittleEndian(descriptor.AsSpan(offset + 2))).ToArray();
    }

    [SupportedOSPlatform("windows")]
    private static (AceQualifier Kind, string Sid, uint Mask)[] StoredExplicitRules(string path) => new RawAcl(StoredAcl(path), 0)
        .Cast<GenericAce>().Where(ace => (ace.AceFlags & AceFlags.Inherited) == 0).Cast<CommonAce>()
        .Select(ace => (ace.AceQualifier, ace.SecurityIdentifier.Value, unchecked((uint)ace.AccessMask))).ToArray();

    [LibraryImport("advapi32.dll", EntryPoint = "SetNamedSecurityInfoW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint SetNamedSecurityInfo(string objectName, int objectType, uint securityInfo, nint owner, nint group,
        byte[] dacl, nint sacl);

    [LibraryImport("advapi32.dll", EntryPoint = "GetFileSecurityW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileSecurity(string path, uint information, byte[]? descriptor, uint length, out uint needed);

    internal sealed class WindowsTestPaths : ITerminalSessionPaths
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("filecat-tui-acl-ui-");
        private readonly AccountMutationCoordinator _mutationOwner;

        internal WindowsTestPaths()
        {
            Left = Path.Join(_root.FullName, "src");
            Right = Path.Join(_root.FullName, "dst");
            Journals = Path.Join(_root.FullName, "journals");
            Scratch = Path.Join(_root.FullName, "scratch");
            Directory.CreateDirectory(Left);
            Directory.CreateDirectory(Right);
            Directory.CreateDirectory(Journals);
            Directory.CreateDirectory(Scratch);
            _mutationOwner = new AccountMutationCoordinator(_root.FullName);
        }

        public string Left { get; }
        public string Right { get; }
        public string Journals { get; }
        public LinuxHeldJournalDirectory? HeldJournals => null;
        public string Scratch { get; }
        public string ListingScratch => Scratch;
        public string HexRecoveryDirectory => Path.Join(_root.FullName, "hex-recovery");
        // Find's P opens its results in a panel through the result-set provider, which a session has with this file.
        public string? WorkingSetsFile => Path.Join(_root.FullName, "working-sets.json");
        public AccountMutationCoordinator MutationOwner => _mutationOwner;
        public IFileSystemOperations FileOperations => new WindowsFileOperations();
        public LocalFileSystemProvider LocalProvider => new WindowsFileSystemProvider();
        public Func<string, IAnalysisBackend>? AnalysisBackend => null;
        public LocalizedText? Refusal(string path) => path.StartsWith(Left + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase) || path.StartsWith(Right + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase) ? null : LocalizedText.Rendered("Outside the private test fixture.");
        public void CompleteStartup() { }
        public void Dispose()
        {
            _mutationOwner.Dispose();
            _root.Delete(recursive: true);
        }
    }
}
