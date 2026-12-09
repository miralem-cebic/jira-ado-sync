using JiraAdoSync.Core.Ado;

namespace JiraAdoSync.Core.Tests;

/// <summary>
/// In "Work item created", resource is the work item itself: resource.fields holds the plain values of the whole item,
/// not changes with oldValue and newValue (#35). It was dropped as an unsupported event.
/// </summary>
public class AdoCreatedEventTests
{
    private static string Created(string changedBy) => $$"""
    {
      "eventType": "workitem.created",
      "resource": {
        "id": 77,
        "rev": 1,
        "fields": {
          "System.TeamProject": "Project",
          "System.Title": "New in ADO",
          "System.State": "New",
          "System.ChangedDate": "2026-01-01T10:05:00Z",
          "System.ChangedBy": {{changedBy}}
        },
        "url": "https://dev.azure.com/org/_apis/wit/workItems/77"
      }
    }
    """;

    [Fact]
    public void ACreatedWorkItemIsParsedFromItsPlainFields()
    {
        var change = AdoWebhookParser.Parse(Created("{ \"displayName\": \"Someone\", \"uniqueName\": \"someone@example.test\" }"), "svc-ado");

        Assert.NotNull(change);
        Assert.Equal("Project", change!.ProjectName);
        Assert.Equal("77", change.WorkItemId);
        Assert.Equal(1, change.Rev);
        Assert.Equal("New in ADO", change.Event.Title);
        Assert.Equal("New", change.Event.Status);
        Assert.Equal(string.Empty, change.Event.Description);
        Assert.False(change.Event.ChangedByServiceIdentity);
    }

    [Fact]
    public void AWorkItemTheSyncCreatedIsItsOwnEcho()
    {
        var change = AdoWebhookParser.Parse(Created("\"sync-function <svc-ado>\""), "svc-ado");

        Assert.True(change!.Event.ChangedByServiceIdentity);
    }
}
