using JiraAdoSync.Core.Ado;
using JiraAdoSync.Core.Jira;
using JiraAdoSync.Core.Model;

namespace JiraAdoSync.Core.Tests;

public class WebhookParserTests
{
    private const string JiraUpdated = """
    {
      "webhookEvent": "jira:issue_updated",
      "timestamp": 1767261600000,
      "user": { "accountId": "acc-123", "displayName": "Someone" },
      "issue": {
        "key": "PROJ-7",
        "fields": {
          "summary": "Login bug",
          "description": {
            "type": "doc",
            "version": 1,
            "content": [
              { "type": "paragraph", "content": [ { "type": "text", "text": "Line one" } ] },
              { "type": "paragraph", "content": [ { "type": "text", "text": "Line two" } ] }
            ]
          },
          "status": { "name": "In Progress" },
          "project": { "key": "PROJ" },
          "issuetype": { "name": "Story" },
          "labels": [ "sync-ado", "backend" ]
        }
      }
    }
    """;

    // The full state says "New". The changed field says "Active" and must win.
    private const string AdoUpdated = """
    {
      "eventType": "workitem.updated",
      "resource": {
        "workItemId": 42,
        "rev": 6,
        "revisedBy": { "uniqueName": "someone@example.com" },
        "fields": {
          "System.State": { "oldValue": "New", "newValue": "Active" }
        },
        "revision": {
          "id": 42,
          "rev": 6,
          "fields": {
            "System.TeamProject": "Project",
            "System.Title": "Login bug",
            "System.Description": "<div>Line one</div><div>Line two</div>",
            "System.State": "New",
            "System.ChangedDate": "2026-01-01T10:05:00Z"
          }
        }
      }
    }
    """;

    [Fact]
    public void JiraIssueUpdatedIsParsedIntoASyncEvent()
    {
        var change = JiraWebhookParser.Parse(JiraUpdated, serviceAccountId: "svc-account");

        Assert.NotNull(change);
        Assert.Equal("PROJ", change!.ProjectKey);
        Assert.Equal("PROJ-7", change.IssueKey);
        Assert.Equal(Side.Jira, change.Event.Source);
        Assert.Equal("Login bug", change.Event.Title);
        Assert.Equal("Line one\nLine two", change.Event.Description);
        Assert.Equal("In Progress", change.Event.Status);
        Assert.Equal(new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero), change.Event.ChangedAt);
        Assert.False(change.Event.ChangedByServiceIdentity);
    }

    [Fact]
    public void JiraChangeByServiceAccountIsFlaggedAsEcho()
    {
        var change = JiraWebhookParser.Parse(JiraUpdated, serviceAccountId: "acc-123");

        Assert.True(change!.Event.ChangedByServiceIdentity);
    }

    [Fact]
    public void JiraLabelsAndIssueTypeAreParsed()
    {
        var change = JiraWebhookParser.Parse(JiraUpdated, serviceAccountId: "svc-account");

        Assert.Equal(["sync-ado", "backend"], change!.Event.Labels);
        Assert.Equal("Story", change.Event.IssueType);
    }

    [Fact]
    public void JiraIssueWithoutLabelsAndIssueTypeHasNone()
    {
        var json = JiraUpdated
            .Replace("\"issuetype\": { \"name\": \"Story\" }", "\"priority\": { \"name\": \"High\" }", StringComparison.Ordinal)
            .Replace("\"labels\": [ \"sync-ado\", \"backend\" ]", "\"customfield_1\": null", StringComparison.Ordinal);

        var change = JiraWebhookParser.Parse(json, "svc-account");

        Assert.NotNull(change);
        Assert.Empty(change!.Event.Labels);
        Assert.Null(change.Event.IssueType);
    }

    [Theory]
    [InlineData("\"labels\": \"sync-ado\"", "\"issuetype\": \"Story\"")]
    [InlineData("\"labels\": [ \"sync-ado\", 3, null, { } ]", "\"issuetype\": { \"name\": 7 }")]
    public void MalformedLabelsAndIssueTypeAreIgnored(string labels, string issueType)
    {
        var json = JiraUpdated
            .Replace("\"labels\": [ \"sync-ado\", \"backend\" ]", labels, StringComparison.Ordinal)
            .Replace("\"issuetype\": { \"name\": \"Story\" }", issueType, StringComparison.Ordinal);

        var change = JiraWebhookParser.Parse(json, "svc-account");

        Assert.NotNull(change);
        Assert.All(change!.Event.Labels, label => Assert.Equal("sync-ado", label));
        Assert.Null(change.Event.IssueType);
    }

    [Fact]
    public void UnsupportedJiraEventReturnsNull()
    {
        var json = JiraUpdated.Replace("jira:issue_updated", "jira:issue_deleted", StringComparison.Ordinal);

        Assert.Null(JiraWebhookParser.Parse(json, "svc-account"));
    }

    [Fact]
    public void AdoUpdateTakesChangedFieldValuesOverTheFullState()
    {
        var change = AdoWebhookParser.Parse(AdoUpdated, serviceIdentityUniqueName: "svc-ado");

        Assert.NotNull(change);
        Assert.Equal("Project", change!.ProjectName);
        Assert.Equal("42", change.WorkItemId);
        Assert.Equal(6, change.Rev);
        Assert.Equal("Active", change.Event.Status);
        Assert.Equal("Login bug", change.Event.Title);
        Assert.Equal("Line one\nLine two", change.Event.Description);
        Assert.False(change.Event.ChangedByServiceIdentity);
    }

    private const string ServiceGuid = "0a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d";

    private const string RevisedByUniqueName = "\"revisedBy\": { \"uniqueName\": \"someone@example.com\" }";

    private static string WithRevisedBy(string revisedBy) =>
        AdoUpdated.Replace(RevisedByUniqueName, revisedBy, StringComparison.Ordinal);

    [Fact]
    public void AdoEchoIsRecognisedFromTheNameWhenRevisedByHasNoUniqueName()
    {
        // Real service hook deliveries carry revisedBy with id, name and url only. The name is "Display name <unique name>".
        var json = WithRevisedBy(
            "\"revisedBy\": { \"id\": \"11111111-2222-3333-4444-555555555555\", \"name\": \"sync-function <" + ServiceGuid + ">\", " +
            "\"url\": \"https://ado.example.test/_apis/Identities/11111111-2222-3333-4444-555555555555\" }");

        var change = AdoWebhookParser.Parse(json, serviceIdentityUniqueName: ServiceGuid);

        Assert.True(change!.Event.ChangedByServiceIdentity);
    }

    [Fact]
    public void UniqueNameInTheNameIsComparedIgnoringCase()
    {
        var json = WithRevisedBy("\"revisedBy\": { \"name\": \"sync-function <" + ServiceGuid + ">\" }");

        var change = AdoWebhookParser.Parse(json, serviceIdentityUniqueName: ServiceGuid.ToUpperInvariant());

        Assert.True(change!.Event.ChangedByServiceIdentity);
    }

    [Fact]
    public void AdoChangeByAPersonIsNotAnEcho()
    {
        var json = WithRevisedBy("\"revisedBy\": { \"name\": \"Some Person <someone@example.test>\" }");

        var change = AdoWebhookParser.Parse(json, serviceIdentityUniqueName: ServiceGuid);

        Assert.False(change!.Event.ChangedByServiceIdentity);
    }

    [Fact]
    public void DisplayNameAloneIsNotAnIdentity()
    {
        // Display names are not unique: only the part in angle brackets identifies the sync.
        var json = WithRevisedBy("\"revisedBy\": { \"name\": \"sync-function\" }");

        var change = AdoWebhookParser.Parse(json, serviceIdentityUniqueName: "sync-function");

        Assert.False(change!.Event.ChangedByServiceIdentity);
    }

    [Theory]
    [InlineData("\"System.ChangedBy\": \"sync-function <" + ServiceGuid + ">\",")]
    [InlineData("\"System.ChangedBy\": { \"displayName\": \"sync-function\", \"uniqueName\": \"" + ServiceGuid + "\" },")]
    public void AdoEchoFallsBackToChangedByWithoutRevisedBy(string changedBy)
    {
        var json = WithRevisedBy("\"revisedBy\": null")
            .Replace("\"System.TeamProject\": \"Project\",", changedBy + " \"System.TeamProject\": \"Project\",", StringComparison.Ordinal);

        var change = AdoWebhookParser.Parse(json, serviceIdentityUniqueName: ServiceGuid);

        Assert.True(change!.Event.ChangedByServiceIdentity);
    }

    [Fact]
    public void AdoChangeByServiceIdentityIsFlaggedAsEcho()
    {
        var json = AdoUpdated.Replace("someone@example.com", "svc-ado", StringComparison.Ordinal);

        var change = AdoWebhookParser.Parse(json, serviceIdentityUniqueName: "svc-ado");

        Assert.True(change!.Event.ChangedByServiceIdentity);
    }

    [Fact]
    public void UnsupportedAdoEventReturnsNull()
    {
        var json = AdoUpdated.Replace("workitem.updated", "workitem.deleted", StringComparison.Ordinal);

        Assert.Null(AdoWebhookParser.Parse(json, "svc-ado"));
    }

    [Fact]
    public void AdfAndHtmlPlainTextAreConvertedConsistently()
    {
        var adf = JiraUpdated;
        var jira = JiraWebhookParser.Parse(adf, "svc-account");
        var ado = AdoWebhookParser.Parse(AdoUpdated, "svc-ado");

        Assert.Equal(jira!.Event.Description, ado!.Event.Description);
    }
}
