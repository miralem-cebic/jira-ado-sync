namespace JiraAdoSync.Functions;

/// <summary>The names of the app settings the host reads. The storage resource names are in <c>StorageNames</c>.</summary>
public static class SyncNames
{
    /// <summary>
    /// The storage connection of the host and of the runtime's triggers: a connection string, or with the suffix
    /// <c>__accountName</c> the account for access with the managed identity (#38, <c>StorageConnection</c>).
    /// </summary>
    public const string StorageConnectionSetting = "AzureWebJobsStorage";

    /// <summary>
    /// The app setting that holds the configuration itself, as JSON. It wins over every file, so the configuration can be
    /// changed in the portal without a new package (ADR 0014).
    /// </summary>
    public const string ConfigJsonSetting = "SYNC_CONFIG_JSON";

    /// <summary>The app setting with the path of the configuration file. Defaults to config.json next to the app.</summary>
    public const string ConfigPathSetting = "SYNC_CONFIG_PATH";
}
