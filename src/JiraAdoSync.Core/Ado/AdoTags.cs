namespace JiraAdoSync.Core.Ado;

/// <summary>Tags the sync puts on work items (ADR 0013).</summary>
public static class AdoTags
{
    /// <summary>The tag of a work item the sync created for a Jira issue, e.g. <c>jira:PROJ-123</c>.</summary>
    /// <param name="jiraKey">The Jira issue key.</param>
    public static string ForJiraIssue(string jiraKey)
    {
        ArgumentException.ThrowIfNullOrEmpty(jiraKey);
        return "jira:" + jiraKey;
    }
}
