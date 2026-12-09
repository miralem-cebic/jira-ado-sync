using JiraAdoSync.Core.Model;

namespace JiraAdoSync.Core.Ports;

/// <summary>A stored state together with the ETag of its row, which is passed back when the row is saved.</summary>
/// <param name="State">The stored state of the pair.</param>
/// <param name="ETag">The row's ETag at the time it was read.</param>
public sealed record StoredSyncState(SyncState State, string ETag)
{
    /// <summary>Until when a processor holds the pair to write its target, or null (#26).</summary>
    public DateTimeOffset? LeasedUntil { get; init; }
}

/// <summary>
/// Stores the linked pairs. The host implements it with Azure Table Storage (DESIGN.md, section 4): the partition key
/// is the mapping id and the row key is the Jira issue key.
/// </summary>
public interface ISyncStateStore
{
    /// <summary>Finds the pair for a Jira issue key, or returns null when the issue is not linked.</summary>
    Task<StoredSyncState?> FindByJiraKeyAsync(string mappingId, string jiraKey, CancellationToken cancellationToken);

    /// <summary>Finds the pair for an Azure DevOps work item id, or returns null when the item is not linked.</summary>
    Task<StoredSyncState?> FindByAdoIdAsync(string mappingId, string adoWorkItemId, CancellationToken cancellationToken);

    /// <summary>
    /// Saves <paramref name="state"/>. The save succeeds only when the stored row still has <paramref name="expectedETag"/>,
    /// so that two concurrent events for one pair cannot both win. A null ETag means the row must not exist yet.
    /// Returns false when the row changed first.
    /// </summary>
    Task<bool> TrySaveAsync(string mappingId, SyncState state, string? expectedETag, CancellationToken cancellationToken);

    /// <summary>
    /// Leases the pair until <paramref name="until"/> before its target is written (#26): the row is saved with the state
    /// of <paramref name="stored"/> and the lease, only when it still has the ETag of <paramref name="stored"/>. Returns
    /// the new ETag, or null when the row changed first. A save with that ETag ends the lease. A seen time is stored this
    /// way while a lease is on the row, so that the lease stays (#77).
    /// </summary>
    Task<string?> TryLeaseAsync(string mappingId, StoredSyncState stored, DateTimeOffset until, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes the pair, only when its row still has the ETag of <paramref name="stored"/> (#42). Returns false when the
    /// row changed first.
    /// </summary>
    Task<bool> TryDeleteAsync(string mappingId, StoredSyncState stored, CancellationToken cancellationToken);
}
