using System.Text.Json;
using JiraAdoSync.Core.Ado;
using JiraAdoSync.Core.Config;
using JiraAdoSync.Core.Jira;
using JiraAdoSync.Core.Model;

namespace JiraAdoSync.Core.Tests;

/// <summary>
/// Payload shapes the parsers must survive (#32), missing titles (#40) and cleared descriptions (#29). Webhook bodies are
/// untrusted: a parser returns null for what it does not understand and never throws for a body that is JSON.
/// </summary>
public class ParserRobustnessTests
{
    private const string JiraTemplate = """
    {
      "webhookEvent": "jira:issue_updated",
      "timestamp": {{timestamp}},
      "user": { "accountId": "acc-123" },
      "issue": {
        "key": "PROJ-7",
        "fields": {
          {{summary}}
          {{description}}
          "status": { "name": "In Progress" },
          "project": { "key": "PROJ" }
        }
      }
    }
    """;

    private const string AdoTemplate = """
    {
      "eventType": "workitem.updated",
      "resource": {
        "workItemId": 42,
        "rev": {{rev}},
        "revisedBy": { "name": "Someone <someone@example.com>" },
        "fields": {
          {{changed}}
          "System.State": { "oldValue": "New", "newValue": "Active" }
        },
        "revision": {
          "rev": {{rev}},
          "fields": {
            "System.TeamProject": "Project",
            {{title}}
            {{description}}
            "System.State": "Active",
            "System.ChangedDate": "2026-01-01T10:05:00Z"
          }
        }
      }
    }
    """;

    private static readonly ProjectMapping Mapping = new()
    {
        Id = "PROJ",
        JiraProject = "PROJ",
        AdoProject = "Project",
        AreaPath = "Project",
        StatusMap = new Dictionary<string, string> { ["In Progress"] = "Active" },
    };

    private static string Jira(
        string timestamp = "1767261600000",
        string summary = "\"summary\": \"Login bug\",",
        string description = "\"description\": \"Plain text\",") =>
        JiraTemplate
            .Replace("{{timestamp}}", timestamp, StringComparison.Ordinal)
            .Replace("{{summary}}", summary, StringComparison.Ordinal)
            .Replace("{{description}}", description, StringComparison.Ordinal);

    private static string Ado(
        string rev = "6",
        string title = "\"System.Title\": \"Login bug\",",
        string description = "\"System.Description\": \"<div>Text</div>\",",
        string changed = "") =>
        AdoTemplate
            .Replace("{{rev}}", rev, StringComparison.Ordinal)
            .Replace("{{title}}", title, StringComparison.Ordinal)
            .Replace("{{description}}", description, StringComparison.Ordinal)
            .Replace("{{changed}}", changed, StringComparison.Ordinal);

    [Theory]
    [InlineData("\"1767261600000\"")]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("{ }")]
    [InlineData("253402300800000")]
    [InlineData("-62135596800001")]
    public void JiraTimestampThatIsNotAUsableNumberGivesNull(string timestamp)
    {
        Assert.Null(JiraWebhookParser.Parse(Jira(timestamp: timestamp), "svc"));
    }

    [Theory]
    [InlineData("\"8\"")]
    [InlineData("null")]
    [InlineData("[ 6 ]")]
    public void AdoRevThatIsNotANumberGivesNull(string rev)
    {
        Assert.Null(AdoWebhookParser.Parse(Ado(rev: rev), "svc"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\"summary\": \"\",")]
    [InlineData("\"summary\": \"   \",")]
    [InlineData("\"summary\": 5,")]
    public void JiraIssueWithoutAUsableSummaryHasNoTitle(string summary)
    {
        var change = JiraWebhookParser.Parse(Jira(summary: summary), "svc");

        Assert.NotNull(change);
        Assert.Null(change!.Event.Title);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\"System.Title\": \"\",")]
    [InlineData("\"System.Title\": null,")]
    public void AdoWorkItemWithoutAUsableTitleHasNoTitle(string title)
    {
        var change = AdoWebhookParser.Parse(Ado(title: title), "svc");

        Assert.NotNull(change);
        Assert.Null(change!.Event.Title);
    }

    [Fact]
    public void JiraDescriptionThatIsNullWasCleared()
    {
        var change = JiraWebhookParser.Parse(Jira(description: "\"description\": null,"), "svc");

        Assert.Equal(string.Empty, change!.Event.Description);
    }

    [Fact]
    public void JiraPayloadWithoutDescriptionLeavesItUnknown()
    {
        var change = JiraWebhookParser.Parse(Jira(description: string.Empty), "svc");

        Assert.Null(change!.Event.Description);
    }

    [Fact]
    public void AdoFullStateWithoutDescriptionMeansItIsEmpty()
    {
        // Azure DevOps leaves empty fields out of revision.fields.
        var change = AdoWebhookParser.Parse(Ado(description: string.Empty), "svc");

        Assert.Equal(string.Empty, change!.Event.Description);
    }

    [Fact]
    public void AdoChangedFieldWithoutNewValueWasCleared()
    {
        var change = AdoWebhookParser.Parse(
            Ado(changed: "\"System.Description\": { \"oldValue\": \"<div>Text</div>\" },"),
            "svc");

        Assert.Equal(string.Empty, change!.Event.Description);
    }

    [Fact]
    public void AdoPayloadWithoutTheFullStateLeavesTheDescriptionUnknown()
    {
        const string json = """
        {
          "eventType": "workitem.updated",
          "resource": {
            "workItemId": 42,
            "rev": 6,
            "fields": {
              "System.TeamProject": { "newValue": "Project" },
              "System.ChangedDate": { "oldValue": "2026-01-01T10:00:00Z", "newValue": "2026-01-01T10:05:00Z" },
              "System.State": { "oldValue": "New", "newValue": "Active" }
            }
          }
        }
        """;

        var change = AdoWebhookParser.Parse(json, "svc");

        Assert.NotNull(change);
        Assert.Null(change!.Event.Description);
        Assert.Null(change.Event.Title);
    }

    [Fact]
    public void AnEmptyDescriptionClearsTheJiraField()
    {
        var body = JsonElement.Parse(JiraRequests.BuildIssueUpdate(new CanonicalItem("Title", string.Empty, null, null)));

        Assert.Equal(JsonValueKind.Null, body.GetProperty("fields").GetProperty("description").ValueKind);
    }

    [Fact]
    public void AnEmptyDescriptionClearsTheAdoField()
    {
        var patch = JsonElement.Parse(AdoPatchBuilder.Build(5, new CanonicalItem("Title", string.Empty, null, null), Mapping));

        var description = patch.EnumerateArray().Single(op => op.GetProperty("path").GetString() == "/fields/System.Description");
        Assert.Equal(string.Empty, description.GetProperty("value").GetString());
    }

    [Fact]
    public void AnUnknownTitleIsNotWritten()
    {
        var item = new CanonicalItem(null, "Text", null, null);

        var jira = JsonElement.Parse(JiraRequests.BuildIssueUpdate(item));
        var ado = JsonElement.Parse(AdoPatchBuilder.Build(5, item, Mapping));

        Assert.False(jira.GetProperty("fields").TryGetProperty("summary", out _));
        Assert.DoesNotContain(ado.EnumerateArray(), op => op.GetProperty("path").GetString() == "/fields/System.Title");
    }
}
