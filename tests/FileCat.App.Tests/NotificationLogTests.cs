using Avalonia.Headless.XUnit;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Diagnostics;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.State;
using FileCat.Tests;

namespace FileCat.App.Tests;

/// <summary>
/// A person reads a notification in the language of the window. The log keeps the English of an error, because whoever helps
/// with a problem reads that file (the plan's §4.12.3).
/// </summary>
public sealed class NotificationLogTests
{
    [AvaloniaFact]
    public void Error_notification_is_logged_in_English()
    {
        using var ordinary = ProcessAuthorityScopes.Ordinary(); // an administrator window keeps no log
        string root = Path.Combine(Path.GetTempPath(), "filecat-notification-log", Guid.NewGuid().ToString("N"));
        try
        {
            using var services = AppServices.CreateForPaths(AppPaths.Resolve(overrideRoot: root));
            var main = new MainViewModel(services);
            string mark = Guid.NewGuid().ToString("N");
            string[] Logged() => [.. File.ReadAllLines(AppLog.CurrentLogFile).Where(line => line.Contains(mark, StringComparison.Ordinal))];

            using var language = Loc.UseForTest("qps-ploc");
            // The reason inside the message is a text of FileCat's too, as an error's message is.
            var reason = ErrorText.ForPeople(Fault.New<IOException>(ServicesMsg.PictureDecoderNotStartedText));
            main.Notify(StartupMsg.WorkspaceAutosavePausedText(Fmt.Sentences(reason, LocalizedText.Foreign(mark))), isError: true);

            string shown = Assert.IsType<UserNotification>(main.CurrentNotification).Message;
            Assert.StartsWith("[", shown, StringComparison.Ordinal);
            Assert.Contains(mark, shown, StringComparison.Ordinal);
            string logged = Assert.Single(Logged());
            Assert.EndsWith("User notification: Workspace autosave is paused because its private local slot could not be claimed: " +
                "The picture decoder could not be started. " + mark, logged, StringComparison.Ordinal);
            Assert.DoesNotContain('[', logged);

            // What is no error is only shown.
            main.Notify(StartupMsg.WorkspaceAutosavePausedText(LocalizedText.Foreign(mark)));
            Assert.Single(Logged());
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }
}
