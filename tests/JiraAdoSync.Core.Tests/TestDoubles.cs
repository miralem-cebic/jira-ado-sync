using JiraAdoSync.Core.Config;
using JiraAdoSync.Core.Model;
using JiraAdoSync.Core.Ports;

namespace JiraAdoSync.Core.Tests;

internal sealed class FakeJiraClient : IJiraClient
{
    public List<(string IssueKey, CanonicalItem Item, DateTimeOffset ChangedAt)> Applied { get; } = [];

    public Exception? FailWith { get; init; }

    /// <summary>A write that only ends when its token is cancelled, as a write stuck in rate limits would (#79).</summary>
    public bool WaitUntilCancelled { get; init; }

    public async Task ApplyAsync(string issueKey, CanonicalItem item, DateTimeOffset changedAt, CancellationToken cancellationToken)
    {
        if (FailWith is not null)
        {
            throw FailWith;
        }

        if (WaitUntilCancelled)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
        }

        Applied.Add((issueKey, item, changedAt));
    }
}

internal sealed class FakeAdoClient : IAdoClient
{
    public List<(string WorkItemId, CanonicalItem Item, DateTimeOffset ChangedAt)> Applied { get; } = [];

    /// <summary>Runs inside a write, before it is recorded, e.g. to let another processor try the same pair (#26).</summary>
    public Func<Task>? DuringApply { get; set; }

    /// <summary>A write that only ends when its token is cancelled, as a write stuck in rate limits would (#79).</summary>
    public bool WaitUntilCancelled { get; init; }

    public List<(string JiraKey, string WorkItemType, CanonicalItem Item)> Created { get; } = [];

    public List<string> Deleted { get; } = [];

    public Exception? FailWith { get; init; }

    /// <summary>The id <see cref="CreateAsync"/> returns.</summary>
    public string NextId { get; init; } = "101";

    /// <summary>The id <see cref="FindCreatedAsync"/> returns: a work item that already carries the Jira key's tag.</summary>
    public string? AlreadyCreated { get; set; }

    /// <summary>Runs after a create, e.g. to let another processor save the pair first.</summary>
    public Action? AfterCreate { get; init; }

    public Task<string?> FindCreatedAsync(string jiraKey, ProjectMapping mapping, CancellationToken cancellationToken) =>
        Task.FromResult(AlreadyCreated);

    public Task<string> CreateAsync(
        string jiraKey,
        string workItemType,
        CanonicalItem item,
        ProjectMapping mapping,
        CancellationToken cancellationToken)
    {
        if (FailWith is not null)
        {
            throw FailWith;
        }

        Created.Add((jiraKey, workItemType, item));
        AfterCreate?.Invoke();
        return Task.FromResult(NextId);
    }

    public Task DeleteAsync(string workItemId, ProjectMapping mapping, CancellationToken cancellationToken)
    {
        Deleted.Add(workItemId);
        return Task.CompletedTask;
    }

    public async Task ApplyAsync(
        string workItemId,
        CanonicalItem item,
        ProjectMapping mapping,
        DateTimeOffset changedAt,
        CancellationToken cancellationToken)
    {
        if (FailWith is not null)
        {
            throw FailWith;
        }

        if (DuringApply is { } during)
        {
            await during().ConfigureAwait(false);
        }

        if (WaitUntilCancelled)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
        }

        Applied.Add((workItemId, item, changedAt));
    }
}

/// <summary>Stores states per mapping with an ETag per row, the way Table Storage does.</summary>
internal sealed class InMemorySyncStateStore : ISyncStateStore
{
    private readonly Dictionary<string, (SyncState State, int Version, DateTimeOffset? LeasedUntil)> _rows = new(StringComparer.Ordinal);

    /// <summary>When set, another writer saves the row between the read and the next write, so that write must fail.</summary>
    public bool ConcurrentWriteBeforeNextSave { get; set; }

    public void Seed(string mappingId, SyncState state) =>
        _rows[Key(mappingId, state.JiraKey)] = (state, 1, null);

    /// <summary>Puts a lease on a row, as a processor that is writing the pair would.</summary>
    public void LeaseUntil(string mappingId, string jiraKey, DateTimeOffset until)
    {
        var row = _rows[Key(mappingId, jiraKey)];
        _rows[Key(mappingId, jiraKey)] = (row.State, row.Version + 1, until);
    }

    public Task<StoredSyncState?> FindByJiraKeyAsync(string mappingId, string jiraKey, CancellationToken cancellationToken) =>
        Task.FromResult(Find(mappingId, jiraKey));

    public Task<StoredSyncState?> FindByAdoIdAsync(string mappingId, string adoWorkItemId, CancellationToken cancellationToken)
    {
        var match = _rows
            .Where(pair => pair.Key.StartsWith(mappingId + "|", StringComparison.Ordinal))
            .Select(pair => pair.Value)
            .FirstOrDefault(row => row.State.AdoWorkItemId == adoWorkItemId);

        return Task.FromResult(match.State is null
            ? null
            : new StoredSyncState(match.State, Etag(match.Version)) { LeasedUntil = match.LeasedUntil });
    }

    public Task<bool> TrySaveAsync(string mappingId, SyncState state, string? expectedETag, CancellationToken cancellationToken)
    {
        var key = Key(mappingId, state.JiraKey);
        if (!Matches(key, expectedETag, out var row))
        {
            return Task.FromResult(false);
        }

        _rows[key] = (state, row.Version + 1, null);
        return Task.FromResult(true);
    }

    public Task<string?> TryLeaseAsync(string mappingId, StoredSyncState stored, DateTimeOffset until, CancellationToken cancellationToken)
    {
        var key = Key(mappingId, stored.State.JiraKey);
        if (!Matches(key, stored.ETag, out var row))
        {
            return Task.FromResult<string?>(null);
        }

        _rows[key] = (stored.State, row.Version + 1, until);
        return Task.FromResult<string?>(Etag(row.Version + 1));
    }

    public Task<bool> TryDeleteAsync(string mappingId, StoredSyncState stored, CancellationToken cancellationToken)
    {
        var key = Key(mappingId, stored.State.JiraKey);
        if (!Matches(key, stored.ETag, out _))
        {
            return Task.FromResult(false);
        }

        _rows.Remove(key);
        return Task.FromResult(true);
    }

    public SyncState? Get(string mappingId, string jiraKey) =>
        _rows.TryGetValue(Key(mappingId, jiraKey), out var row) ? row.State : null;

    public StoredSyncState? Find(string mappingId, string jiraKey) =>
        _rows.TryGetValue(Key(mappingId, jiraKey), out var row)
            ? new StoredSyncState(row.State, Etag(row.Version)) { LeasedUntil = row.LeasedUntil }
            : null;

    private bool Matches(string key, string? expectedETag, out (SyncState State, int Version, DateTimeOffset? LeasedUntil) row)
    {
        var current = _rows.TryGetValue(key, out row) ? Etag(row.Version) : null;

        if (ConcurrentWriteBeforeNextSave)
        {
            ConcurrentWriteBeforeNextSave = false;
            _rows[key] = (row.State, row.Version + 1, row.LeasedUntil);
            row = _rows[key];
            current = Etag(row.Version);
        }

        return string.Equals(current, expectedETag, StringComparison.Ordinal);
    }

    private static string Key(string mappingId, string jiraKey) => mappingId + "|" + jiraKey;

    private static string Etag(int version) => "W/\"" + version.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\"";
}
