namespace JiraAdoSync.Core.Model;

/// <summary>
/// A change as received from one side, in that side's own vocabulary.
/// The status is the source-side state name (a Jira status for Jira, an ADO state for ADO).
/// A null title or description is unknown: the payload did not carry it, so it is not written. An empty description
/// is known to be empty and is written as such (#29). A title is never empty on either side, so a blank one is unknown.
/// </summary>
public sealed record SyncEvent(
    Side Source,
    bool ChangedByServiceIdentity,
    DateTimeOffset ChangedAt,
    string? Title,
    string? Description,
    string? Status,
    string? Assignee)
{
    /// <summary>The Jira labels of the issue. Empty for ADO events. They decide whether a work item is created (ADR 0013).</summary>
    public IReadOnlyList<string> Labels { get; init; } = [];

    /// <summary>The Jira issue type name, e.g. <c>Story</c>. Null for ADO events and when the payload has none.</summary>
    public string? IssueType { get; init; }

    /// <summary>The key the Jira issue had before it was moved to another project, or null (#42).</summary>
    public string? MovedFromKey { get; init; }
}
