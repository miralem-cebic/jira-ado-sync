using System.Text;
using JiraAdoSync.Core.Config;
using JiraAdoSync.Core.Delivery;
using JiraAdoSync.Core.Jira;
using JiraAdoSync.Core.Model;
using JiraAdoSync.Core.Sync;

namespace JiraAdoSync.Core.Tests;

/// <summary>
/// A Jira issue moved to another project gets a new key (#42). Within the same ADO project its pair moves with it, so no
/// second work item is created. Into another ADO project the old pair is released, so that two work items never write to
/// one issue, and a labelled issue gets its work item in the new project.
/// </summary>
public class MovedIssueTests
{
    private static string MovedDelivery(string newKey, string oldKey) => $$"""
    {
      "webhookEvent": "jira:issue_updated",
      "timestamp": 1767261600000,
      "user": { "accountId": "someone" },
      "changelog": { "id": "1", "items": [
        { "field": "Key", "fieldtype": "jira", "fromString": "{{oldKey}}", "toString": "{{newKey}}" },
        { "field": "project", "fieldtype": "jira", "fromString": "Old", "toString": "New" } ] },
      "issue": { "key": "{{newKey}}", "fields": {
        "summary": "Moved issue", "status": { "name": "In Progress" }, "project": { "key": "{{newKey.Split('-')[0]}}" },
        "issuetype": { "name": "Story" }, "labels": [ "sync-ado" ] } }
    }
    """;

    private static ProjectMapping Mapping(string jiraProject, string adoProject) => new()
    {
        Id = jiraProject,
        JiraProject = jiraProject,
        AdoProject = adoProject,
        AreaPath = adoProject,
        StatusMap = new Dictionary<string, string> { ["In Progress"] = "Active" },
        CreateInAdo = new AdoCreation("sync-ado", new Dictionary<string, string> { ["Story"] = "User Story" }),
    };

    private static (DeliveryProcessor Processor, DeliveryMessage Message, FakeAdoClient Ado, InMemorySyncStateStore Store) Create(
        string newAdoProject)
    {
        var raw = new InMemoryRawDeliveryStore();
        var bytes = Encoding.UTF8.GetBytes(MovedDelivery("BETA-12", "ALPHA-5"));
        var message = new DeliveryMessage(Side.Jira, DeliveryKey.For(Side.Jira, bytes));
        raw.Seed(message.BlobName, bytes);

        var store = new InMemorySyncStateStore();
        store.Seed("ALPHA", new SyncState("ALPHA-5", "42", "hash-before", DateTimeOffset.UnixEpoch, Side.Jira));
        var ado = new FakeAdoClient { NextId = "101" };
        var sync = new SyncProcessor(new FakeJiraClient(), ado, store, TimeProvider.System);
        var processor = new DeliveryProcessor(
            raw,
            sync,
            new SyncIdentities("svc", "svc-ado"),
            [Mapping("ALPHA", "Shared"), Mapping("BETA", newAdoProject)],
            new FakeDeliveryParking());
        return (processor, message, ado, store);
    }

    [Fact]
    public void TheParserReadsTheOldKeyOfAMovedIssue()
    {
        var change = JiraWebhookParser.Parse(MovedDelivery("BETA-12", "ALPHA-5"), "svc");

        Assert.Equal("BETA-12", change!.IssueKey);
        Assert.Equal("ALPHA-5", change.Event.MovedFromKey);
    }

    [Fact]
    public void AnIssueThatWasNotMovedHasNoOldKey()
    {
        var json = MovedDelivery("BETA-12", "ALPHA-5").Replace("\"field\": \"Key\"", "\"field\": \"summary\"", StringComparison.Ordinal);

        Assert.Null(JiraWebhookParser.Parse(json, "svc")!.Event.MovedFromKey);
    }

    [Fact]
    public async Task WithinTheSameAdoProjectThePairMovesWithTheIssue()
    {
        var (processor, message, ado, store) = Create(newAdoProject: "Shared");

        await processor.ProcessAsync(message, CancellationToken.None);

        Assert.Empty(ado.Created);
        Assert.Equal("42", Assert.Single(ado.Applied).WorkItemId);
        Assert.Null(store.Get("ALPHA", "ALPHA-5"));
        Assert.Equal("42", store.Get("BETA", "BETA-12")!.AdoWorkItemId);
    }

    [Fact]
    public async Task IntoAnotherAdoProjectTheOldPairIsReleasedAndANewWorkItemCreated()
    {
        var (processor, message, ado, store) = Create(newAdoProject: "Other");

        await processor.ProcessAsync(message, CancellationToken.None);

        Assert.Null(store.Get("ALPHA", "ALPHA-5"));
        Assert.Equal("User Story", Assert.Single(ado.Created).WorkItemType);
        Assert.Equal("101", store.Get("BETA", "BETA-12")!.AdoWorkItemId);
    }
}
