using Azure;
using Azure.Data.Tables;
using JiraAdoSync.Core.Model;
using JiraAdoSync.Core.Ports;

namespace JiraAdoSync.Azure;

/// <summary>
/// The pair store on Azure Table Storage. The save uses the row's ETag, so two writers for one pair cannot both win.
/// Next to each pair, in the same partition, an index row <c>ado:&lt;work item id&gt;</c> names its Jira key, so that an
/// ADO delivery finds its pair with two point reads instead of a scan of the partition (#46). The index row is written
/// in one transaction with the pair. Jira keys have no colon, so an index row never looks like a pair.
/// </summary>
public sealed class TableSyncStateStore(TableClient table) : ISyncStateStore
{
    private const string IndexPrefix = "ado:";
    private const string IndexJiraKey = "JiraKey";

    private readonly TableClient _table = table ?? throw new ArgumentNullException(nameof(table));

    /// <inheritdoc />
    public async Task<StoredSyncState?> FindByJiraKeyAsync(string mappingId, string jiraKey, CancellationToken cancellationToken)
    {
        var response = await _table.GetEntityIfExistsAsync<TableEntity>(mappingId, jiraKey, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        return response.HasValue ? Stored(response.Value!) : null;
    }

    /// <inheritdoc />
    public async Task<StoredSyncState?> FindByAdoIdAsync(string mappingId, string adoWorkItemId, CancellationToken cancellationToken)
    {
        var index = await _table.GetEntityIfExistsAsync<TableEntity>(
            mappingId,
            IndexPrefix + adoWorkItemId,
            [IndexJiraKey],
            cancellationToken).ConfigureAwait(false);
        if (index.HasValue && index.Value!.GetString(IndexJiraKey) is { } jiraKey)
        {
            var pair = await FindByJiraKeyAsync(mappingId, jiraKey, cancellationToken).ConfigureAwait(false);
            if (pair is not null && string.Equals(pair.State.AdoWorkItemId, adoWorkItemId, StringComparison.Ordinal))
            {
                return pair;
            }
        }

        // A pair saved before the index existed, or a stale index row: the query on the partition still finds it. Index
        // rows have no AdoWorkItemId, so the query never returns one.
        var filter = TableClient.CreateQueryFilter($"PartitionKey eq {mappingId} and AdoWorkItemId eq {adoWorkItemId}");

        var rows = _table.QueryAsync<TableEntity>(filter, cancellationToken: cancellationToken).GetAsyncEnumerator(cancellationToken);
        try
        {
            if (!await rows.MoveNextAsync().ConfigureAwait(false))
            {
                return null;
            }

            return Stored(rows.Current);
        }
        finally
        {
            await rows.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<string?> TryLeaseAsync(string mappingId, StoredSyncState stored, DateTimeOffset until, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stored);
        var entity = SyncStateEntity.ToEntity(mappingId, stored.State, leasedUntil: until);

        try
        {
            var response = await _table.UpdateEntityAsync(entity, new ETag(stored.ETag), TableUpdateMode.Replace, cancellationToken)
                .ConfigureAwait(false);
            return response.Headers.ETag?.ToString();
        }
        catch (RequestFailedException ex) when (ex.Status is 404 or 409 or 412)
        {
            // Another writer changed or leased the row first.
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<bool> TryDeleteAsync(string mappingId, StoredSyncState stored, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stored);

        try
        {
            await _table.DeleteEntityAsync(mappingId, stored.State.JiraKey, new ETag(stored.ETag), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (RequestFailedException ex) when (ex.Status is 404 or 412)
        {
            return false;
        }

        // The index row goes too. A pair saved before the index existed has none; a left-over row would only be stale,
        // and the lookup falls back to the query then.
        try
        {
            await _table.DeleteEntityAsync(mappingId, IndexPrefix + stored.State.AdoWorkItemId, ETag.All, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            // No index row.
        }

        return true;
    }

    /// <inheritdoc />
    public async Task<bool> TrySaveAsync(string mappingId, SyncState state, string? expectedETag, CancellationToken cancellationToken)
    {
        var entity = SyncStateEntity.ToEntity(mappingId, state);
        var index = new TableEntity(mappingId, IndexPrefix + state.AdoWorkItemId) { [IndexJiraKey] = state.JiraKey };

        // The pair and its index row in one transaction: both are written, or neither.
        TableTransactionAction[] actions = expectedETag is null
            ? [new(TableTransactionActionType.Add, entity), new(TableTransactionActionType.UpsertReplace, index)]
            :
            [
                new(TableTransactionActionType.UpdateReplace, entity, new ETag(expectedETag)),
                new(TableTransactionActionType.UpsertReplace, index),
            ];

        try
        {
            await _table.SubmitTransactionAsync(actions, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (RequestFailedException ex) when (ex.Status is 404 or 409 or 412)
        {
            // 409: the row exists already. 404: it was deleted. 412: the ETag is no longer current. In each case another writer won.
            return false;
        }
    }

    private static StoredSyncState Stored(TableEntity entity) =>
        new(SyncStateEntity.ToState(entity), entity.ETag.ToString()) { LeasedUntil = SyncStateEntity.LeasedUntil(entity) };
}
