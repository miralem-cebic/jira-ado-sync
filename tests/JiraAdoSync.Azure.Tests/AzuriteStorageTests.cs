using System.Text;
using Azure.Data.Tables;
using Azure.Storage.Blobs;
using Azure.Storage.Queues;
using JiraAdoSync.Core.Delivery;
using JiraAdoSync.Core.Model;

namespace JiraAdoSync.Azure.Tests;

/// <summary>
/// Runs the three storage adapters against a storage emulator. Set SYNC_TEST_STORAGE to a connection string, for
/// example UseDevelopmentStorage=true while Azurite runs. Without it the tests are skipped. Each test creates its own
/// containers, queue and table, and deletes them afterwards. The clients use the newest service version that Azurite 3.37
/// accepts (Blob and Queue 2025-11-05, Table 2020-12-06). The production clients keep the SDK default.
/// </summary>
public class AzuriteStorageTests : IAsyncLifetime
{
    private const string ConnectionVariable = "SYNC_TEST_STORAGE";
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly string? _connection = Environment.GetEnvironmentVariable(ConnectionVariable);
    private readonly string _suffix = Guid.NewGuid().ToString("N")[..10];
    private BlobContainerClient? _container;
    private QueueClient? _queue;
    private TableClient? _table;

    public async ValueTask InitializeAsync()
    {
        if (_connection is null)
        {
            return;
        }

        var cancellationToken = TestContext.Current.CancellationToken;
        _container = new BlobContainerClient(
            _connection,
            "synctest" + _suffix,
            new BlobClientOptions(BlobClientOptions.ServiceVersion.V2025_11_05));
        _queue = StorageClients.CreateDeliveryQueue(
            _connection,
            "synctest" + _suffix,
            new QueueClientOptions(QueueClientOptions.ServiceVersion.V2025_11_05));
        _table = new TableClient(
            _connection,
            "SyncTest" + _suffix,
            new TableClientOptions(TableClientOptions.ServiceVersion.V2020_12_06));

        await _container.CreateIfNotExistsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        await _queue.CreateIfNotExistsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        await _table.CreateIfNotExistsAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is null)
        {
            return;
        }

        var cancellationToken = TestContext.Current.CancellationToken;
        await _container!.DeleteIfExistsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        await _queue!.DeleteIfExistsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        await _table!.DeleteAsync(cancellationToken).ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task BodyIsStoredAndLoadedUnchanged()
    {
        SkipWithoutStorage();
        var store = new BlobRawDeliveryStore(_container!);
        var body = Encoding.UTF8.GetBytes("{\"webhookEvent\":\"jira:issue_updated\"}");

        Assert.True(await store.TryStoreAsync("jira/one", body, TestContext.Current.CancellationToken));

        var loaded = await store.LoadAsync("jira/one", TestContext.Current.CancellationToken);
        Assert.Equal(body, loaded);
    }

    [Fact]
    public async Task MissingBodyLoadsAsNull()
    {
        SkipWithoutStorage();
        var store = new BlobRawDeliveryStore(_container!);

        Assert.Null(await store.LoadAsync("jira/never-stored", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task StoringTheSameBodyAgainKeepsOneBlob()
    {
        SkipWithoutStorage();
        var store = new BlobRawDeliveryStore(_container!);
        var body = Encoding.UTF8.GetBytes("{\"webhookEvent\":\"jira:issue_updated\"}");
        var cancellationToken = TestContext.Current.CancellationToken;

        Assert.True(await store.TryStoreAsync("jira/same", body, cancellationToken));
        Assert.True(await store.TryStoreAsync("jira/same", body, cancellationToken));

        var names = new List<string>();
        await foreach (var blob in _container!.GetBlobsAsync(cancellationToken: cancellationToken))
        {
            names.Add(blob.Name);
        }

        Assert.Equal(["jira/same"], names);
    }

    [Fact]
    public async Task MessageIsEnqueuedAndReadBack()
    {
        SkipWithoutStorage();
        var dispatcher = new StorageQueueDispatcher(_queue!);
        var message = new DeliveryMessage(Side.Ado, "ado/abc123");
        var cancellationToken = TestContext.Current.CancellationToken;

        Assert.True(await dispatcher.TryEnqueueAsync(message, cancellationToken));

        var received = await _queue!.ReceiveMessageAsync(cancellationToken: cancellationToken);
        Assert.Equal(message, DeliveryMessageJson.Deserialize(received.Value.MessageText));
    }

    [Fact]
    public async Task SyncStateIsCreatedOnceAndLaterSavesNeedTheCurrentETag()
    {
        SkipWithoutStorage();
        var store = new TableSyncStateStore(_table!);
        var cancellationToken = TestContext.Current.CancellationToken;
        var state = new SyncState("PROJ-1", "42", "hash-1", T0, Side.Jira);

        Assert.True(await store.TrySaveAsync("proj", state, null, cancellationToken));
        Assert.False(await store.TrySaveAsync("proj", state, null, cancellationToken));

        var stored = await store.FindByJiraKeyAsync("proj", "PROJ-1", cancellationToken);
        Assert.NotNull(stored);
        Assert.Equal(state, stored.State);

        var next = state with { LastSyncedHash = "hash-2", LastChangedAt = T0.AddMinutes(1), LastWriter = Side.Ado };
        Assert.True(await store.TrySaveAsync("proj", next, stored.ETag, cancellationToken));

        // The ETag of the first read is no longer current, so a second writer with it loses.
        var stale = next with { LastSyncedHash = "hash-3" };
        Assert.False(await store.TrySaveAsync("proj", stale, stored.ETag, cancellationToken));
    }

    [Fact]
    public async Task StateIsFoundByAdoWorkItemId()
    {
        SkipWithoutStorage();
        var store = new TableSyncStateStore(_table!);
        var cancellationToken = TestContext.Current.CancellationToken;
        await store.TrySaveAsync("proj", new SyncState("PROJ-2", "77", "hash", T0, Side.Jira), null, cancellationToken);

        var found = await store.FindByAdoIdAsync("proj", "77", cancellationToken);
        var missing = await store.FindByAdoIdAsync("proj", "78", cancellationToken);

        Assert.NotNull(found);
        Assert.Equal("PROJ-2", found.State.JiraKey);
        Assert.Null(missing);
    }

    [Fact]
    public async Task SavingAPairWritesAnIndexRowForItsWorkItem()
    {
        // The lookup by work item id reads one row instead of scanning the partition (#46).
        SkipWithoutStorage();
        var store = new TableSyncStateStore(_table!);
        var cancellationToken = TestContext.Current.CancellationToken;

        await store.TrySaveAsync("proj", new SyncState("PROJ-3", "88", "hash", T0, Side.Jira), null, cancellationToken);

        var index = await _table!.GetEntityAsync<TableEntity>("proj", "ado:88", cancellationToken: cancellationToken);
        Assert.Equal("PROJ-3", index.Value.GetString("JiraKey"));
    }

    [Fact]
    public async Task AnUpdateKeepsTheIndexRowAndTheIndexRowIsNoPair()
    {
        SkipWithoutStorage();
        var store = new TableSyncStateStore(_table!);
        var cancellationToken = TestContext.Current.CancellationToken;
        var state = new SyncState("PROJ-4", "89", "hash-1", T0, Side.Jira);
        await store.TrySaveAsync("proj", state, null, cancellationToken);
        var stored = await store.FindByJiraKeyAsync("proj", "PROJ-4", cancellationToken);

        Assert.True(await store.TrySaveAsync("proj", state with { LastSyncedHash = "hash-2" }, stored!.ETag, cancellationToken));

        var found = await store.FindByAdoIdAsync("proj", "89", cancellationToken);
        Assert.Equal("hash-2", found!.State.LastSyncedHash);
        Assert.Null(await store.FindByAdoIdAsync("proj", "ado:89", cancellationToken));
    }

    [Fact]
    public async Task APairSavedWithoutAnIndexRowIsStillFoundByItsWorkItem()
    {
        // Pairs saved before the index existed have no index row; the partition query still finds them.
        SkipWithoutStorage();
        var store = new TableSyncStateStore(_table!);
        var cancellationToken = TestContext.Current.CancellationToken;
        await _table!.AddEntityAsync(
            SyncStateEntity.ToEntity("proj", new SyncState("PROJ-5", "90", "hash", T0, Side.Jira)),
            cancellationToken);

        var found = await store.FindByAdoIdAsync("proj", "90", cancellationToken);

        Assert.Equal("PROJ-5", found!.State.JiraKey);
    }

    [Fact]
    public async Task AStaleIndexRowFallsBackToTheQuery()
    {
        SkipWithoutStorage();
        var store = new TableSyncStateStore(_table!);
        var cancellationToken = TestContext.Current.CancellationToken;
        await _table!.AddEntityAsync(
            SyncStateEntity.ToEntity("proj", new SyncState("PROJ-6", "91", "hash", T0, Side.Jira)),
            cancellationToken);
        await _table.AddEntityAsync(new TableEntity("proj", "ado:91") { ["JiraKey"] = "PROJ-GONE" }, cancellationToken);

        var found = await store.FindByAdoIdAsync("proj", "91", cancellationToken);

        Assert.Equal("PROJ-6", found!.State.JiraKey);
    }

    [Fact]
    public async Task ALeaseIsTakenOnceAndEndedByTheSaveWithItsETag()
    {
        // The lease of ADR 0016 against real table storage.
        SkipWithoutStorage();
        var store = new TableSyncStateStore(_table!);
        var cancellationToken = TestContext.Current.CancellationToken;
        var state = new SyncState("PROJ-7", "92", "hash-1", T0, Side.Jira);
        await store.TrySaveAsync("proj", state, null, cancellationToken);
        var read = await store.FindByJiraKeyAsync("proj", "PROJ-7", cancellationToken);

        var lease = await store.TryLeaseAsync("proj", read!, T0.AddMinutes(5), cancellationToken);
        var second = await store.TryLeaseAsync("proj", read!, T0.AddMinutes(5), cancellationToken);

        Assert.NotNull(lease);
        Assert.Null(second);
        Assert.Equal(T0.AddMinutes(5), (await store.FindByAdoIdAsync("proj", "92", cancellationToken))!.LeasedUntil);
        Assert.True(await store.TrySaveAsync("proj", state with { LastSyncedHash = "hash-2" }, lease, cancellationToken));
        Assert.Null((await store.FindByJiraKeyAsync("proj", "PROJ-7", cancellationToken))!.LeasedUntil);
    }

    [Fact]
    public async Task AStateSavedUnderTheLeaseKeepsTheLease()
    {
        // A seen time is stored while a processor holds the pair (#77): the lease stays, and the holder's save then fails.
        SkipWithoutStorage();
        var store = new TableSyncStateStore(_table!);
        var cancellationToken = TestContext.Current.CancellationToken;
        var state = new SyncState("PROJ-9", "94", "hash-1", T0, Side.Jira);
        await store.TrySaveAsync("proj", state, null, cancellationToken);
        var read = await store.FindByJiraKeyAsync("proj", "PROJ-9", cancellationToken);
        var lease = await store.TryLeaseAsync("proj", read!, T0.AddMinutes(5), cancellationToken);
        var leased = await store.FindByJiraKeyAsync("proj", "PROJ-9", cancellationToken);

        var seen = await store.TryLeaseAsync(
            "proj",
            leased! with { State = state with { JiraSeenAt = T0.AddMinutes(1) } },
            leased.LeasedUntil!.Value,
            cancellationToken);

        Assert.NotNull(seen);
        var current = await store.FindByJiraKeyAsync("proj", "PROJ-9", cancellationToken);
        Assert.Equal(T0.AddMinutes(1), current!.State.JiraSeenAt);
        Assert.Equal(T0.AddMinutes(5), current.LeasedUntil);
        Assert.False(await store.TrySaveAsync("proj", state with { LastSyncedHash = "hash-2" }, lease, cancellationToken));
    }

    [Fact]
    public async Task ADeletedPairTakesItsIndexRowWithItAndNeedsTheCurrentETag()
    {
        // A moved Jira issue releases or re-keys its pair (#42).
        SkipWithoutStorage();
        var store = new TableSyncStateStore(_table!);
        var cancellationToken = TestContext.Current.CancellationToken;
        var state = new SyncState("PROJ-8", "93", "hash-1", T0, Side.Jira);
        await store.TrySaveAsync("proj", state, null, cancellationToken);
        var read = await store.FindByJiraKeyAsync("proj", "PROJ-8", cancellationToken);
        await store.TrySaveAsync("proj", state with { LastSyncedHash = "hash-2" }, read!.ETag, cancellationToken);

        Assert.False(await store.TryDeleteAsync("proj", read, cancellationToken));

        var current = await store.FindByJiraKeyAsync("proj", "PROJ-8", cancellationToken);
        Assert.True(await store.TryDeleteAsync("proj", current!, cancellationToken));
        Assert.Null(await store.FindByJiraKeyAsync("proj", "PROJ-8", cancellationToken));
        Assert.False((await _table!.GetEntityIfExistsAsync<TableEntity>("proj", "ado:93", cancellationToken: cancellationToken)).HasValue);
    }

    private void SkipWithoutStorage()
    {
        if (_connection is null)
        {
            Assert.Skip($"Set {ConnectionVariable} to run the storage tests against an emulator.");
        }
    }
}
