using JiraAdoSync.Core.Config;
using JiraAdoSync.Core.Model;
using JiraAdoSync.Core.Sync;

namespace JiraAdoSync.Core.Tests;

public class SyncProcessorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);

    private static ProjectMapping Mapping() => new()
    {
        Id = "proj",
        JiraProject = "PROJ",
        AdoProject = "Project",
        AreaPath = "Project\\Team",
        StatusMap = new Dictionary<string, string>
        {
            ["To Do"] = "New",
            ["In Progress"] = "Active",
            ["Done"] = "Closed",
        },
    };

    private static SyncState Linked(DateTimeOffset changedAt) =>
        new("PROJ-1", "42", "hash-before", changedAt, Side.Ado);

    private static SyncEvent JiraEvent(
        string title = "Changed",
        string status = "In Progress",
        bool echo = false,
        DateTimeOffset? at = null) =>
        new(Side.Jira, echo, at ?? T0.AddMinutes(1), title, "desc", status, null);

    private static SyncEvent AdoEvent(string title = "From ADO", string state = "Closed") =>
        new(Side.Ado, false, T0.AddMinutes(1), title, "desc", state, null);

    [Fact]
    public async Task JiraChangeIsWrittenToLinkedAdoItemAndStateIsStored()
    {
        var store = new InMemorySyncStateStore();
        store.Seed("proj", Linked(T0));
        var jira = new FakeJiraClient();
        var ado = new FakeAdoClient();
        var processor = new SyncProcessor(jira, ado, store, TimeProvider.System);

        var outcome = await processor.ProcessAsync(
            new SourceChange(Side.Jira, "PROJ-1", JiraEvent(title: "Changed")),
            Mapping(),
            CancellationToken.None);

        Assert.IsType<SyncOutcome.Written>(outcome);
        var write = Assert.Single(ado.Applied);
        Assert.Equal("42", write.WorkItemId);
        Assert.Equal("Changed", write.Item.Title);
        Assert.Equal("In Progress", write.Item.JiraStatus);
        Assert.Empty(jira.Applied);

        var saved = await store.FindByJiraKeyAsync("proj", "PROJ-1", CancellationToken.None);
        Assert.Equal(T0.AddMinutes(1), saved!.State.LastChangedAt);
        Assert.Equal(Side.Jira, saved.State.LastWriter);
    }

    [Fact]
    public async Task AdoChangeIsWrittenToLinkedJiraIssue()
    {
        var store = new InMemorySyncStateStore();
        store.Seed("proj", Linked(T0));
        var jira = new FakeJiraClient();
        var ado = new FakeAdoClient();
        var processor = new SyncProcessor(jira, ado, store, TimeProvider.System);

        var outcome = await processor.ProcessAsync(
            new SourceChange(Side.Ado, "42", AdoEvent(title: "From ADO", state: "Closed")),
            Mapping(),
            CancellationToken.None);

        Assert.IsType<SyncOutcome.Written>(outcome);
        var write = Assert.Single(jira.Applied);
        Assert.Equal("PROJ-1", write.IssueKey);
        Assert.Equal("From ADO", write.Item.Title);
        Assert.Equal("Done", write.Item.JiraStatus);
        Assert.Empty(ado.Applied);
    }

    [Fact]
    public async Task SameDeliveryTwiceWritesOnlyOnce()
    {
        var store = new InMemorySyncStateStore();
        store.Seed("proj", Linked(T0));
        var ado = new FakeAdoClient();
        var processor = new SyncProcessor(new FakeJiraClient(), ado, store, TimeProvider.System);
        var change = new SourceChange(Side.Jira, "PROJ-1", JiraEvent());

        var first = await processor.ProcessAsync(change, Mapping(), CancellationToken.None);
        var second = await processor.ProcessAsync(change, Mapping(), CancellationToken.None);

        Assert.IsType<SyncOutcome.Written>(first);
        Assert.Equal(new SyncOutcome.Skipped(SkipReason.NoChange), second);
        Assert.Single(ado.Applied);
    }

    [Fact]
    public async Task EchoOfTheSyncsOwnWriteIsNotWritten()
    {
        var store = new InMemorySyncStateStore();
        store.Seed("proj", Linked(T0));
        var ado = new FakeAdoClient();
        var processor = new SyncProcessor(new FakeJiraClient(), ado, store, TimeProvider.System);

        var outcome = await processor.ProcessAsync(
            new SourceChange(Side.Jira, "PROJ-1", JiraEvent(echo: true)),
            Mapping(),
            CancellationToken.None);

        Assert.Equal(new SyncOutcome.Skipped(SkipReason.EchoSuppressed), outcome);
        Assert.Empty(ado.Applied);
    }

    [Fact]
    public async Task OlderChangeDoesNotOverwriteNewerChange()
    {
        var store = new InMemorySyncStateStore();
        store.Seed("proj", Linked(T0.AddHours(1)));
        var ado = new FakeAdoClient();
        var processor = new SyncProcessor(new FakeJiraClient(), ado, store, TimeProvider.System);

        var outcome = await processor.ProcessAsync(
            new SourceChange(Side.Jira, "PROJ-1", JiraEvent(at: T0)),
            Mapping(),
            CancellationToken.None);

        Assert.Equal(new SyncOutcome.Skipped(SkipReason.StaleEvent), outcome);
        Assert.Empty(ado.Applied);
    }

    [Fact]
    public async Task ChangeToUnlinkedIssueIsNotWritten()
    {
        var store = new InMemorySyncStateStore();
        var ado = new FakeAdoClient();
        var processor = new SyncProcessor(new FakeJiraClient(), ado, store, TimeProvider.System);

        var outcome = await processor.ProcessAsync(
            new SourceChange(Side.Jira, "PROJ-9", JiraEvent()),
            Mapping(),
            CancellationToken.None);

        Assert.Equal(new SyncOutcome.Skipped(SkipReason.NotLinked), outcome);
        Assert.Empty(ado.Applied);
    }

    [Fact]
    public async Task FailedTargetWriteThrowsAndLeavesStateUnchanged()
    {
        var store = new InMemorySyncStateStore();
        store.Seed("proj", Linked(T0));
        var processor = new SyncProcessor(new FakeJiraClient(), new FakeAdoClient { FailWith = new HttpRequestException("503") }, store, TimeProvider.System);

        // The queue retries a thrown exception. Nothing is saved, so the retry decides again from the old state.
        await Assert.ThrowsAsync<HttpRequestException>(() => processor.ProcessAsync(
            new SourceChange(Side.Jira, "PROJ-1", JiraEvent()),
            Mapping(),
            CancellationToken.None));

        var saved = await store.FindByJiraKeyAsync("proj", "PROJ-1", CancellationToken.None);
        Assert.Equal("hash-before", saved!.State.LastSyncedHash);
    }

    [Fact]
    public async Task ConcurrentStateChangeIsReportedAsConflict()
    {
        var store = new InMemorySyncStateStore();
        store.Seed("proj", Linked(T0));
        store.ConcurrentWriteBeforeNextSave = true;
        var ado = new FakeAdoClient();
        var processor = new SyncProcessor(new FakeJiraClient(), ado, store, TimeProvider.System);

        var outcome = await processor.ProcessAsync(
            new SourceChange(Side.Jira, "PROJ-1", JiraEvent()),
            Mapping(),
            CancellationToken.None);

        Assert.Equal(new SyncOutcome.Conflict(), outcome);
        // The pair is leased before the target is written (#26): the lease fails, so nothing is written. The retry
        // decides again from the state the other writer saved.
        Assert.Empty(ado.Applied);
    }

    private static ProjectMapping CreatingMapping() => new()
    {
        Id = "proj",
        JiraProject = "PROJ",
        AdoProject = "Project",
        AreaPath = "Project\\Team",
        StatusMap = new Dictionary<string, string>
        {
            ["To Do"] = "New",
            ["In Progress"] = "Active",
            ["Done"] = "Closed",
        },
        CreateInAdo = new AdoCreation("sync-ado", new Dictionary<string, string> { ["Story"] = "User Story" }),
    };

    private static SourceChange LabelledJiraChange(string title = "New story") =>
        new(Side.Jira, "PROJ-1", JiraEvent(title: title) with { Labels = ["sync-ado"], IssueType = "Story" });

    [Fact]
    public async Task LabelledJiraIssueCreatesTheWorkItemAndStoresThePair()
    {
        var store = new InMemorySyncStateStore();
        var ado = new FakeAdoClient { NextId = "101" };
        var processor = new SyncProcessor(new FakeJiraClient(), ado, store, TimeProvider.System);

        var outcome = await processor.ProcessAsync(LabelledJiraChange(), CreatingMapping(), CancellationToken.None);

        Assert.Equal(new SyncOutcome.Created("101"), outcome);
        var created = Assert.Single(ado.Created);
        Assert.Equal("PROJ-1", created.JiraKey);
        Assert.Equal("User Story", created.WorkItemType);
        Assert.Equal("New story", created.Item.Title);

        var pair = store.Get("proj", "PROJ-1")!;
        Assert.Equal("101", pair.AdoWorkItemId);
        Assert.Equal(created.Item.Hash(), pair.LastSyncedHash);
        Assert.Equal(Side.Jira, pair.LastWriter);
    }

    [Fact]
    public async Task SameLabelledEventTwiceCreatesOnce()
    {
        var store = new InMemorySyncStateStore();
        var ado = new FakeAdoClient();
        var processor = new SyncProcessor(new FakeJiraClient(), ado, store, TimeProvider.System);

        await processor.ProcessAsync(LabelledJiraChange(), CreatingMapping(), CancellationToken.None);
        var second = await processor.ProcessAsync(LabelledJiraChange(), CreatingMapping(), CancellationToken.None);

        Assert.Equal(new SyncOutcome.Skipped(SkipReason.NoChange), second);
        Assert.Single(ado.Created);
    }

    [Fact]
    public async Task WorkItemFromAnEarlierAttemptIsAdoptedNotCreatedAgain()
    {
        // An earlier attempt created the work item, but its save failed. The retry finds the work item by its tag.
        var store = new InMemorySyncStateStore();
        var ado = new FakeAdoClient { AlreadyCreated = "77" };
        var processor = new SyncProcessor(new FakeJiraClient(), ado, store, TimeProvider.System);

        var outcome = await processor.ProcessAsync(LabelledJiraChange(), CreatingMapping(), CancellationToken.None);

        Assert.Equal(new SyncOutcome.Created("77"), outcome);
        Assert.Empty(ado.Created);
        var applied = Assert.Single(ado.Applied);
        Assert.Equal("77", applied.WorkItemId);
        Assert.Equal("77", store.Get("proj", "PROJ-1")!.AdoWorkItemId);
    }

    [Fact]
    public async Task ProcessorThatLosesTheRaceDeletesItsOwnWorkItem()
    {
        // Two deliveries for the same issue run at once. The other processor stores its pair while this one creates.
        var store = new InMemorySyncStateStore();
        var ado = new FakeAdoClient
        {
            NextId = "102",
            AfterCreate = () => store.Seed("proj", new SyncState("PROJ-1", "101", "hash-of-other", T0, Side.Jira)),
        };
        var processor = new SyncProcessor(new FakeJiraClient(), ado, store, TimeProvider.System);

        var outcome = await processor.ProcessAsync(LabelledJiraChange(), CreatingMapping(), CancellationToken.None);

        Assert.IsType<SyncOutcome.Conflict>(outcome);
        Assert.Equal(["102"], ado.Deleted);
        Assert.Equal("101", store.Get("proj", "PROJ-1")!.AdoWorkItemId);
    }

    [Fact]
    public async Task AWorkItemThatTheWinnerAdoptedIsNotDeletedByTheLoser()
    {
        // The other processor found this one's new work item by its tag, adopted it and stored its pair first (#78).
        var store = new InMemorySyncStateStore();
        var ado = new FakeAdoClient
        {
            NextId = "102",
            AfterCreate = () => store.Seed("proj", new SyncState("PROJ-1", "102", "hash-of-other", T0, Side.Jira)),
        };
        var processor = new SyncProcessor(new FakeJiraClient(), ado, store, TimeProvider.System);

        var outcome = await processor.ProcessAsync(LabelledJiraChange(), CreatingMapping(), CancellationToken.None);
        var retried = await processor.ProcessAsync(LabelledJiraChange(), CreatingMapping(), CancellationToken.None);

        Assert.IsType<SyncOutcome.Conflict>(outcome);
        Assert.Empty(ado.Deleted);
        Assert.IsType<SyncOutcome.Written>(retried);
        Assert.Equal("102", Assert.Single(ado.Applied).WorkItemId);
        Assert.Equal("102", store.Get("proj", "PROJ-1")!.AdoWorkItemId);
    }

    [Fact]
    public async Task AdoptedWorkItemIsNeverDeletedWhenTheRaceIsLost()
    {
        var store = new InMemorySyncStateStore();
        var ado = new FakeAdoClient { AlreadyCreated = "101" };
        store.ConcurrentWriteBeforeNextSave = true;
        var processor = new SyncProcessor(new FakeJiraClient(), ado, store, TimeProvider.System);

        var outcome = await processor.ProcessAsync(LabelledJiraChange(), CreatingMapping(), CancellationToken.None);

        Assert.IsType<SyncOutcome.Conflict>(outcome);
        Assert.Empty(ado.Deleted);
    }

    [Fact]
    public async Task FailedCreateSavesNothing()
    {
        var store = new InMemorySyncStateStore();
        var ado = new FakeAdoClient { FailWith = new HttpRequestException("ADO unavailable") };
        var processor = new SyncProcessor(new FakeJiraClient(), ado, store, TimeProvider.System);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            processor.ProcessAsync(LabelledJiraChange(), CreatingMapping(), CancellationToken.None));

        Assert.Null(store.Get("proj", "PROJ-1"));
    }

    [Fact]
    public async Task AdoEchoOfTheCreatedWorkItemIsNotWrittenToJira()
    {
        // The service hook reports the new work item. Even when the identity is not recognised, the hash check stops it.
        var store = new InMemorySyncStateStore();
        var jira = new FakeJiraClient();
        var processor = new SyncProcessor(jira, new FakeAdoClient { NextId = "101" }, store, TimeProvider.System);
        await processor.ProcessAsync(LabelledJiraChange(title: "New story"), CreatingMapping(), CancellationToken.None);

        var echo = await processor.ProcessAsync(
            new SourceChange(Side.Ado, "101", new SyncEvent(Side.Ado, false, T0.AddMinutes(2), "New story", "desc", "Active", null)),
            CreatingMapping(),
            CancellationToken.None);

        Assert.Equal(new SyncOutcome.Skipped(SkipReason.NoChange), echo);
        Assert.Empty(jira.Applied);
    }

    [Fact]
    public async Task AdoEventOfTheNewWorkItemBeforeThePairIsStoredIsNotLinked()
    {
        var processor = new SyncProcessor(new FakeJiraClient(), new FakeAdoClient(), new InMemorySyncStateStore(), TimeProvider.System);

        var outcome = await processor.ProcessAsync(
            new SourceChange(Side.Ado, "101", new SyncEvent(Side.Ado, false, T0, "New story", "desc", "Active", null)),
            CreatingMapping(),
            CancellationToken.None);

        Assert.Equal(new SyncOutcome.Skipped(SkipReason.NotLinked), outcome);
    }
}
