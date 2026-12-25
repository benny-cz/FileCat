using FileCat.Archives.Cab;

namespace FileCat.Core.Tests;

public sealed class HostBudgetTests
{
    [Fact]
    public void Reads_are_refused_once_they_would_pass_the_larger_of_64_MiB_and_twice_the_file()
    {
        var small = new HostBudget(1);
        Assert.Equal(67_108_864, small.MaxReadBytes);
        for (int i = 0; i < 64; i++) Assert.True(small.TryRead(1L << 20));
        Assert.True(small.TryRead(0));
        Assert.False(small.TryRead(1));
        Assert.True(small.Exhausted);

        var medium = new HostBudget(100L << 20);
        Assert.Equal(209_715_200, medium.MaxReadBytes);
        Assert.True(medium.TryRead(200L << 20));
        Assert.False(medium.TryRead(1));

        foreach (long length in new[] { 128L << 20, long.MaxValue })
        {
            var large = new HostBudget(length);
            Assert.Equal(268_435_456, large.MaxReadBytes);
            Assert.True(large.TryRead(268_435_456));
            Assert.False(large.TryRead(1));
        }
    }

    [Fact]
    public void The_4097th_candidate_is_refused()
    {
        var budget = new HostBudget(1);
        for (int i = 0; i < HostBudget.MaxCandidates; i++) Assert.True(budget.TryCandidate());
        Assert.False(budget.TryCandidate());
        Assert.True(budget.Exhausted);
    }

    [Fact]
    public void Chain_steps_are_refused_once_they_would_pass_16777216()
    {
        var budget = new HostBudget(1);
        Assert.True(budget.TryChainSteps(1_000));
        Assert.True(budget.TryChainSteps(HostBudget.MaxChainSteps - 1_000));
        Assert.False(budget.TryChainSteps(1));
        Assert.True(budget.Exhausted);
    }

    [Fact]
    public void Exhausted_is_set_by_the_first_refusal_and_stays_set()
    {
        var read = new HostBudget(1);
        Assert.False(read.Exhausted);
        Assert.False(read.TryRead(HostBudget.MinimumReadBytes + 1));
        Assert.True(read.TryRead(1));
        Assert.True(read.Exhausted);

        var candidates = new HostBudget(1);
        Assert.False(candidates.Exhausted);
        for (int i = 0; i < HostBudget.MaxCandidates; i++) Assert.True(candidates.TryCandidate());
        Assert.False(candidates.TryCandidate());
        Assert.True(candidates.TryRead(1));
        Assert.True(candidates.Exhausted);

        var chain = new HostBudget(1);
        Assert.False(chain.Exhausted);
        Assert.False(chain.TryChainSteps(HostBudget.MaxChainSteps + 1));
        Assert.True(chain.TryRead(1));
        Assert.True(chain.Exhausted);
    }

    [Fact]
    public void Retained_indices_are_bounded_across_live_maps_and_released_on_disposal()
    {
        var budget = new HostBudget(1);
        Assert.True(budget.TryRetainIndices(HostBudget.MaxRetainedIndices / 2));
        Assert.True(budget.TryRetainIndices(HostBudget.MaxRetainedIndices / 2));
        Assert.False(budget.TryRetainIndices(1));
        budget.ReleaseIndices(HostBudget.MaxRetainedIndices / 2);
        Assert.True(budget.TryRetainIndices(HostBudget.MaxRetainedIndices / 2));
        Assert.True(budget.Exhausted);
        budget.ReleaseIndices(HostBudget.MaxRetainedIndices);
        Assert.Throws<ArgumentOutOfRangeException>(() => budget.ReleaseIndices(1));
    }
}
