using Azure.Identity;
using JiraAdoSync.Adapters;
using JiraAdoSync.Azure;
using JiraAdoSync.Core.Delivery;
using JiraAdoSync.Core.Ports;
using JiraAdoSync.Core.Sync;
using Microsoft.Extensions.DependencyInjection;

namespace JiraAdoSync.Functions;

/// <summary>
/// Builds the object graph of the host (DESIGN.md, section 3). The configuration is read and validated here, so a bad
/// configuration or a missing secret stops the host at startup, before the first delivery arrives.
/// </summary>
public static class SyncHostRegistration
{
    // The Azure DevOps resource: the managed identity asks Entra ID for a token for it.
    private const string AzureDevOpsScope = "499b84ac-1321-427f-aa17-267ca6975798/.default";

    /// <summary>Reads the configuration file and the storage connection from the environment, then registers the host.</summary>
    public static void ConfigureServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        var configJson = ReadConfiguration(Environment.GetEnvironmentVariable, File.ReadAllText, AppContext.BaseDirectory);
        var storage = StorageConnection.FromSettings(Environment.GetEnvironmentVariable, ManagedIdentity());

        Register(services, configJson, Environment.GetEnvironmentVariable, storage);
    }

    /// <summary>
    /// The credential the Azure DevOps client asks for its bearer token: the Function's system-assigned managed identity
    /// and nothing else (#45). DefaultAzureCredential would try environment and developer credentials first, which costs
    /// time at the first call and can pick another identity; then echo suppression by identity no longer matches. Local
    /// runs use authMode "pat" (docs/running-locally.md).
    /// </summary>
    public static global::Azure.Core.TokenCredential AdoCredential() => ManagedIdentity();

    /// <summary>The Function's system-assigned managed identity, for Azure DevOps and for storage without a connection string (#38).</summary>
    public static global::Azure.Core.TokenCredential ManagedIdentity() => new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned);

    /// <summary>
    /// Returns the configuration JSON (ADR 0014): the app setting <see cref="SyncNames.ConfigJsonSetting"/> when it is
    /// set, otherwise the file that <see cref="SyncNames.ConfigPathSetting"/> names, otherwise config.json next to the app.
    /// </summary>
    /// <param name="readSetting">Reads an app setting or environment variable by name.</param>
    /// <param name="readFile">Reads a file's text by path.</param>
    /// <param name="baseDirectory">The directory of the app, where config.json is looked for by default.</param>
    public static string ReadConfiguration(Func<string, string?> readSetting, Func<string, string> readFile, string baseDirectory)
    {
        ArgumentNullException.ThrowIfNull(readSetting);
        ArgumentNullException.ThrowIfNull(readFile);
        ArgumentException.ThrowIfNullOrEmpty(baseDirectory);

        var json = readSetting(SyncNames.ConfigJsonSetting);
        if (!string.IsNullOrWhiteSpace(json))
        {
            return json;
        }

        var path = readSetting(SyncNames.ConfigPathSetting) ?? Path.Combine(baseDirectory, "config.json");
        return readFile(path);
    }

    /// <summary>
    /// Registers the core, the adapters and the Azure resources. Clients and processors are transient. A singleton would
    /// keep one HttpClient for the life of the process, so the handler lifetime of IHttpClientFactory would not apply.
    /// </summary>
    /// <param name="services">The service collection to fill.</param>
    /// <param name="configJson">The content of the configuration file.</param>
    /// <param name="readSetting">Reads an app setting or environment variable by name.</param>
    /// <param name="storage">The connection to the storage account: a connection string or the managed identity (#38).</param>
    public static void Register(IServiceCollection services, string configJson, Func<string, string?> readSetting, StorageConnection storage)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configJson);
        ArgumentNullException.ThrowIfNull(readSetting);
        ArgumentNullException.ThrowIfNull(storage);

        var settings = SyncHostConfiguration.Load(configJson, readSetting);

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(settings.WebhookSecrets);
        services.AddSingleton(settings.Identities);
        services.AddSingleton(settings.Config.ProjectMappings);
        services.AddSingleton<IRawDeliveryStore>(_ => new BlobRawDeliveryStore(
            storage.Container(StorageNames.RawDeliveryContainer)));
        services.AddSingleton<IDeliveryDispatcher>(_ => new StorageQueueDispatcher(
            storage.Queue(StorageNames.DeliveryQueue)));
        services.AddSingleton<IDeliveryParking>(_ => new StorageQueueParking(
            storage.Queue(StorageNames.PoisonQueue)));
        services.AddSingleton<ISyncStateStore>(_ => new TableSyncStateStore(
            storage.Table(StorageNames.SyncItemsTable)));
        services.AddSingleton<WebhookReceiver>();
        services.AddTransient<SyncProcessor>();
        services.AddTransient<DeliveryProcessor>();
        services.AddSingleton(storage);
        services.AddHostedService<StorageResourcesInitializer>();

        services.AddHttpClient<IJiraClient, JiraClient>(client => client.BaseAddress = settings.Config.Jira.SiteUrl)
            .AddHttpMessageHandler(() => new RetryingHandler(new RetryOptions(), TimeProvider.System, Random.Shared))
            .AddHttpMessageHandler(() => new BasicAuthorizationHandler(settings.Config.Jira.AccountEmail, settings.JiraApiToken));

        services.AddSingleton(new AdoClientOptions(settings.Config.Jira.SiteUrl, settings.Config.AzureDevOps.ServiceIdentity));
        services.AddSingleton(new JiraClientOptions(settings.Config.Jira.ServiceAccountId));
        var adoBase = new Uri("https://dev.azure.com/" + Uri.EscapeDataString(settings.Config.AzureDevOps.Organization) + "/");
        var credential = AdoCredential();
        services.AddHttpClient<IAdoClient, AdoClient>(client => client.BaseAddress = adoBase)
            .AddHttpMessageHandler(() => new RetryingHandler(new RetryOptions(), TimeProvider.System, Random.Shared))
            .AddHttpMessageHandler(() => settings.AdoPersonalAccessToken is null
                ? new BearerAuthorizationHandler(credential, AzureDevOpsScope)
                : new BasicAuthorizationHandler(string.Empty, settings.AdoPersonalAccessToken));
    }
}
