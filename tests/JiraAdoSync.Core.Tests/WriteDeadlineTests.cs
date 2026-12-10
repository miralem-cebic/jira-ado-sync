using JiraAdoSync.Core.Config;
using JiraAdoSync.Core.Model;
using JiraAdoSync.Core.Sync;

namespace JiraAdoSync.Core.Tests;

/// <summary>
/// A write to the target never runs past the lease on its pair (#79). Four requests to Jira with the retries of ADR 0005
/// can take longer than the lease, and a second processor could then lease the pair and write a newer value, which the
/// first one would overwrite. The write gets a deadline that ends at least a minute before the lease; a write still
/// running then is cancelled, and the queue retries it.
/// </summary>
public class WriteDeadlineTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset Now = T0.AddDays(1);

    private static readonly ProjectMapping Mapping = new()
    {
        Id = "proj",
        JiraProject = "PROJ",
        AdoProject = "Project",
        AreaPath = "Project",
        StatusMap = new Dictionary<string, string> { ["In Progress"] = "Active" },
    };

    private static InMemorySyncStateStore Store()
    {
        var store = new InMemorySyncStateStore();
        store.Seed("proj", new SyncState("PROJ-1", "42", "hash-before", T0, Side.Ado));
        return store;
    }

    private static SourceChange Change(Side source) => source == Side.Jira
        ? new(Side.Jira, "PROJ-1", new SyncEvent(Side.Jira, false, T0.AddMinutes(1), "Title", "Text", "In Progress", null))
        : new(Side.Ado, "42", new SyncEvent(Side.Ado, false, T0.AddMinutes(1), "Title", "Text", "Active", null));

    [Theory]
    [InlineData(Side.Ado)]
    [InlineData(Side.Jira)]
    public async Task AWriteStillRunningAtTheDeadlineIsCancelledBeforeTheLeaseRunsOut(Side source)
    {
        var store = Store();
        var clock = new FiringTimeProvider(Now);
        var jira = new FakeJiraClient { WaitUntilCancelled = true };
        var ado = new FakeAdoClient { WaitUntilCancelled = true };
        var processor = new SyncProcessor(jira, ado, store, clock);

        var processing = processor.ProcessAsync(Change(source), Mapping, CancellationToken.None);
        var deadline = Assert.Single(clock.DueTimes);
        clock.Fire();

        await Assert.ThrowsAsync<TimeoutException>(() => processing);
        Assert.True(deadline <= SyncProcessor.LeaseDuration - TimeSpan.FromMinutes(1), $"The deadline {deadline} leaves no margin.");
        Assert.Empty(jira.Applied);
        Assert.Empty(ado.Applied);
        Assert.Equal("hash-before", store.Get("proj", "PROJ-1")!.LastSyncedHash);
    }

    [Fact]
    public async Task ACancelledCallerIsNotReportedAsATimeout()
    {
        var clock = new FiringTimeProvider(Now);
        var processor = new SyncProcessor(new FakeJiraClient { WaitUntilCancelled = true }, new FakeAdoClient(), Store(), clock);
        using var caller = new CancellationTokenSource();

        var processing = processor.ProcessAsync(Change(Side.Ado), Mapping, caller.Token);
        await caller.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => processing);
    }
}

/// <summary>A clock that stands still at the given time and runs a timer only when the test fires it.</summary>
internal sealed class FiringTimeProvider(DateTimeOffset now) : TimeProvider
{
    private readonly List<(TimerCallback Callback, object? State, TimeSpan DueTime)> _timers = [];

    public IReadOnlyList<TimeSpan> DueTimes => [.. _timers.Select(timer => timer.DueTime)];

    public override DateTimeOffset GetUtcNow() => now;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        _timers.Add((callback, state, dueTime));
        return new ManualTimer();
    }

    /// <summary>Runs every timer created so far, as if its due time had passed.</summary>
    public void Fire()
    {
        foreach (var (callback, state, _) in _timers.ToList())
        {
            callback(state);
        }
    }

    private sealed class ManualTimer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
