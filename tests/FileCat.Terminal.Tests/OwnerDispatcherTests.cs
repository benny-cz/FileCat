namespace FileCat.Terminal.Tests;

public sealed class OwnerDispatcherTests
{
    [Fact]
    public void Reattached_host_drains_work_even_when_the_old_screen_dropped_its_wake()
    {
        var oldScreen = new Queue<Action>();
        var newScreen = new Queue<Action>();
        bool attached = false;
        var owner = new OwnerDispatcher(action => (attached ? newScreen : oldScreen).Enqueue(action));
        int applied = 0;

        owner.Post(() => applied++);
        Assert.Single(oldScreen);
        attached = true; // Terminal.Gui disposed before its queued Invoke ran.
        owner.HostReattached();
        Assert.Single(newScreen);
        newScreen.Dequeue()();
        Assert.Equal(1, applied);

        // A late duplicate wake cannot repeat an item, and later worker posts still run.
        oldScreen.Dequeue()();
        Assert.Equal(1, applied);
        owner.Post(() => applied++);
        Assert.Single(newScreen);
        newScreen.Dequeue()();
        Assert.Equal(2, applied);
    }
}
