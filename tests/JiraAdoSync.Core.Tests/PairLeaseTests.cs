using JiraAdoSync.Core.Config;
using JiraAdoSync.Core.Model;
using JiraAdoSync.Core.Sync;

namespace JiraAdoSync.Core.Tests;

/// <summary>
/// Two events for one pair are never written to the target at the same time (#26). The processor leases the pair's row
/// before it writes; a second processor that finds the lease writes nothing and is retried. A lease that ran out does
/// not block. The event time reaches the client, so that it can keep newer changes on the target (#27).
/// </summary>
public class PairLeaseTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);

    private static readonly ProjectMapping Mapping = new()
    {
        Id = "proj",
        JiraProject = "PROJ",
        AdoProject = "Project",
        AreaPath = "Project",
        StatusMap = new Dictionary<string, string> { ["In Progress"] = "Active" },
    };

    private static SourceChange Jira(string title, DateTimeOffset at) =>
        new(Side.Jira, "PROJ-1", new SyncEvent(Side.Jira, false, at, title, "Text", "In Progress", null));

    private static InMemorySyncStateStore Store()
    {
        var store = new InMemorySyncStateStore();
        store.Seed("proj", new SyncState("PROJ-1", "42", "hash-before", T0, Side.Ado));
        return store;
    }

    [Fact]
    public async Task AnOlderEventThatArrivesWhileANewerOneIsWrittenIsNotWritten()
    {
        var store = Store();
        var ado = new FakeAdoClient();
        var clock = new ManualTimeProvider(T0.AddDays(1));
        SyncOutcome? concurrent = null;
        ado.DuringApply = async () =>
        {
            ado.DuringApply = null;
            var other = new SyncProcessor(new FakeJiraClient(), ado, store, clock);
            concurrent = await other.ProcessAsync(Jira("older", T0.AddMinutes(1)), Mapping, CancellationToken.None).ConfigureAwait(false);
        };
        var processor = new SyncProcessor(new FakeJiraClient(), ado, store, clock);

        var outcome = await processor.ProcessAsync(Jira("newer", T0.AddMinutes(2)), Mapping, CancellationToken.None);

        Assert.IsType<SyncOutcome.Written>(outcome);
        Assert.IsType<SyncOutcome.Conflict>(concurrent);
        Assert.Equal("newer", Assert.Single(ado.Applied).Item.Title);

        var retried = await processor.ProcessAsync(Jira("older", T0.AddMinutes(1)), Mapping, CancellationToken.None);
        Assert.Equal(new SyncOutcome.Skipped(SkipReason.StaleEvent), retried);
    }

    [Fact]
    public async Task ANewerEventThatArrivesWhileAnOlderOneIsWrittenWinsOnItsRetry()
    {
        var store = Store();
        var ado = new FakeAdoClient();
        var clock = new ManualTimeProvider(T0.AddDays(1));
        SyncOutcome? concurrent = null;
        ado.DuringApply = async () =>
        {
            ado.DuringApply = null;
            var other = new SyncProcessor(new FakeJiraClient(), ado, store, clock);
            concurrent = await other.ProcessAsync(Jira("newer", T0.AddMinutes(2)), Mapping, CancellationToken.None).ConfigureAwait(false);
        };
        var processor = new SyncProcessor(new FakeJiraClient(), ado, store, clock);

        await processor.ProcessAsync(Jira("older", T0.AddMinutes(1)), Mapping, CancellationToken.None);
        Assert.IsType<SyncOutcome.Conflict>(concurrent);

        var retried = await processor.ProcessAsync(Jira("newer", T0.AddMinutes(2)), Mapping, CancellationToken.None);

        Assert.IsType<SyncOutcome.Written>(retried);
        Assert.Equal(["older", "newer"], ado.Applied.Select(write => write.Item.Title));
    }

    [Fact]
    public async Task ALeaseThatRanOutDoesNotBlock()
    {
        var store = Store();
        store.LeaseUntil("proj", "PROJ-1", T0.AddDays(1).AddMinutes(-1));
        var ado = new FakeAdoClient();
        var processor = new SyncProcessor(new FakeJiraClient(), ado, store, new ManualTimeProvider(T0.AddDays(1)));

        var outcome = await processor.ProcessAsync(Jira("title", T0.AddMinutes(1)), Mapping, CancellationToken.None);

        Assert.IsType<SyncOutcome.Written>(outcome);
    }

    [Fact]
    public async Task ASavedPairHasNoLease()
    {
        var store = Store();
        var processor = new SyncProcessor(new FakeJiraClient(), new FakeAdoClient(), store, new ManualTimeProvider(T0.AddDays(1)));

        await processor.ProcessAsync(Jira("title", T0.AddMinutes(1)), Mapping, CancellationToken.None);

        Assert.Null(store.Find("proj", "PROJ-1")!.LeasedUntil);
    }

    [Fact]
    public async Task TheEventTimeReachesTheClient()
    {
        var ado = new FakeAdoClient();
        var processor = new SyncProcessor(new FakeJiraClient(), ado, Store(), new ManualTimeProvider(T0.AddDays(1)));

        await processor.ProcessAsync(Jira("title", T0.AddMinutes(3)), Mapping, CancellationToken.None);

        Assert.Equal(T0.AddMinutes(3), Assert.Single(ado.Applied).ChangedAt);
    }
}

/// <summary>A clock that stands still at the given time.</summary>
internal sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
