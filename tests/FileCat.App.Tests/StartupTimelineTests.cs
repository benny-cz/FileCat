using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using FileCat.App.Services;
using FileCat.Core.Diagnostics;
using static FileCat.Tests.ProcessAuthorityScopes;

namespace FileCat.App.Tests;

/// <summary>The one log line that says where the time of a start went (first-start plan, phase 1).</summary>
public sealed class StartupTimelineTests
{
    private const string Heading = "Startup timeline, ms since the process was created:";
    private static readonly DateTime Created = new(2026, 12, 22, 22, 0, 0, DateTimeKind.Utc);

    /// <summary>A reading of the steady clock, <paramref name="ms"/> after one taken at Main.</summary>
    private static long After(double ms) => 1_000 * Stopwatch.Frequency + (long)(ms * Stopwatch.Frequency / 1000);

    [Fact]
    public void The_line_names_every_step_in_the_order_of_a_start_counted_from_the_process_creation()
    {
        var timeline = new StartupTimeline();
        int n = 0;
        foreach (var step in Enum.GetValues<StartupStep>()) timeline.Mark(step, After(100 * n++), Created.AddMilliseconds(812));
        Assert.Equal(Heading + " main=812 admitted=912 instance=1012 platform=1112 xaml=1212 services=1312 window=1412 first-frame=1512 panels=1612",
            timeline.Describe(Created));
    }

    [Fact]
    public void A_clock_corrected_during_the_start_moves_no_step_and_only_the_first_time_counts()
    {
        var timeline = new StartupTimeline();
        timeline.Mark(StartupStep.Main, After(0), Created.AddMilliseconds(50));
        // Windows sets the clock back an hour, as a machine just restored does.
        timeline.Mark(StartupStep.Services, After(400), Created.AddHours(-1));
        timeline.Mark(StartupStep.Services, After(9000), Created);
        Assert.Equal(Heading + " main=50 admitted=- instance=- platform=- xaml=- services=450 window=- first-frame=- panels=-", timeline.Describe(Created));
        // Set back before Main instead, the process would seem to start before it was created.
        Assert.StartsWith(Heading + " main=0 ", timeline.Describe(Created.AddSeconds(5)), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Nothing_is_written_before_the_panels_are_drawn_and_then_one_line_is()
    {
        string logs = Path.Combine(Path.GetTempPath(), "filecat-timeline-" + Guid.NewGuid().ToString("N"));
        var window = new Window { Width = 200, Height = 100, Content = new TextBlock { Text = "frame" } };
        try
        {
            using (Ordinary()) AppLog.Initialize(logs);
            string[] Lines() => File.Exists(AppLog.CurrentLogFile)
                ? File.ReadAllLines(AppLog.CurrentLogFile).Where(line => line.Contains(Heading, StringComparison.Ordinal)).ToArray() : [];
            var timeline = new StartupTimeline();
            for (var step = StartupStep.Main; step < StartupStep.Window; step++) timeline.Mark(step);
            Assert.Empty(Lines());

            // The window builds its panels at background priority, in a handler of its own that comes first.
            string[]? whenPanelsAreBuilt = null;
            Task? finished = null;
            window.Opened += (_, _) => Dispatcher.UIThread.Post(() => whenPanelsAreBuilt = Lines(), DispatcherPriority.Background);
            window.Opened += (_, _) => finished = timeline.FinishAsync(window);
            window.Show();
            for (int i = 0; i < 200 && finished is not { IsCompleted: true }; i++)
            {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }
            Assert.NotNull(finished);
            await finished.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.NotNull(whenPanelsAreBuilt);
            Assert.Empty(whenPanelsAreBuilt);

            // Every step is there, none before the one that comes before it.
            string line = Assert.Single(Lines());
            var steps = line[(line.IndexOf(Heading, StringComparison.Ordinal) + Heading.Length + 1)..].Split(' ').Select(part => part.Split('=')).ToArray();
            Assert.Equal(["main", "admitted", "instance", "platform", "xaml", "services", "window", "first-frame", "panels"], steps.Select(part => part[0]));
            int[] times = steps.Select(part => int.Parse(part[1], System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            Assert.Equal(times.Order(), times);

            timeline.Write();
            Assert.Single(Lines());
            // A process that did not start in Main, such as this one, has no timeline to write.
            new StartupTimeline().Write();
            Assert.Single(Lines());
        }
        finally
        {
            window.Close();
            using (ElevatedOrRoot(assumed: true)) AppLog.Initialize(logs); // The log is the process's: leave it pointing nowhere.
            if (Directory.Exists(logs)) Directory.Delete(logs, recursive: true);
        }
    }
}
