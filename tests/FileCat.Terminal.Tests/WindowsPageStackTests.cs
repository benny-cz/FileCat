using System.Collections.Concurrent;
using FileCat.Core.Commands;
using FileCat.Core.Archives;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Permissions;
using FileCat.Platform.Windows;

namespace FileCat.Terminal.Tests;

/// <summary>
/// The page stack's Windows-only load sites (H-07): a Windows permissions read and a Registry evidence load that finish
/// while Help is open land on their own pages under Help, which stays in front until Esc.
/// </summary>
public sealed class WindowsPageStackTests
{
    private sealed class Harness : IDisposable
    {
        private readonly ConcurrentQueue<Action> _pending = new();
        private readonly OwnerDispatcher _owner;

        internal Harness()
        {
            Paths = new WindowsPermissionTerminalTests.WindowsTestPaths();
            _owner = new OwnerDispatcher(_pending.Enqueue);
            var paths = Paths;
            Session = new LocalTerminalSession(Paths, _owner, jobFactory: (files, providers) =>
                new JobManager(files, providers, paths.Journals, ArchiveJobBackends.Empty, new NoStorageTransforms(),
                    createPermissionJournal: (leaf, ct) => WindowsAnalysisPrivateDirectory.CreatePermissionJournal(paths.Journals, leaf, ct),
                    mutationCoordinator: paths.MutationOwner));
        }

        internal WindowsPermissionTerminalTests.WindowsTestPaths Paths { get; }
        internal LocalTerminalSession Session { get; }

        internal string Frame(int width = 80, int height = 24)
        {
            while (_pending.TryDequeue(out var callback)) callback();
            return Session.Render(width, height).AsMonospaceText();
        }

        internal bool Wait(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(15));

        /// <summary>The working page, as it shows once Help closes, while every visible frame stays Help.</summary>
        internal bool WaitUnderHelp(Func<string, bool> condition) => SpinWait.SpinUntil(() =>
        {
            string visible = Frame();
            if (!visible.Contains("KEY ATLAS", StringComparison.Ordinal))
                throw new Xunit.Sdk.XunitException("Help left the screen while a result landed under it:" + Environment.NewLine + visible);
            return condition(Session.RenderWorkingPageForTests(80, 24));
        }, TimeSpan.FromSeconds(15));

        internal void Key(string key, KeyMods mods = KeyMods.None) => Session.OnKey(new KeyChord(key, mods), null);

        public void Dispose()
        {
            _owner.Stop();
            Session.Dispose();
            Paths.Dispose();
        }
    }

    [Fact]
    public void The_properties_page_shows_the_four_times_of_the_details_report()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("The details report of a Windows item needs Windows."); return; }
        using var harness = new Harness();
        string file = Path.Join(harness.Paths.Left, "times.txt");
        File.WriteAllText(file, "times");
        File.SetCreationTimeUtc(file, new DateTime(2019, 5, 1, 12, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(file, new DateTime(2020, 6, 2, 13, 0, 0, DateTimeKind.Utc));
        Assert.True(harness.Wait(frame => frame.Contains("times.txt", StringComparison.Ordinal)), harness.Frame());
        harness.Key("End");
        harness.Key("A");
        Assert.True(harness.Wait(frame => frame.Contains("File system  NTFS", StringComparison.Ordinal)), harness.Frame());
        string page = harness.Frame(120, 40);
        Assert.Contains("Created  2019-05-01 12:00:00", page, StringComparison.Ordinal);
        Assert.Contains("Accessed  ", page, StringComparison.Ordinal);
        Assert.Contains("Modified  2020-06-02 13:00:00", page, StringComparison.Ordinal);
        Assert.Contains("Changed  ", page, StringComparison.Ordinal);
    }

    [Fact]
    public void A_windows_permissions_read_that_finishes_under_help_lands_on_its_page()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows permissions need Windows."); return; }
        using var harness = new Harness();
        File.WriteAllText(Path.Join(harness.Paths.Left, "rules.txt"), "rules");
        Assert.True(harness.Wait(frame => frame.Contains("rules.txt", StringComparison.Ordinal)), harness.Frame());
        harness.Key("End");
        harness.Key("A");
        Assert.True(harness.Wait(frame => frame.Contains("File system  NTFS", StringComparison.Ordinal)), harness.Frame());
        // M starts the read; F1 at once, before any frame applies it.
        harness.Key("M");
        harness.Key("F1");
        Assert.True(harness.WaitUnderHelp(frame => frame.Contains("PERMISSIONS / WINDOWS NTFS", StringComparison.Ordinal) &&
            frame.Contains("Access rules", StringComparison.Ordinal)), harness.Session.RenderWorkingPageForTests(80, 24));
        harness.Key("Escape");
        string page = harness.Frame();
        Assert.Contains("PERMISSIONS / WINDOWS NTFS", page, StringComparison.Ordinal);
        Assert.Contains("Access rules", page, StringComparison.Ordinal);
    }

    [Fact]
    public void A_registry_evidence_load_that_finishes_under_help_lands_on_its_page()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Registry browsing requires Windows."); return; }
        using var harness = new Harness();
        Assert.True(harness.Wait(frame => frame.Contains("ACTIVE", StringComparison.Ordinal)), harness.Frame());
        harness.Key("L", KeyMods.Ctrl);
        harness.Key("U", KeyMods.Ctrl);
        harness.Session.OnPaste("reg:");
        harness.Key("Enter");
        Assert.True(harness.Wait(frame => frame.Contains("HKCU", StringComparison.Ordinal)), harness.Frame());
        Assert.True(SpinWait.SpinUntil(() => { harness.Frame(); return harness.Session.ActiveListingReady; }, TimeSpan.FromSeconds(15)));
        harness.Key("Home");
        harness.Key("A");
        harness.Key("F1");
        Assert.True(harness.WaitUnderHelp(frame => frame.Contains("REGISTRY / READ-ONLY EVIDENCE", StringComparison.Ordinal) &&
            frame.Contains("No Registry value or key is changed", StringComparison.Ordinal)), harness.Session.RenderWorkingPageForTests(80, 24));
        harness.Key("Escape");
        Assert.Contains("REGISTRY / READ-ONLY EVIDENCE", harness.Frame(), StringComparison.Ordinal);
    }

    [Fact]
    public void Y_held_through_the_windows_grant_review_preparation_only_opens_its_question()
    {
        if (!OperatingSystem.IsWindows() || ReviewedPermissionOperation.ProcessRefusal() is not null)
        { Assert.Skip("An ordinary Windows process is required."); return; }
        using var harness = new Harness();
        if (new DriveInfo(harness.Paths.Left).DriveFormat != "NTFS") { Assert.Skip("A fixed NTFS volume is required."); return; }
        long now = 1_000_000;
        harness.Session.Clock = () => now;
        string folder = Path.Join(harness.Paths.Left, "grant-folder");
        Directory.CreateDirectory(folder);
        byte[] before = new DirectoryInfo(folder).GetAccessControl().GetSecurityDescriptorBinaryForm();
        Assert.True(harness.Wait(frame => frame.Contains("grant-folder", StringComparison.Ordinal)), harness.Frame());
        harness.Key("End");
        harness.Key("A");
        Assert.True(harness.Wait(frame => frame.Contains("File system  NTFS", StringComparison.Ordinal)), harness.Frame());
        harness.Key("M");
        Assert.True(harness.Wait(frame => frame.Contains("G Grant", StringComparison.Ordinal)), harness.Frame());
        harness.Key("G");
        // The form takes the account once its folder is captured (its rule count shows).
        Assert.True(harness.Wait(frame => frame.Contains("NTFS / ADD ACCESS RULE", StringComparison.Ordinal) &&
            frame.Contains("Bound NTFS folder", StringComparison.Ordinal) && frame.Contains("Account SID >", StringComparison.Ordinal)),
            harness.Frame());
        harness.Session.OnPaste("S-1-5-21-1-2-3-424242");
        Assert.Contains("S-1-5-21-1-2-3-424242", harness.Frame(), StringComparison.Ordinal);
        harness.Key("Enter");
        // Y, the review's submitting key, held while the review is prepared and after it shows (C-01).
        Assert.True(SpinWait.SpinUntil(() =>
        {
            harness.Key("Y");
            now += 30;
            return harness.Frame().Contains("REVIEW NTFS ACCESS RULE", StringComparison.Ordinal);
        }, TimeSpan.FromSeconds(15)), harness.Frame());
        for (int i = 0; i < 20; i++) { harness.Key("Y"); harness.Frame(); now += 30; }
        Assert.Contains("REVIEW NTFS ACCESS RULE", harness.Frame(), StringComparison.Ordinal);
        Assert.NotNull(harness.Session.OpenQuestionForTests);
        Assert.DoesNotContain(harness.Session.Jobs, job => job.Kind == JobKind.Permissions);
        Assert.Equal(before, new DirectoryInfo(folder).GetAccessControl().GetSecurityDescriptorBinaryForm());
        harness.Key("Escape");
        harness.Key("Escape");
    }
}
