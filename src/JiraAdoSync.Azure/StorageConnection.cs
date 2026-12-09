using Azure.Core;
using Azure.Data.Tables;
using Azure.Storage.Blobs;
using Azure.Storage.Queues;

namespace JiraAdoSync.Azure;

/// <summary>
/// How the host reaches its storage account (#38): with the connection string in <c>AzureWebJobsStorage</c>, or with its
/// managed identity and the account named in <c>AzureWebJobsStorage__accountName</c> (or the service addresses in
/// <c>AzureWebJobsStorage__blobServiceUri</c>, <c>__queueServiceUri</c>, <c>__tableServiceUri</c>). These are the settings the
/// Functions runtime reads for the same account, so the host and its triggers always use one account. A connection string
/// wins, so an installation that has one keeps working unchanged.
/// </summary>
public sealed class StorageConnection
{
    private const string Setting = "AzureWebJobsStorage";

    private readonly string? _connectionString;
    private readonly Uri? _blobService;
    private readonly Uri? _queueService;
    private readonly Uri? _tableService;
    private readonly TokenCredential? _credential;

    private StorageConnection(string? connectionString, Uri? blobService, Uri? queueService, Uri? tableService, TokenCredential? credential)
    {
        _connectionString = connectionString;
        _blobService = blobService;
        _queueService = queueService;
        _tableService = tableService;
        _credential = credential;
    }

    /// <summary>A connection with a connection string, e.g. for Azurite.</summary>
    /// <param name="connectionString">The storage connection string.</param>
    public static StorageConnection FromConnectionString(string connectionString)
    {
        ArgumentException.ThrowIfNullOrEmpty(connectionString);
        return new StorageConnection(connectionString, null, null, null, null);
    }

    /// <summary>Reads the connection from the app settings.</summary>
    /// <param name="readSetting">Reads an app setting or environment variable by name.</param>
    /// <param name="credential">The managed identity, used when there is no connection string.</param>
    /// <exception cref="InvalidOperationException">Neither a connection string nor an account is set.</exception>
    public static StorageConnection FromSettings(Func<string, string?> readSetting, TokenCredential credential)
    {
        ArgumentNullException.ThrowIfNull(readSetting);
        ArgumentNullException.ThrowIfNull(credential);

        if (readSetting(Setting) is { Length: > 0 } connectionString)
        {
            return FromConnectionString(connectionString);
        }

        var account = readSetting(Setting + "__accountName");
        Uri? Service(string kind) =>
            readSetting($"{Setting}__{kind}ServiceUri") is { Length: > 0 } uri ? new Uri(uri)
            : string.IsNullOrWhiteSpace(account) ? null
            : new Uri($"https://{account}.{kind}.core.windows.net");

        var blob = Service("blob");
        var queue = Service("queue");
        var table = Service("table");
        if (blob is null || queue is null || table is null)
        {
            throw new InvalidOperationException(
                $"The storage account is not set: set {Setting} to a connection string, or {Setting}__accountName to the "
                + "account name for access with the managed identity.");
        }

        return new StorageConnection(null, blob, queue, table, credential);
    }

    /// <summary>A client of the blob container <paramref name="name"/>.</summary>
    public BlobContainerClient Container(string name) =>
        _connectionString is not null
            ? new BlobContainerClient(_connectionString, name)
            : new BlobContainerClient(new Uri(_blobService!, name), _credential);

    /// <summary>
    /// A client of the queue <paramref name="name"/> with Base64 message encoding, which the Functions queue trigger
    /// expects (see <see cref="StorageClients"/>).
    /// </summary>
    public QueueClient Queue(string name)
    {
        var options = new QueueClientOptions { MessageEncoding = QueueMessageEncoding.Base64 };
        return _connectionString is not null
            ? new QueueClient(_connectionString, name, options)
            : new QueueClient(new Uri(_queueService!, name), _credential, options);
    }

    /// <summary>A client of the table <paramref name="name"/>.</summary>
    public TableClient Table(string name) =>
        _connectionString is not null
            ? new TableClient(_connectionString, name)
            : new TableClient(_tableService!, name, _credential);

    /// <summary>Names the kind of connection and never prints the connection string.</summary>
    public override string ToString() =>
        _connectionString is not null ? "StorageConnection { connection string, redacted }" : $"StorageConnection {{ identity, {_blobService} }}";
}
