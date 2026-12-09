using System.Text;
using JiraAdoSync.Core.Config;
using JiraAdoSync.Core.Delivery;
using JiraAdoSync.Core.Model;
using JiraAdoSync.Core.Sync;

namespace JiraAdoSync.Core.Tests;

/// <summary>
/// Two Jira projects can map to the same Azure DevOps project (#34). An ADO change goes to the mapping whose pair holds
/// the work item, not to the first mapping of the project.
/// </summary>
public class SharedAdoProjectTests
{
    private const string AdoUpdate =
        "{\"eventType\":\"workitem.updated\",\"resource\":{\"workItemId\":42,\"rev\":8," +
        "\"revisedBy\":{\"uniqueName\":\"someone@example.test\"},\"revision\":{\"fields\":{" +
        "\"System.TeamProject\":\"Shared\",\"System.ChangedDate\":\"2026-01-01T10:05:00Z\"," +
        "\"System.Title\":\"From ADO\",\"System.State\":\"Done\"}}}}";

    private static ProjectMapping Mapping(string jiraProject, string doneStatus) => new()
    {
        Id = jiraProject,
        JiraProject = jiraProject,
        AdoProject = "Shared",
        AreaPath = "Shared\\" + jiraProject,
        StatusMap = new Dictionary<string, string> { [doneStatus] = "Done" },
    };

    private static (DeliveryProcessor Processor, DeliveryMessage Message, FakeJiraClient Jira) Create(string? linkedIn)
    {
        var store = new InMemoryRawDeliveryStore();
        var bytes = Encoding.UTF8.GetBytes(AdoUpdate);
        var message = new DeliveryMessage(Side.Ado, DeliveryKey.For(Side.Ado, bytes));
        store.Seed(message.BlobName, bytes);

        var state = new InMemorySyncStateStore();
        if (linkedIn is not null)
        {
            state.Seed(linkedIn, new SyncState(linkedIn + "-1", "42", "hash-before", DateTimeOffset.UnixEpoch, Side.Jira));
        }

        var jira = new FakeJiraClient();
        var sync = new SyncProcessor(jira, new FakeAdoClient(), state, TimeProvider.System);
        var processor = new DeliveryProcessor(
            store,
            sync,
            new SyncIdentities("svc", "svc-ado"),
            [Mapping("ALPHA", "Closed"), Mapping("BETA", "Erledigt")],
            new FakeDeliveryParking());
        return (processor, message, jira);
    }

    [Fact]
    public async Task AnAdoChangeGoesToTheMappingThatHoldsThePair()
    {
        var (processor, message, jira) = Create(linkedIn: "BETA");

        var outcome = await processor.ProcessAsync(message, CancellationToken.None);

        var processed = Assert.IsType<DeliveryOutcome.Processed>(outcome);
        Assert.IsType<SyncOutcome.Written>(processed.Outcome);
        var write = Assert.Single(jira.Applied);
        Assert.Equal("BETA-1", write.IssueKey);
        Assert.Equal("Erledigt", write.Item.JiraStatus);
    }

    [Fact]
    public async Task AnAdoChangeOfTheFirstMappingStillGoesThere()
    {
        var (processor, message, jira) = Create(linkedIn: "ALPHA");

        await processor.ProcessAsync(message, CancellationToken.None);

        Assert.Equal("Closed", Assert.Single(jira.Applied).Item.JiraStatus);
    }

    [Fact]
    public async Task AWorkItemThatNoMappingHoldsIsNotLinked()
    {
        var (processor, message, jira) = Create(linkedIn: null);

        var outcome = await processor.ProcessAsync(message, CancellationToken.None);

        Assert.Equal(new SyncOutcome.Skipped(SkipReason.NotLinked), Assert.IsType<DeliveryOutcome.Processed>(outcome).Outcome);
        Assert.Empty(jira.Applied);
    }
}
