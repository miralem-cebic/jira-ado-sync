using JiraAdoSync.Core.Config;
using JiraAdoSync.Core.Model;
using JiraAdoSync.Core.Ports;

namespace JiraAdoSync.Core.Sync;

/// <summary>
/// Runs one change through the engine and, when the engine says so, writes it to the other side and saves the state.
/// It depends only on the ports, so the order of its steps is tested without HTTP or storage.
/// </summary>
/// <remarks>
/// The target is written before the state is saved (DESIGN.md, section 5). A write that throws saves nothing, and the
/// caller retries the change from the old state. A save that loses a race is reported as <see cref="SyncOutcome.Conflict"/>.
/// </remarks>
public sealed class SyncProcessor
{
    private readonly IJiraClient _jira;
    private readonly IAdoClient _ado;
    private readonly ISyncStateStore _store;
    private readonly TimeProvider _time;

    /// <summary>
    /// How long a processor holds a pair while it writes the target (#26). The write ends by <see cref="WriteDeadline"/>,
    /// before the lease runs out (#79); a lease left by a crash blocks at most this long.
    /// </summary>
    public static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How long the write to the target may take (#79, ADR 0020). Four requests to Jira with the retries of ADR 0005 can
    /// take longer than <see cref="LeaseDuration"/>; a write still running at this deadline is cancelled, a minute before
    /// the lease runs out, so that no second processor writes the pair at the same time.
    /// </summary>
    public static readonly TimeSpan WriteDeadline = LeaseDuration - TimeSpan.FromMinutes(1);

    /// <param name="jira">Writes to Jira.</param>
    /// <param name="ado">Writes to Azure DevOps.</param>
    /// <param name="store">Stores the linked pairs.</param>
    /// <param name="time">The clock of the lease on a pair (#26).</param>
    public SyncProcessor(IJiraClient jira, IAdoClient ado, ISyncStateStore store, TimeProvider time)
    {
        _jira = jira ?? throw new ArgumentNullException(nameof(jira));
        _ado = ado ?? throw new ArgumentNullException(nameof(ado));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <summary>
    /// The mapping a change belongs to, among the mappings of its project (#34). Several Jira projects can map to one ADO
    /// project; an ADO change belongs to the mapping whose pair holds the work item. Without such a pair, and for a Jira
    /// change, it is the first one.
    /// </summary>
    /// <param name="change">The change and the id of its item on the source side.</param>
    /// <param name="candidates">The mappings of the change's project, at least one.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    public async Task<ProjectMapping> MappingForAsync(
        SourceChange change,
        IReadOnlyList<ProjectMapping> candidates,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentOutOfRangeException.ThrowIfZero(candidates.Count);

        if (change.Source == Side.Jira || candidates.Count == 1)
        {
            return candidates[0];
        }

        foreach (var mapping in candidates)
        {
            if (await _store.FindByAdoIdAsync(mapping.Id, change.SourceItemId, cancellationToken).ConfigureAwait(false) is not null)
            {
                return mapping;
            }
        }

        return candidates[0];
    }

    /// <summary>
    /// Follows a Jira issue that moved from <paramref name="oldKey"/> in <paramref name="oldMapping"/> to
    /// <paramref name="newKey"/> in <paramref name="newMapping"/> (#42). Within the same ADO project the pair moves with
    /// it, so that no second work item is created. Into another ADO project the old pair is released: Jira still answers
    /// to the old key, and two work items must not write to one issue. A labelled issue then gets its work item in the new
    /// project. Returns false when the old pair changed meanwhile; the caller retries.
    /// </summary>
    /// <param name="oldMapping">The mapping of the project the issue left.</param>
    /// <param name="oldKey">The key the issue had there.</param>
    /// <param name="newMapping">The mapping of the project the issue is in now.</param>
    /// <param name="newKey">The key the issue has now.</param>
    /// <param name="cancellationToken">Cancels the move.</param>
    public async Task<bool> MoveAsync(
        ProjectMapping oldMapping,
        string oldKey,
        ProjectMapping newMapping,
        string newKey,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(oldMapping);
        ArgumentNullException.ThrowIfNull(newMapping);

        var old = await _store.FindByJiraKeyAsync(oldMapping.Id, oldKey, cancellationToken).ConfigureAwait(false);
        if (old is null)
        {
            return true;
        }

        if (string.Equals(oldMapping.AdoProject, newMapping.AdoProject, StringComparison.OrdinalIgnoreCase))
        {
            // A row for the new key may exist from an earlier attempt of this move; then it stays.
            await _store.TrySaveAsync(newMapping.Id, old.State with { JiraKey = newKey }, expectedETag: null, cancellationToken)
                .ConfigureAwait(false);
        }

        return await _store.TryDeleteAsync(oldMapping.Id, old, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Processes one change. Safe to call again for the same change: a repeat is skipped as <see cref="SkipReason.NoChange"/>.</summary>
    /// <param name="change">The change and the id of its item on the source side.</param>
    /// <param name="mapping">The project mapping the item belongs to.</param>
    /// <param name="cancellationToken">Cancels the processing.</param>
    public async Task<SyncOutcome> ProcessAsync(SourceChange change, ProjectMapping mapping, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(mapping);

        var stored = change.Source == Side.Jira
            ? await _store.FindByJiraKeyAsync(mapping.Id, change.SourceItemId, cancellationToken).ConfigureAwait(false)
            : await _store.FindByAdoIdAsync(mapping.Id, change.SourceItemId, cancellationToken).ConfigureAwait(false);

        var decision = SyncEngine.Decide(change.Event, stored?.State, mapping);
        if (decision is SyncDecision.Skip skip)
        {
            return skip.SeenAt is { } seenAt && stored is not null
                ? await SaveSeenAsync(mapping.Id, stored, change.Source, seenAt, cancellationToken).ConfigureAwait(false)
                : new SyncOutcome.Skipped(skip.Reason);
        }

        if (decision is SyncDecision.Create create)
        {
            return await CreateAsync(change, create, mapping, cancellationToken).ConfigureAwait(false);
        }

        if (stored is null)
        {
            // Only a labelled Jira issue gets a pair (ADR 0013). Everything else syncs linked pairs only.
            return new SyncOutcome.Skipped(SkipReason.NotLinked);
        }

        var apply = (SyncDecision.Apply)decision;
        var state = stored.State;

        // Only one processor writes the target of a pair at a time (#26). One that finds a live lease writes nothing and
        // is retried; it then decides again from the state the other one saved. The lease runs out after a crash.
        var now = _time.GetUtcNow();
        if (stored.LeasedUntil > now)
        {
            return new SyncOutcome.Conflict();
        }

        var leaseETag = await _store.TryLeaseAsync(mapping.Id, stored, now + LeaseDuration, cancellationToken).ConfigureAwait(false);
        if (leaseETag is null)
        {
            return new SyncOutcome.Conflict();
        }

        await WriteTargetAsync(change, state, apply.Item, mapping, cancellationToken).ConfigureAwait(false);

        // The seen times stay (#77): a write from one side says nothing about what the other side showed.
        var updated = state with
        {
            LastSyncedHash = apply.Hash,
            LastChangedAt = change.Event.ChangedAt,
            LastWriter = change.Source,
            FieldHashes = apply.FieldHashes,
            LastJiraStatus = apply.LastJiraStatus,
        };

        var saved = await _store.TrySaveAsync(mapping.Id, updated, leaseETag, cancellationToken).ConfigureAwait(false);
        return saved ? new SyncOutcome.Written() : new SyncOutcome.Conflict();
    }

    /// <summary>
    /// Writes <paramref name="item"/> to the other side of the pair, within <see cref="WriteDeadline"/> (#79). A write that
    /// runs into the deadline throws <see cref="TimeoutException"/>, and the queue retries the change once the lease has
    /// run out. A cancellation by the caller stays a cancellation.
    /// </summary>
    private async Task WriteTargetAsync(
        SourceChange change,
        SyncState state,
        CanonicalItem item,
        ProjectMapping mapping,
        CancellationToken cancellationToken)
    {
        using var deadline = new CancellationTokenSource(WriteDeadline, _time);
        using var write = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        try
        {
            if (change.Source == Side.Jira)
            {
                await _ado.ApplyAsync(state.AdoWorkItemId, item, mapping, change.Event.ChangedAt, write.Token)
                    .ConfigureAwait(false);
            }
            else
            {
                await _jira.ApplyAsync(state.JiraKey, item, change.Event.ChangedAt, write.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException cancelled)
            when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                "The write to the target did not finish before its deadline, which ends before the lease on the pair (#79). "
                + "The queue retries it.",
                cancelled);
        }
    }

    /// <summary>
    /// Stores <paramref name="seenAt"/> as the seen time of <paramref name="side"/> for an event that matched the stored
    /// state (#77), so that an older event of that side is stale. Nothing is written to the target. A lease on the pair
    /// stays: a processor that is still writing the target relies on it (ADR 0016), and one left by a failed write must not
    /// hold the time back, or the retry of that older write would go through once the lease runs out.
    /// </summary>
    private async Task<SyncOutcome> SaveSeenAsync(
        string mappingId,
        StoredSyncState stored,
        Side side,
        DateTimeOffset seenAt,
        CancellationToken cancellationToken)
    {
        var seen = stored.State.WithSeenAt(side, seenAt);
        var saved = stored.LeasedUntil is { } lease
            ? await _store.TryLeaseAsync(mappingId, stored with { State = seen }, lease, cancellationToken)
                .ConfigureAwait(false) is not null
            : await _store.TrySaveAsync(mappingId, seen, stored.ETag, cancellationToken).ConfigureAwait(false);

        return saved ? new SyncOutcome.Skipped(SkipReason.NoChange) : new SyncOutcome.Conflict();
    }

    /// <summary>
    /// Creates the work item and the pair (ADR 0013). A work item from an earlier attempt is adopted and brought up to
    /// date. The pair is saved as a new row, which only one writer can do; the loser deletes a work item it created
    /// itself, unless the winner adopted that work item (#78), and reports a conflict, so that the change is retried
    /// against the stored pair.
    /// </summary>
    private async Task<SyncOutcome> CreateAsync(
        SourceChange change,
        SyncDecision.Create create,
        ProjectMapping mapping,
        CancellationToken cancellationToken)
    {
        var jiraKey = change.SourceItemId;
        var adopted = await _ado.FindCreatedAsync(jiraKey, mapping, cancellationToken).ConfigureAwait(false);

        string workItemId;
        if (adopted is null)
        {
            workItemId = await _ado.CreateAsync(jiraKey, create.WorkItemType, create.Item, mapping, cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            workItemId = adopted;
            await _ado.ApplyAsync(workItemId, create.Item, mapping, change.Event.ChangedAt, cancellationToken).ConfigureAwait(false);
        }

        var pair = new SyncState(jiraKey, workItemId, create.Hash, change.Event.ChangedAt, Side.Jira)
        {
            FieldHashes = create.Item.FieldHashes(),
            LastJiraStatus = create.LastJiraStatus,
        };
        if (await _store.TrySaveAsync(mapping.Id, pair, expectedETag: null, cancellationToken).ConfigureAwait(false))
        {
            return new SyncOutcome.Created(workItemId);
        }

        // The winner may have found the work item created here by its tag and adopted it; then its pair holds it, and it
        // stays (#78). The save inserts the row, so it fails only when the winner's row exists already.
        if (adopted is null
            && !await StoredPairHoldsAsync(mapping.Id, jiraKey, workItemId, cancellationToken).ConfigureAwait(false))
        {
            await _ado.DeleteAsync(workItemId, mapping, cancellationToken).ConfigureAwait(false);
        }

        return new SyncOutcome.Conflict();
    }

    /// <summary>True when the stored pair of <paramref name="jiraKey"/> holds the work item <paramref name="workItemId"/>.</summary>
    private async Task<bool> StoredPairHoldsAsync(string mappingId, string jiraKey, string workItemId, CancellationToken cancellationToken)
    {
        var stored = await _store.FindByJiraKeyAsync(mappingId, jiraKey, cancellationToken).ConfigureAwait(false);
        return string.Equals(stored?.State.AdoWorkItemId, workItemId, StringComparison.Ordinal);
    }
}
