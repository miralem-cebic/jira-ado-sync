using System.Text.Json.Nodes;
using JiraAdoSync.Core.Config;
using JiraAdoSync.Core.Model;

namespace JiraAdoSync.Core.Ado;

/// <summary>Builds JSON Patch bodies for the Azure DevOps Work Items REST API. Pure function, no HTTP.</summary>
public static class AdoPatchBuilder
{
    /// <summary>
    /// Body for PATCH https://dev.azure.com/{org}/{project}/_apis/wit/workitems/{id}?api-version=7.1
    /// The leading "test" on /rev makes the request fail if the item changed after the revision we read,
    /// so the caller can re-read and retry instead of overwriting a newer change.
    /// </summary>
    /// <param name="expectedRev">The revision the item had when it was read.</param>
    /// <param name="item">The field values to write. Null fields are left unchanged.</param>
    /// <param name="mapping">The mapping that translates the Jira status into the ADO state.</param>
    /// <exception cref="InvalidOperationException">The Jira status of <paramref name="item"/> has no mapped ADO state.</exception>
    public static string Build(int expectedRev, CanonicalItem item, ProjectMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(mapping);

        var operations = new JsonArray
        {
            Operation("test", "/rev", JsonValue.Create(expectedRev)),
        };

        if (item.Title is not null)
        {
            operations.Add(Operation("add", "/fields/System.Title", JsonValue.Create(item.Title)));
        }

        if (item.Description is not null)
        {
            operations.Add(Operation(
                "add",
                "/fields/System.Description",
                JsonValue.Create(AdoHtml.FromPlainText(item.Description))));
        }

        if (item.JiraStatus is not null)
        {
            var state = mapping.ToAdoState(item.JiraStatus)
                ?? throw new InvalidOperationException(
                    $"No ADO state is mapped for Jira status '{item.JiraStatus}'. The engine should have skipped this change.");

            operations.Add(Operation("add", "/fields/System.State", JsonValue.Create(state)));
        }

        return operations.ToJsonString();
    }

    /// <summary>
    /// Body for POST https://dev.azure.com/{org}/{project}/_apis/wit/workitems/${type}?api-version=7.1 (ADR 0013): the
    /// fields of <paramref name="item"/>, the area path of <paramref name="mapping"/>, the tag that finds the work item
    /// again (<see cref="AdoTags.ForJiraIssue"/>) and a hyperlink to the Jira issue. A new item needs a title, so the
    /// issue key stands in when the title is not synced. Without a status the process gives the item its default state.
    /// </summary>
    /// <param name="item">The field values of the new work item.</param>
    /// <param name="mapping">The mapping with the area path and the status map.</param>
    /// <param name="jiraKey">The Jira issue key the work item belongs to.</param>
    /// <param name="jiraIssueUrl">The browser address of the Jira issue.</param>
    /// <exception cref="InvalidOperationException">The Jira status of <paramref name="item"/> has no mapped ADO state.</exception>
    public static string BuildCreate(CanonicalItem item, ProjectMapping mapping, string jiraKey, Uri jiraIssueUrl)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentException.ThrowIfNullOrEmpty(jiraKey);
        ArgumentNullException.ThrowIfNull(jiraIssueUrl);

        var operations = new JsonArray
        {
            Operation("add", "/fields/System.Title", JsonValue.Create(item.Title ?? jiraKey)),
            Operation("add", "/fields/System.AreaPath", JsonValue.Create(mapping.AreaPath)),
            Operation("add", "/fields/System.Tags", JsonValue.Create(AdoTags.ForJiraIssue(jiraKey))),
        };

        if (item.Description is not null)
        {
            operations.Add(Operation(
                "add",
                "/fields/System.Description",
                JsonValue.Create(AdoHtml.FromPlainText(item.Description))));
        }

        if (item.JiraStatus is not null)
        {
            var state = mapping.ToAdoState(item.JiraStatus)
                ?? throw new InvalidOperationException(
                    $"No ADO state is mapped for Jira status '{item.JiraStatus}'. The engine should have skipped this change.");

            operations.Add(Operation("add", "/fields/System.State", JsonValue.Create(state)));
        }

        operations.Add(Operation("add", "/relations/-", new JsonObject
        {
            ["rel"] = JsonValue.Create("Hyperlink"),
            ["url"] = JsonValue.Create(jiraIssueUrl.AbsoluteUri),
            ["attributes"] = new JsonObject { ["comment"] = JsonValue.Create("Jira issue " + jiraKey) },
        }));

        return operations.ToJsonString();
    }

    private static JsonObject Operation(string op, string path, JsonNode? value) => new()
    {
        ["op"] = JsonValue.Create(op),
        ["path"] = JsonValue.Create(path),
        ["value"] = value,
    };
}
