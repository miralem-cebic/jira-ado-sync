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
}
