using JiraAdoSync.Core.Config;
using JiraAdoSync.Core.Model;
using JiraAdoSync.Core.Sync;

namespace JiraAdoSync.Core.Tests;

/// <summary>
/// Only the fields that changed since the last sync are written, so that a title change does not overwrite the formatted
/// description on the other side (#28). Loop prevention is unchanged: the full hash decides, and the echo of a partial
/// write is NoChange.
/// </summary>
public class ChangedFieldsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);

    private static readonly ProjectMapping Mapping = new()
    {
        Id = "proj",
        JiraProject = "PROJ",
        AdoProject = "Project",
        AreaPath = "Project",
        StatusMap = new Dictionary<string, string> { ["In Progress"] = "Active", ["Done"] = "Closed" },
    };

    private static readonly CanonicalItem Synced = new("Hello", "Formatted text", "In Progress", null);

    private static SyncState State(bool withFieldHashes = true) =>
        new SyncState("PROJ-1", "42", Synced.Hash(), T0, Side.Jira) with
        {
            FieldHashes = withFieldHashes ? Synced.FieldHashes() : null,
        };

    private static SyncEvent Ado(string title = "Hello", string description = "Formatted text", string state = "Active") =>
        new(Side.Ado, false, T0.AddMinutes(1), title, description, state, null);

    private static SyncEvent Jira(string title = "Hello", string description = "Formatted text", string status = "In Progress") =>
        new(Side.Jira, false, T0.AddMinutes(2), title, description, status, null);

    [Fact]
    public void OnlyTheChangedTitleIsWritten()
    {
        var apply = Assert.IsType<SyncDecision.Apply>(SyncEngine.Decide(Ado(title: "Renamed"), State(), Mapping));

        Assert.Equal(new CanonicalItem("Renamed", null, null, null), apply.Item);
    }

    [Fact]
    public void OnlyTheChangedStatusIsWritten()
    {
        var apply = Assert.IsType<SyncDecision.Apply>(SyncEngine.Decide(Jira(status: "Done"), State(), Mapping));

        Assert.Equal(new CanonicalItem(null, null, "Done", null), apply.Item);
    }

    [Fact]
    public void TheDecisionCarriesTheHashesOfTheWholeItem()
    {
        var apply = Assert.IsType<SyncDecision.Apply>(SyncEngine.Decide(Ado(title: "Renamed"), State(), Mapping));

        var whole = new CanonicalItem("Renamed", "Formatted text", "In Progress", null);
        Assert.Equal(whole.Hash(), apply.Hash);
        Assert.Equal(whole.FieldHashes(), apply.FieldHashes);
    }

    [Fact]
    public void AStateWithoutFieldHashesWritesEveryField()
    {
        var apply = Assert.IsType<SyncDecision.Apply>(
            SyncEngine.Decide(Ado(title: "Renamed"), State(withFieldHashes: false), Mapping));

        Assert.Equal(new CanonicalItem("Renamed", "Formatted text", "In Progress", null), apply.Item);
    }

    [Fact]
    public void TheEchoOfAPartialWriteIsNoChange()
    {
        // The identity check is assumed to miss, so the hash check alone must stop the echo (DESIGN.md, section 6).
        var apply = Assert.IsType<SyncDecision.Apply>(SyncEngine.Decide(Ado(title: "Renamed"), State(), Mapping));
        var saved = new SyncState("PROJ-1", "42", apply.Hash, T0.AddMinutes(1), Side.Ado) { FieldHashes = apply.FieldHashes };

        var echo = SyncEngine.Decide(Jira(title: "Renamed"), saved, Mapping);

        Assert.Equal(new SyncDecision.Skip(SkipReason.NoChange) { SeenAt = T0.AddMinutes(2) }, echo);
    }

    [Fact]
    public async Task TheProcessorWritesTheChangedFieldsAndSavesTheHashesOfTheWholeItem()
    {
        var store = new InMemorySyncStateStore();
        store.Seed(Mapping.Id, State());
        var jira = new FakeJiraClient();
        var processor = new SyncProcessor(jira, new FakeAdoClient(), store, TimeProvider.System);

        await processor.ProcessAsync(new SourceChange(Side.Ado, "42", Ado(title: "Renamed")), Mapping, CancellationToken.None);

        Assert.Equal(new CanonicalItem("Renamed", null, null, null), Assert.Single(jira.Applied).Item);
        var whole = new CanonicalItem("Renamed", "Formatted text", "In Progress", null);
        Assert.Equal(whole.FieldHashes(), store.Get(Mapping.Id, "PROJ-1")!.FieldHashes);
    }

    [Fact]
    public async Task ACreatedPairStoresTheHashesOfItsFields()
    {
        var mapping = new ProjectMapping
        {
            Id = Mapping.Id,
            JiraProject = Mapping.JiraProject,
            AdoProject = Mapping.AdoProject,
            AreaPath = Mapping.AreaPath,
            StatusMap = Mapping.StatusMap,
            CreateInAdo = new AdoCreation("sync-ado", new Dictionary<string, string> { ["Story"] = "User Story" }),
        };
        var store = new InMemorySyncStateStore();
        var processor = new SyncProcessor(new FakeJiraClient(), new FakeAdoClient(), store, TimeProvider.System);
        var labelled = Jira() with { Labels = ["sync-ado"], IssueType = "Story" };

        await processor.ProcessAsync(new SourceChange(Side.Jira, "PROJ-1", labelled), mapping, CancellationToken.None);

        Assert.Equal(Synced.FieldHashes(), store.Get(mapping.Id, "PROJ-1")!.FieldHashes);
    }

    [Fact]
    public void FieldHashesDifferPerField()
    {
        var hashes = Synced.FieldHashes();

        Assert.NotEqual(hashes.Title, hashes.Description);
        Assert.Equal(hashes, (Synced with { Assignee = "alice" }).FieldHashes());
        Assert.NotEqual(hashes.Status, (Synced with { JiraStatus = "Done" }).FieldHashes().Status);
    }
}
