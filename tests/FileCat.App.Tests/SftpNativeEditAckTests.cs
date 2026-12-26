using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Commands;
using FileCat.Core.Edit;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Remote.Sftp;
using FileCat.Remote.Tests;

namespace FileCat.App.Tests;

/// <summary>Full edit acknowledgement through an owned, user-mode OpenSSH server on Unix.</summary>
public sealed class SftpNativeEditAckTests
{
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task F4_commit_to_real_sftp_persists_the_acknowledged_session(bool folderAboveCanBeListed)
    {
        using var sshd = TestSshd.TryStart();
        if (sshd is null || OperatingSystem.IsWindows())
        {
            Assert.Skip("No user-mode OpenSSH sshd is available for this native SFTP case.");
            return;
        }
        string above = Path.Combine(sshd.Files, "above"), folder = Directory.CreateDirectory(Path.Combine(above, "site")).FullName;
        string target = Path.Combine(folder, "remote.txt");
        File.WriteAllText(target, "hello");
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            // As on servers that let an account pass through /home but not list it.
            if (!folderAboveCanBeListed) File.SetUnixFileMode(above, UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var profile = sshd.Profile;
            services.Settings.RemoteProfiles.Add(profile);
            new HostKeyTrust(Path.Combine(services.Paths.LocalDirectory, "known_hosts"), [])
                .Remember(profile.Host, profile.Port, sshd.HostKey);
            services.Settings.Editor = new FileCat.Core.State.ToolDefinition
            {
                Name = "none", Executable = "/bin/true", Arguments = [],
            };
            var tab = vm.Workspace.Panels[0].ActiveTab!;
            tab.Navigate(SftpProvider.At(profile, folder));
            await Wait(() => tab.Listing.State is ListingState.Complete or ListingState.Failed);
            Assert.Equal(ListingState.Complete, tab.Listing.State);
            Assert.True(tab.Listing.FocusName("remote.txt"));

            vm.Execute(CommandIds.Edit);
            EditSessionRecord? session = null;
            await Wait(() => (session = services.EditSessions.FindRemote(profile.Id, target)) is not null);
            await Wait(() => ((ICollection<string>)typeof(MainViewModel)
                .GetField("_preparingEdits", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(vm)!).Count == 0);
            Assert.Equal("hello", File.ReadAllText(session!.WorkingPath));
            File.WriteAllText(session.WorkingPath, "hello, edited through OpenSSH");
            vm.Execute(CommandIds.Edit);
            await Wait(() => window.GetVisualDescendants().OfType<Button>()
                .Any(b => b.Content as string == "Commit" && b.IsEffectivelyEnabled));
            window.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Content as string == "Commit" && b.IsEffectivelyEnabled)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            await Wait(() => services.Jobs.Jobs.Count > 0 && services.Jobs.Jobs[0].State.IsFinished(), () =>
                $"jobs={services.Jobs.Jobs.Count}, state={services.Jobs.Jobs.FirstOrDefault()?.State}, " +
                $"commit={vm.EditCommitTrace}, notification={vm.Notification}");
            var job = Assert.Single(services.Jobs.Jobs);
            Assert.Equal(JobState.Completed, job.State);
            Assert.Equal("hello, edited through OpenSSH", File.ReadAllText(target));
            await Wait(() => services.EditSessions.LoadAll().FirstOrDefault() is { } saved &&
                services.EditSessions.StateOf(saved) == EditState.Unchanged, () =>
            {
                var saved = services.EditSessions.LoadAll().FirstOrDefault();
                return $"job={job.State}, pending={vm.PendingEditCommitCount}, ioStopped={services.Io.IsStopped}, " +
                    $"session={(saved is null ? "missing" : services.EditSessions.StateOf(saved).ToString())}, " +
                    $"notification={vm.Notification}";
            });
            var persisted = Assert.Single(services.EditSessions.LoadAll());
            Assert.Equal(EditState.Unchanged, services.EditSessions.StateOf(persisted));
        }
        finally
        {
            File.SetUnixFileMode(above, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            AccessibilityTests.Close(services, window, root);
        }
    }

    /// <summary>
    /// A guard against a hang, not a time the edit has to meet: every step runs a real sshd. A save on the Mac CI runner once
    /// outlasted it, and not because that machine was busy: FileCat listed every folder above the file several times, and the
    /// temporary folder, one of them, held 41,000 entries, nearly all of them left by ended .NET processes.
    /// </summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(2);

    private static async Task Wait(Func<bool> ready, Func<string>? detail = null, [CallerArgumentExpression(nameof(ready))] string step = "")
    {
        var waited = Stopwatch.StartNew();
        while (!ready() && waited.Elapsed < Patience)
            await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.True(ready(), $"The OpenSSH edit did not get past this step in {waited.Elapsed.TotalSeconds:0} s: {step} {detail?.Invoke()}");
    }
}
