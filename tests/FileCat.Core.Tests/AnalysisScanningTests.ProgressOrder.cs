using FileCat.Core.Analysis;

namespace FileCat.Core.Tests;

// A progress snapshot taken before a newer one is never delivered after it, so a late Scanning report cannot undo Pausing.
public sealed partial class AnalysisScanningTests
{
    [Fact]
    public void ProgressSnapshotsAreDeliveredInTheOrderTheyWereTaken()
    {
        var order = new AnalysisProgressOrder(); var delivered = new List<string>();
        // The walker took snapshot 1 (Scanning); Pause took snapshot 2 (Pausing) and delivered it first.
        Assert.True(order.Deliver(2, () => delivered.Add("Pausing")));
        Assert.False(order.Deliver(1, () => delivered.Add("Scanning")));
        Assert.True(order.Deliver(3, () => delivered.Add("Paused")));
        Assert.Equal(["Pausing", "Paused"], delivered);

        // Concurrent deliveries keep the newest last.
        var concurrent = new AnalysisProgressOrder(); long last = 0;
        Parallel.For(1, 2001, sequence => concurrent.Deliver(sequence, () => Volatile.Write(ref last, sequence)));
        Assert.Equal(2000, Volatile.Read(ref last));
    }
}
