using System.Diagnostics.CodeAnalysis;
using JiraAdoSync.Core.Config;
using JiraAdoSync.Core.Model;

namespace JiraAdoSync.Core.Sync;

/// <summary>
/// Pure decision logic: given one incoming change and the stored state, decide whether to write.
/// It performs no I/O, so it can be unit-tested without Jira or Azure DevOps.
/// </summary>
public static class SyncEngine
{
    /// <summary>Decides whether <paramref name="evt"/> leads to a write on the other side.</summary>
    /// <param name="evt">The incoming change, in the source side's vocabulary.</param>
    /// <param name="state">Stored state of the linked pair, or null if the item has not been synced yet.</param>
    /// <param name="mapping">The project mapping the item belongs to.</param>
    public static SyncDecision Decide(SyncEvent evt, SyncState? state, ProjectMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(evt);
        ArgumentNullException.ThrowIfNull(mapping);

        // 1. Echo suppression: our own writes must not trigger another write.
        if (evt.ChangedByServiceIdentity)
        {
            return new SyncDecision.Skip(SkipReason.EchoSuppressed);
        }

        var features = mapping.Features;

        // 2. Translate the status into the canonical (Jira) vocabulary.
        //    A Jira event in an ignored state drops status from the canonical item, so title,
        //    description and assignee still flow and no ADO state is written (ADR 0012).
        //    While the pair's Jira issue is parked in such a state, an ADO event carries no status either, so an ADO edit
        //    of title or description does not move the issue out of the parked state (#36).
        var parked = IsParked(evt, state, mapping);
        string? jiraStatus = null;
        if (features.Status && !IsInIgnoredJiraState(evt, mapping) && !parked)
        {
            jiraStatus = evt.Source == Side.Ado
                ? mapping.ToJiraStatus(evt.Status ?? string.Empty)
                : MapJiraStatus(evt.Status, mapping);

            if (jiraStatus is null)
            {
                return new SyncDecision.Skip(SkipReason.UnmappedStatus);
            }
        }

        // 3. Build the canonical item. Disabled fields become null and drop out of the hash.
        var item = new CanonicalItem(
            Title: features.Title ? evt.Title : null,
            Description: features.Description ? evt.Description : null,
            JiraStatus: jiraStatus,
            Assignee: features.Assignee ? evt.Assignee : null);

        var hash = item.Hash();

        // 3a. A Jira issue without a pair that carries the label of the mapping gets its work item (ADR 0013).
        if (state is null && AsksForAWorkItem(evt, mapping, out var creation))
        {
            var workItemType = creation.WorkItemTypeFor(evt.IssueType);
            return workItemType is null
                ? new SyncDecision.Skip(SkipReason.UnmappedIssueType)
                : new SyncDecision.Create(item, hash, workItemType) { LastJiraStatus = evt.Status };
        }

        if (state is not null)
        {
            // 4. Hash check: the synced field set has not changed since the last sync.
            //    An event newer than anything its side has shown for the pair says that its side was at the stored state
            //    then. Its time is stored, so that an older event of that side, still in the queue, is stale (#77).
            if (string.Equals(state.LastSyncedHash, hash, StringComparison.Ordinal))
            {
                return IsNewestOfItsSide(evt, state)
                    ? new SyncDecision.Skip(SkipReason.NoChange) { SeenAt = evt.ChangedAt }
                    : new SyncDecision.Skip(SkipReason.NoChange);
            }

            // 4a. A sync from an ignored Jira state stored its hash without a status (ADR 0012). An ADO event that
            //     differs from it only by carrying a status is the echo of that write, or a state change while the
            //     Jira issue is parked. Neither is written, so the echo cannot move the Jira issue out of that state.
            if (evt.Source == Side.Ado
                && item.JiraStatus is not null
                && string.Equals(state.LastSyncedHash, (item with { JiraStatus = null }).Hash(), StringComparison.Ordinal))
            {
                return new SyncDecision.Skip(SkipReason.NoChange);
            }

            // 5. Last write wins: an event older than the last applied change is stale. So is an event older than one of
            //    its own side that matched the stored state: the change it carries was undone on its side (#77). The other
            //    side's seen time does not count; it says nothing about this side.
            if (evt.ChangedAt < state.LastChangedAt
                || (state.SeenAt(evt.Source) is { } seen && evt.ChangedAt < seen))
            {
                return new SyncDecision.Skip(SkipReason.StaleEvent);
            }
        }

        // 6. Write only the fields that changed since the last sync, so that an unchanged description keeps its
        //    formatting on the target (#28). The stored state still gets the hashes of the whole item.
        var fieldHashes = item.FieldHashes();
        return new SyncDecision.Apply(ChangedFields(item, fieldHashes, state?.FieldHashes), hash, fieldHashes)
        {
            LastJiraStatus = LastJiraStatusAfter(evt, item, state),
        };
    }

    /// <summary>
    /// True when <paramref name="evt"/> is newer than the last applied change and than every event of its side that
    /// matched the stored state before (#77). A repeat of an event is not newer, so it stores nothing.
    /// </summary>
    private static bool IsNewestOfItsSide(SyncEvent evt, SyncState state) =>
        evt.ChangedAt > state.LastChangedAt
        && (state.SeenAt(evt.Source) is not { } seen || evt.ChangedAt > seen);

    /// <summary>True for an ADO event while the pair's Jira issue sits in an ignored state (#36).</summary>
    private static bool IsParked(SyncEvent evt, SyncState? state, ProjectMapping mapping) =>
        evt.Source == Side.Ado && state?.LastJiraStatus is { } last && mapping.IsIgnoredJiraStatus(last);

    /// <summary>
    /// The Jira status of the pair after the sync: the status of a Jira event, the status written to Jira for an ADO
    /// event, or the one before when an ADO event writes none (#36).
    /// </summary>
    private static string? LastJiraStatusAfter(SyncEvent evt, CanonicalItem item, SyncState? state) =>
        evt.Source == Side.Jira ? evt.Status : item.JiraStatus ?? state?.LastJiraStatus;

    /// <summary>
    /// <paramref name="item"/> with every field that equals the last synced value set to null, which leaves it unchanged
    /// on the target. Without stored field hashes (a pair saved before they existed) every field is written.
    /// </summary>
    private static CanonicalItem ChangedFields(CanonicalItem item, FieldHashes current, FieldHashes? stored) =>
        stored is null
            ? item
            : item with
            {
                Title = Same(current.Title, stored.Title) ? null : item.Title,
                Description = Same(current.Description, stored.Description) ? null : item.Description,
                JiraStatus = Same(current.Status, stored.Status) ? null : item.JiraStatus,
            };

    private static bool Same(string current, string stored) => string.Equals(current, stored, StringComparison.Ordinal);

    private static bool AsksForAWorkItem(SyncEvent evt, ProjectMapping mapping, [NotNullWhen(true)] out AdoCreation? creation)
    {
        creation = mapping.CreateInAdo;
        return creation is not null
            && evt.Source == Side.Jira
            && evt.Labels.Contains(creation.JiraLabel, StringComparer.Ordinal);
    }

    private static bool IsInIgnoredJiraState(SyncEvent evt, ProjectMapping mapping) =>
        evt.Source == Side.Jira && evt.Status is not null && mapping.IsIgnoredJiraStatus(evt.Status);

    private static string? MapJiraStatus(string? jiraStatus, ProjectMapping mapping)
    {
        if (jiraStatus is null)
        {
            return null;
        }

        return mapping.StatusMap.ContainsKey(jiraStatus) ? jiraStatus : null;
    }
}
