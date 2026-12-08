namespace JiraAdoSync.Core.Config;

/// <summary>
/// Creates the Azure DevOps work item for a Jira issue that has no pair yet and carries <see cref="JiraLabel"/>
/// (ADR 0013). The label gates creation only: a linked issue syncs with or without it.
/// </summary>
/// <param name="JiraLabel">The Jira label that asks for a work item, e.g. <c>sync-ado</c>.</param>
/// <param name="WorkItemTypes">Jira issue type name → ADO work item type, e.g. <c>Story</c> → <c>User Story</c>.</param>
public sealed record AdoCreation(string JiraLabel, IReadOnlyDictionary<string, string> WorkItemTypes)
{
    /// <summary>The work item type for a Jira issue type, or null when the issue type is not mapped.</summary>
    public string? WorkItemTypeFor(string? issueType) =>
        issueType is not null && WorkItemTypes.TryGetValue(issueType, out var workItemType) ? workItemType : null;
}
