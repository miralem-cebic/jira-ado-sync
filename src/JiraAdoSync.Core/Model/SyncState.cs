namespace JiraAdoSync.Core.Model;

/// <summary>
/// Persisted state for one linked item pair. The host stores this (e.g. in Azure Table Storage).
/// <see cref="LastWriter"/> is the side whose change was applied last.
/// </summary>
public sealed record SyncState(
    string JiraKey,
    string AdoWorkItemId,
    string LastSyncedHash,
    DateTimeOffset LastChangedAt,
    Side LastWriter)
{
    /// <summary>
    /// The hash of each synced field at the last sync, or null for a pair stored before field hashes existed. Without
    /// them every field is written once (#28).
    /// </summary>
    public FieldHashes? FieldHashes { get; init; }

    /// <summary>The Jira status the pair was last synced with, or null for a pair stored before it was kept (#36).</summary>
    public string? LastJiraStatus { get; init; }

    /// <summary>
    /// The time of the newest Jira event that matched the stored state and was newer than <see cref="LastChangedAt"/>, or
    /// null (#77). The issue was at the stored state then, so an older Jira event is stale.
    /// </summary>
    public DateTimeOffset? JiraSeenAt { get; init; }

    /// <summary>The same as <see cref="JiraSeenAt"/> for Azure DevOps events (#77).</summary>
    public DateTimeOffset? AdoSeenAt { get; init; }

    /// <summary>The seen time of <paramref name="side"/>: <see cref="JiraSeenAt"/> or <see cref="AdoSeenAt"/>.</summary>
    public DateTimeOffset? SeenAt(Side side) => side == Side.Jira ? JiraSeenAt : AdoSeenAt;

    /// <summary>This state with <paramref name="at"/> as the seen time of <paramref name="side"/>.</summary>
    public SyncState WithSeenAt(Side side, DateTimeOffset at) =>
        side == Side.Jira ? this with { JiraSeenAt = at } : this with { AdoSeenAt = at };
}
