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

    /// <summary>
    /// True when <paramref name="tags"/>, the value of System.Tags ("a; b; c"), carries exactly <paramref name="tag"/>.
    /// Azure DevOps compares tags without regard to case (#37).
    /// </summary>
    /// <param name="tags">The tags of a work item, separated by semicolons, or null.</param>
    /// <param name="tag">The tag to look for.</param>
    public static bool Contains(string? tags, string tag) =>
        tags is not null
        && tags.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Any(candidate => string.Equals(candidate, tag, StringComparison.OrdinalIgnoreCase));
}
