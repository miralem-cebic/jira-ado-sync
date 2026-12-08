using System.Text.Json.Nodes;

namespace JiraAdoSync.Core.Ado;

/// <summary>Work item queries (WIQL) for the Azure DevOps REST API. Pure functions, no HTTP.</summary>
public static class AdoWiql
{
    /// <summary>
    /// Body for POST https://dev.azure.com/{org}/{project}/_apis/wit/wiql?api-version=7.1 that finds the work items with
    /// the tag of <paramref name="jiraKey"/> in the project, lowest id first (ADR 0013). The key comes from a webhook
    /// body, so it is written as a WIQL string literal with its quotes doubled.
    /// </summary>
    /// <param name="jiraKey">The Jira issue key.</param>
    public static string FindCreated(string jiraKey)
    {
        var tag = AdoTags.ForJiraIssue(jiraKey).Replace("'", "''", StringComparison.Ordinal);
        var query = "SELECT [System.Id] FROM WorkItems WHERE [System.TeamProject] = @project "
            + $"AND [System.Tags] CONTAINS '{tag}' ORDER BY [System.Id]";

        return new JsonObject { ["query"] = JsonValue.Create(query) }.ToJsonString();
    }
}
