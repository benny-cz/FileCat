using Avalonia.Headless.XUnit;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Commands;
using FileCat.Core.Localization;
using FileCat.Core.State;
using FileCat.Tests;

namespace FileCat.App.Tests;

/// <summary>
/// A notification that comes again within a short time counts up the entry it already has. Equal is what a person reads, in
/// the language of the window: two texts of one process, so the language changes nothing (T-60 of the plan).
/// </summary>
public sealed class NotificationMergeTests
{
    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public void Equal_notifications_are_one_entry_in_every_language(string language)
    {
        using var ordinary = ProcessAuthorityScopes.Ordinary();
        string root = Path.Combine(Path.GetTempPath(), "filecat-notification-merge", Guid.NewGuid().ToString("N"));
        try
        {
            using var services = AppServices.CreateForPaths(AppPaths.Resolve(overrideRoot: root));
            var main = new MainViewModel(services);
            using var shown = Loc.UseForTest(language);

            main.Notify(MainMsg.CannotOpenText("one"), true);
            main.Notify(MainMsg.CannotOpenText("one"), true);
            var twice = Assert.Single(main.RecentNotifications);
            Assert.Equal(2, twice.Occurrences);
            Assert.Equal(MainMsg.CannotOpen("one"), twice.Message);
            Assert.Equal(language != "en", twice.Message.StartsWith('['));

            // A text that was finished before it came here, such as a provider's reason; a person reads the same.
            main.Notify(LocalizedText.Rendered(MainMsg.CannotOpen("one")), true);
            Assert.Equal(3, Assert.Single(main.RecentNotifications).Occurrences);

            // Another name, another severity, another action: another entry.
            main.Notify(MainMsg.CannotOpenText("two"), true);
            main.Notify(MainMsg.CannotOpenText("one"));
            main.Notify(MainMsg.CannotOpenText("one"), true, CommandIds.Settings);
            Assert.Equal([3, 1, 1, 1], main.RecentNotifications.Select(item => item.Occurrences));
            Assert.Equal("Repeated 3 times", UserNotificationMsg.RepeatedText(3).ToEnglish());
            Assert.Equal(UserNotificationMsg.Repeated(3), main.RecentNotifications[0].OccurrenceLabel);
            Assert.Empty(main.RecentNotifications[1].OccurrenceLabel);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }
}
