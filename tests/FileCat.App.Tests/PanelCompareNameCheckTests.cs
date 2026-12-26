using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FileCat.App.ViewModels;
using FileCat.Core.Compare;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using Location = FileCat.Core.Resources.Location;
using ResourceProvider = FileCat.Core.Resources.ResourceProvider;

namespace FileCat.App.Tests;

/// <summary>
/// C-02, review round 2 (Core and App), #3: a panel compare that stops while it checks names takes "Checking names: n of N"
/// away from both panels, as a finished compare does. Before, the label was cleared only after the compare returned; a stop
/// throws, so both panels kept it until they were left.
/// </summary>
public sealed class PanelCompareNameCheckTests
{
    [AvaloniaTheory]
    [InlineData("left")]
    [InlineData("right")]
    public async Task A_compare_stopped_while_it_checks_names_takes_the_progress_from_both_panels(string reread)
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        var provider = new NameCheckProvider();
        services.Providers.Register(provider);
        Task? compare = null;
        try
        {
            var left = vm.Workspace.Panels[0].ActiveTab!;
            var right = vm.Workspace.Panels[1].ActiveTab!;
            left.Navigate(new Location(provider.Scheme, "left"));
            right.Navigate(new Location(provider.Scheme, "right"));
            vm.Workspace.Activate(left.Panel);
            await Wait(() => left.Listing.State == ListingState.Complete && right.Listing.State == ListingState.Complete);
            compare = (Task)typeof(MainViewModel).GetMethod("CompareDirectoriesAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, null)!;
            await Wait(() => window.GetVisualDescendants().OfType<Button>().Any(button => button.Content as string == "Compare"));
            window.GetVisualDescendants().OfType<Button>().Single(button => button.Content as string == "Compare").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            // Every name is on one side only, and each lookup waits: both panels say how far the name checks have come.
            await Wait(() => provider.Waiting > 0 && left.ComparisonLabel?.StartsWith("Checking names: ", StringComparison.Ordinal) == true &&
                right.ComparisonLabel == left.ComparisonLabel);
            // A folder read again changes its listing, and the compare stops in the middle of its lookups.
            (reread == "left" ? left : right).Refresh();
            await compare.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
            Assert.True(provider.Canceled > 0, "No lookup saw the stop.");
            Assert.Null(left.ComparisonLabel);
            Assert.Null(right.ComparisonLabel);
        }
        finally
        {
            provider.Release.Set();
            if (compare is not null) await Task.WhenAny(compare, Task.Delay(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken));
            AccessibilityTests.Close(services, window, root);
            provider.Release.Dispose();
        }
    }

    private static async Task Wait(Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(timer.Elapsed < TimeSpan.FromSeconds(10), "Owned panel compare checkpoint timed out");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>
    /// Two folders on two devices, "left" and "right", whose names are all on one side; a Windows volume's rules, so every
    /// one-sided name is looked up in the other folder, and every lookup waits for <see cref="Release"/> or the stop.
    /// </summary>
    private sealed class NameCheckProvider : ResourceProvider, IFolderNameFacts
    {
        private int _waiting, _canceled;
        public readonly ManualResetEventSlim Release = new(false);
        public int Waiting => Volatile.Read(ref _waiting);
        public int Canceled => Volatile.Read(ref _canceled);
        public override string Scheme => "ownedpanelnamechecks";
        public override string GetDisplayPath(Location location) => location.Path;
        public override string GetDeviceKey(Location location) => Scheme + ":" + location.Path;
        public override Location? GetParent(Location location) => null;
        public override Location? GetChildLocation(Location location, in EntryData entry) => null;
        public override LocationCapabilities GetCapabilities(Location location) => LocationCapabilities.Enumerate;
        public override IFolderNameFacts? NameFacts => this;
        public override Task EnumerateAsync(Location location, IEnumerationSink sink, CancellationToken ct)
        {
            sink.AddBatch(Enumerable.Range(0, 20).Select(index => new EntryData($"{location.Path}-{index:D2}.bin", EntryKind.File, 100 + index)).ToArray());
            return Task.CompletedTask;
        }
        public FolderFacts Describe(Location folder, CancellationToken ct) =>
            new(FolderClass.Windows) { CaseSensitive = false, Device = folder.Path, FileIdsCount = true, OneCaseRule = true };
        public INameLookupSession OpenLookups(Location folder, CancellationToken ct) => new Session(this);
        public LocalizedText? RefuseName(string name) => null;

        private sealed class Session(NameCheckProvider provider) : INameLookupSession
        {
            public NameLookup Lookup(string name, CancellationToken ct)
            {
                Interlocked.Increment(ref provider._waiting);
                try { provider.Release.Wait(ct); }
                catch (OperationCanceledException) { Interlocked.Increment(ref provider._canceled); throw; }
                finally { Interlocked.Decrement(ref provider._waiting); }
                return NameLookup.NotFound;
            }
            public void Dispose() { }
        }
    }
}
