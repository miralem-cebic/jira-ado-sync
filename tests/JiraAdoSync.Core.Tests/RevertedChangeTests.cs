using JiraAdoSync.Core.Config;
using JiraAdoSync.Core.Model;
using JiraAdoSync.Core.Sync;

namespace JiraAdoSync.Core.Tests;

/// <summary>
/// A change that was reverted on its side before it was synced is not written afterwards (#77). An event that matches the
/// stored state skips the write, but its time is stored for its side, so that an older event of that side, still waiting
/// in the queue, is stale. The other side's events are not affected: their changes are still written.
/// </summary>
public class RevertedChangeTests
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

    private static SourceChange Jira(string title, DateTimeOffset at) =>
        new(Side.Jira, "PROJ-1", new SyncEvent(Side.Jira, false, at, title, "Text", "In Progress", "alice"));

    private static SourceChange Ado(string title, DateTimeOffset at, string description = "Text") =>
        new(Side.Ado, "42", new SyncEvent(Side.Ado, false, at, title, description, "Active", "alice"));

    /// <summary>A store with the pair synced with title A at one minute past T0.</summary>
    private static async Task<InMemorySyncStateStore> SyncedWithA(FakeAdoClient ado)
    {
        var store = new InMemorySyncStateStore();
        store.Seed("proj", new SyncState("PROJ-1", "42", "hash-before", T0, Side.Ado));
        var processor = new SyncProcessor(new FakeJiraClient(), ado, store, new ManualTimeProvider(Now));
        var outcome = await processor.ProcessAsync(Jira("A", T0.AddMinutes(1)), Mapping, CancellationToken.None).ConfigureAwait(false);
        Assert.IsType<SyncOutcome.Written>(outcome);
        return store;
    }

    [Fact]
    public async Task AFailedWriteThatIsRetriedAfterItsRevertIsNotWritten()
    {
        var ado = new FakeAdoClient();
        var store = await SyncedWithA(ado);
        var failing = new SyncProcessor(
            new FakeJiraClient(),
            new FakeAdoClient { FailWith = new HttpRequestException("503") },
            store,
            new ManualTimeProvider(Now));
        var processor = new SyncProcessor(new FakeJiraClient(), ado, store, new ManualTimeProvider(Now));

        // B fails on the target write and leaves its lease. A, the revert, comes in before B's retry.
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            failing.ProcessAsync(Jira("B", T0.AddMinutes(2)), Mapping, CancellationToken.None));
        var revert = await processor.ProcessAsync(Jira("A", T0.AddMinutes(3)), Mapping, CancellationToken.None);

        var afterTheLease = new SyncProcessor(
            new FakeJiraClient(),
            ado,
            store,
            new ManualTimeProvider(Now + SyncProcessor.LeaseDuration + TimeSpan.FromMinutes(1)));
        var retried = await afterTheLease.ProcessAsync(Jira("B", T0.AddMinutes(2)), Mapping, CancellationToken.None);

        Assert.Equal(new SyncOutcome.Skipped(SkipReason.NoChange), revert);
        Assert.Equal(new SyncOutcome.Skipped(SkipReason.StaleEvent), retried);
        Assert.Equal(["A"], ado.Applied.Select(write => write.Item.Title));
    }

    [Fact]
    public async Task AnUnchangedEventOfTheOtherSideDoesNotHoldBackAChange()
    {
        var ado = new FakeAdoClient();
        var store = await SyncedWithA(ado);
        var processor = new SyncProcessor(new FakeJiraClient(), ado, store, new ManualTimeProvider(Now));

        // Someone changes an unsynced field of the work item while B from Jira still waits in the queue.
        var unchanged = await processor.ProcessAsync(Ado("A", T0.AddMinutes(3)), Mapping, CancellationToken.None);
        var change = await processor.ProcessAsync(Jira("B", T0.AddMinutes(2)), Mapping, CancellationToken.None);

        Assert.Equal(new SyncOutcome.Skipped(SkipReason.NoChange), unchanged);
        Assert.IsType<SyncOutcome.Written>(change);
        Assert.Equal(["A", "B"], ado.Applied.Select(write => write.Item.Title));
    }

    [Fact]
    public async Task TheSeenTimeOfASideSurvivesAWriteFromTheOtherSide()
    {
        var ado = new FakeAdoClient();
        var jira = new FakeJiraClient();
        var store = await SyncedWithA(ado);
        var processor = new SyncProcessor(jira, ado, store, new ManualTimeProvider(Now));

        // Jira went A, B, A. The second A comes first; then an ADO change; then B.
        await processor.ProcessAsync(Jira("A", T0.AddMinutes(5)), Mapping, CancellationToken.None);
        var adoChange = await processor.ProcessAsync(Ado("A", T0.AddMinutes(4), description: "From ADO"), Mapping, CancellationToken.None);
        var delayed = await processor.ProcessAsync(Jira("B", T0.AddMinutes(4).AddSeconds(30)), Mapping, CancellationToken.None);

        Assert.IsType<SyncOutcome.Written>(adoChange);
        Assert.Equal(new SyncOutcome.Skipped(SkipReason.StaleEvent), delayed);
        Assert.Equal(["A"], ado.Applied.Select(write => write.Item.Title));
    }

    [Fact]
    public async Task AnUnchangedEventKeepsTheLeaseOfAProcessorThatIsWriting()
    {
        var ado = new FakeAdoClient();
        var store = await SyncedWithA(ado);
        store.LeaseUntil("proj", "PROJ-1", Now.AddMinutes(3));
        var processor = new SyncProcessor(new FakeJiraClient(), ado, store, new ManualTimeProvider(Now));

        var outcome = await processor.ProcessAsync(Jira("A", T0.AddMinutes(3)), Mapping, CancellationToken.None);

        Assert.Equal(new SyncOutcome.Skipped(SkipReason.NoChange), outcome);
        Assert.Equal(T0.AddMinutes(3), store.Get("proj", "PROJ-1")!.JiraSeenAt);
        Assert.Equal(Now.AddMinutes(3), store.Find("proj", "PROJ-1")!.LeasedUntil);
    }

    [Fact]
    public async Task TheSameUnchangedEventTwiceSavesOnce()
    {
        var ado = new FakeAdoClient();
        var store = await SyncedWithA(ado);
        var processor = new SyncProcessor(new FakeJiraClient(), ado, store, new ManualTimeProvider(Now));

        await processor.ProcessAsync(Jira("A", T0.AddMinutes(3)), Mapping, CancellationToken.None);
        var afterFirst = store.Find("proj", "PROJ-1")!.ETag;
        var second = await processor.ProcessAsync(Jira("A", T0.AddMinutes(3)), Mapping, CancellationToken.None);

        Assert.Equal(new SyncOutcome.Skipped(SkipReason.NoChange), second);
        Assert.Equal(afterFirst, store.Find("proj", "PROJ-1")!.ETag);
    }

    [Fact]
    public async Task AnUnchangedEventThatLosesTheSaveIsRetried()
    {
        var ado = new FakeAdoClient();
        var store = await SyncedWithA(ado);
        store.ConcurrentWriteBeforeNextSave = true;
        var processor = new SyncProcessor(new FakeJiraClient(), ado, store, new ManualTimeProvider(Now));

        var outcome = await processor.ProcessAsync(Jira("A", T0.AddMinutes(3)), Mapping, CancellationToken.None);

        Assert.Equal(new SyncOutcome.Conflict(), outcome);
    }

    [Fact]
    public async Task TheEchoOfTheSyncsOwnWriteStoresNothing()
    {
        var ado = new FakeAdoClient();
        var store = await SyncedWithA(ado);
        var before = store.Find("proj", "PROJ-1")!.ETag;
        var jira = new FakeJiraClient();
        var processor = new SyncProcessor(jira, ado, store, new ManualTimeProvider(Now));
        var echo = new SourceChange(Side.Ado, "42", new SyncEvent(Side.Ado, true, T0.AddMinutes(3), "A", "Text", "Active", "alice"));

        var outcome = await processor.ProcessAsync(echo, Mapping, CancellationToken.None);

        Assert.Equal(new SyncOutcome.Skipped(SkipReason.EchoSuppressed), outcome);
        Assert.Empty(jira.Applied);
        Assert.Equal(before, store.Find("proj", "PROJ-1")!.ETag);
    }
}
