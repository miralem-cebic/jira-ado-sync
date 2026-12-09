using JiraAdoSync.Core.Jira;
using JiraAdoSync.Core.Model;

namespace JiraAdoSync.Core.Tests;

/// <summary>
/// An older event does not overwrite a field that someone changed on the target after it (#27). The history of the
/// target says which synced fields were changed later, and by whom; the sync's own changes and unsynced fields do not count.
/// </summary>
public class TargetFreshnessTests
{
    private static readonly DateTimeOffset EventTime = new(2026, 1, 1, 10, 5, 0, TimeSpan.Zero);

    private const string JiraIssue = """
    {
      "fields": { "status": { "name": "In Progress" } },
      "changelog": {
        "histories": [
          { "author": { "accountId": "someone" }, "created": "2026-01-01T10:10:00.000+0000", "items": [ { "field": "summary", "fieldId": "summary" } ] },
          { "author": { "accountId": "svc" }, "created": "2026-01-01T10:20:00.000+0000", "items": [ { "field": "description", "fieldId": "description" } ] },
          { "author": { "accountId": "someone" }, "created": "2026-01-01T09:00:00.000+0000", "items": [ { "field": "status", "fieldId": "status" } ] },
          { "author": { "accountId": "someone" }, "created": "2026-01-01T10:30:00.000+0000", "items": [ { "field": "priority", "fieldId": "priority" } ] }
        ]
      }
    }
    """;

    private const string AdoUpdates = """
    {
      "count": 4,
      "value": [
        { "rev": 3, "revisedBy": { "uniqueName": "someone@example.test" }, "revisedDate": "2026-01-01T10:10:00Z",
          "fields": { "System.State": { "oldValue": "New", "newValue": "Active" }, "System.ChangedDate": { "newValue": "2026-01-01T09:00:00Z" } } },
        { "rev": 4, "revisedBy": { "id": "1", "name": "sync-function <svc-ado>" }, "revisedDate": "2026-01-01T10:20:00Z",
          "fields": { "System.Description": { "newValue": "x" }, "System.ChangedDate": { "newValue": "2026-01-01T10:20:00Z" } } },
        { "rev": 5, "revisedBy": { "uniqueName": "someone@example.test" }, "revisedDate": "9999-01-01T00:00:00Z",
          "fields": { "System.Title": { "oldValue": "a", "newValue": "b" }, "System.ChangedDate": { "newValue": "2026-01-01T10:10:00Z" } } },
        { "rev": 6, "revisedBy": { "uniqueName": "someone@example.test" }, "revisedDate": "9999-01-01T00:00:00Z",
          "fields": { "Microsoft.VSTS.Common.Priority": { "newValue": 1 }, "System.ChangedDate": { "newValue": "2026-01-01T10:30:00Z" } } }
      ]
    }
    """;

    [Fact]
    public void JiraFieldsChangedLaterBySomeoneElseAreFound()
    {
        Assert.Equal(SyncedFields.Title, JiraChangelog.FieldsChangedAfter(JiraIssue, EventTime, "svc"));
    }

    [Fact]
    public void JiraChangesOfTheServiceAccountDoNotCount()
    {
        Assert.Equal(SyncedFields.Title | SyncedFields.Description, JiraChangelog.FieldsChangedAfter(JiraIssue, EventTime, "nobody"));
    }

    [Fact]
    public void AdoFieldsChangedLaterBySomeoneElseAreFound()
    {
        Assert.Equal(SyncedFields.Title, Ado.AdoUpdates.FieldsChangedAfter(AdoUpdates, EventTime, "svc-ado"));
    }

    [Fact]
    public void AdoChangesOfTheServiceIdentityDoNotCount()
    {
        Assert.Equal(SyncedFields.Title | SyncedFields.Description, Ado.AdoUpdates.FieldsChangedAfter(AdoUpdates, EventTime, "nobody"));
    }

    [Theory]
    [InlineData("{ }")]
    [InlineData("{ \"changelog\": { \"histories\": [ { \"created\": 5, \"items\": \"x\" } ] } }")]
    [InlineData("[ ]")]
    public void AJiraIssueWithoutAUsableHistoryHasNoLaterChanges(string json)
    {
        Assert.Equal(SyncedFields.None, JiraChangelog.FieldsChangedAfter(json, EventTime, "svc"));
    }

    [Theory]
    [InlineData("{ }")]
    [InlineData("{ \"value\": [ { \"fields\": { \"System.Title\": { \"newValue\": \"b\" } } } ] }")]
    public void AdoUpdatesWithoutAChangeTimeHaveNoLaterChanges(string json)
    {
        Assert.Equal(SyncedFields.None, Ado.AdoUpdates.FieldsChangedAfter(json, EventTime, "svc-ado"));
    }

    [Fact]
    public void AnItemWithoutSomeFieldsLeavesThemUnchanged()
    {
        var item = new CanonicalItem("Title", "Text", "Done", null);

        Assert.Equal(new CanonicalItem(null, "Text", null, null), item.Without(SyncedFields.Title | SyncedFields.Status));
        Assert.Equal(item, item.Without(SyncedFields.None));
    }
}
