using JiraAdoSync.Core.Config;
using JiraAdoSync.Core.Model;
using JiraAdoSync.Core.Sync;

namespace JiraAdoSync.Core.Tests;

/// <summary>
/// While a Jira issue is parked in a state of ignoreJiraStates, ADO changes of title or description still reach Jira,
/// but its state does not move the issue out of the parked state (#36). The pair remembers the Jira status it was last
/// synced with.
/// </summary>
public class ParkedIssueTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);

    private static readonly ProjectMapping Mapping = new()
    {
        Id = "proj",
        JiraProject = "PROJ",
        AdoProject = "Project",
        AreaPath = "Project",
        StatusMap = new Dictionary<string, string> { ["To Do"] = "New", ["In Progress"] = "Active" },
        IgnoreJiraStates = ["On Hold"],
    };

    private static SyncEvent Jira(string title, string status, int minute) =>
        new(Side.Jira, false, T0.AddMinutes(minute), title, "Text", status, null);

    private static SyncEvent Ado(string title, string state, int minute) =>
        new(Side.Ado, false, T0.AddMinutes(minute), title, "Text", state, null);

    private static SyncState Saved(SyncDecision.Apply apply, int minute, Side writer) =>
        new SyncState("PROJ-1", "42", apply.Hash, T0.AddMinutes(minute), writer)
        {
            FieldHashes = apply.FieldHashes,
            LastJiraStatus = apply.LastJiraStatus,
        };

    private static SyncDecision.Apply Parked() =>
        Assert.IsType<SyncDecision.Apply>(SyncEngine.Decide(Jira("Title", "On Hold", 1), null, Mapping));

    [Fact]
    public void ASyncFromAParkedIssueRemembersItsStatus()
    {
        Assert.Equal("On Hold", Parked().LastJiraStatus);
    }

    [Fact]
    public void AnAdoTitleChangeWhileParkedDoesNotMoveTheIssue()
    {
        var decision = SyncEngine.Decide(Ado("Renamed in ADO", "Active", 2), Saved(Parked(), 1, Side.Jira), Mapping);

        var apply = Assert.IsType<SyncDecision.Apply>(decision);
        Assert.Equal("Renamed in ADO", apply.Item.Title);
        Assert.Null(apply.Item.JiraStatus);
        Assert.Equal("On Hold", apply.LastJiraStatus);
    }

    [Fact]
    public void AnAdoStateChangeWhileParkedIsNoChange()
    {
        var decision = SyncEngine.Decide(Ado("Title", "New", 2), Saved(Parked(), 1, Side.Jira), Mapping);

        Assert.Equal(new SyncDecision.Skip(SkipReason.NoChange) { SeenAt = T0.AddMinutes(2) }, decision);
    }

    [Fact]
    public void TheEchoOfAWriteToAParkedIssueIsNoChange()
    {
        // The identity check is assumed to miss: the hash check alone stops the echo (DESIGN.md, section 6).
        var write = Assert.IsType<SyncDecision.Apply>(
            SyncEngine.Decide(Ado("Renamed in ADO", "Active", 2), Saved(Parked(), 1, Side.Jira), Mapping));

        var echo = SyncEngine.Decide(Jira("Renamed in ADO", "On Hold", 3), Saved(write, 2, Side.Ado), Mapping);

        Assert.Equal(new SyncDecision.Skip(SkipReason.NoChange) { SeenAt = T0.AddMinutes(3) }, echo);
    }

    [Fact]
    public void AnIssueThatIsNotParkedTakesTheAdoState()
    {
        var active = Assert.IsType<SyncDecision.Apply>(SyncEngine.Decide(Jira("Title", "In Progress", 1), null, Mapping));

        var decision = SyncEngine.Decide(Ado("Renamed in ADO", "New", 2), Saved(active, 1, Side.Jira), Mapping);

        var apply = Assert.IsType<SyncDecision.Apply>(decision);
        Assert.Equal("To Do", apply.Item.JiraStatus);
        Assert.Equal("To Do", apply.LastJiraStatus);
    }

    [Fact]
    public async Task TheProcessorSavesTheLastJiraStatus()
    {
        var store = new InMemorySyncStateStore();
        store.Seed("proj", new SyncState("PROJ-1", "42", "hash-before", T0, Side.Ado));
        var processor = new SyncProcessor(new FakeJiraClient(), new FakeAdoClient(), store, TimeProvider.System);

        await processor.ProcessAsync(new SourceChange(Side.Jira, "PROJ-1", Jira("Title", "On Hold", 1)), Mapping, CancellationToken.None);

        Assert.Equal("On Hold", store.Get("proj", "PROJ-1")!.LastJiraStatus);
    }
}
