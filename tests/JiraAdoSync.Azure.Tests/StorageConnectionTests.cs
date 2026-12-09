using Azure.Core;

namespace JiraAdoSync.Azure.Tests;

/// <summary>
/// The host reaches its storage account either with a connection string or with its managed identity, in the settings
/// the Functions runtime uses for the same account (#38). A connection string wins, so an installation that has one keeps
/// working unchanged.
/// </summary>
public class StorageConnectionTests
{
    private static Func<string, string?> Settings(params (string Name, string Value)[] settings) =>
        name => settings.FirstOrDefault(setting => setting.Name == name).Value;

    [Fact]
    public void AConnectionStringWins()
    {
        var connection = StorageConnection.FromSettings(
            Settings(("AzureWebJobsStorage", "UseDevelopmentStorage=true"), ("AzureWebJobsStorage__accountName", "stexample")),
            new NoCredential());

        Assert.Equal("devstoreaccount1", connection.Container(StorageNames.RawDeliveryContainer).AccountName);
    }

    [Fact]
    public void AnAccountNameGivesTheServiceAddressesOfTheAccount()
    {
        var connection = StorageConnection.FromSettings(Settings(("AzureWebJobsStorage__accountName", "stexample")), new NoCredential());

        Assert.Equal(new Uri("https://stexample.blob.core.windows.net/raw-deliveries"), connection.Container(StorageNames.RawDeliveryContainer).Uri);
        Assert.Equal(new Uri("https://stexample.queue.core.windows.net/sync-deliveries"), connection.Queue(StorageNames.DeliveryQueue).Uri);
        Assert.Equal(new Uri("https://stexample.table.core.windows.net/SyncItems"), connection.Table(StorageNames.SyncItemsTable).Uri);
    }

    [Fact]
    public void ServiceAddressesWinOverTheAccountName()
    {
        var connection = StorageConnection.FromSettings(
            Settings(
                ("AzureWebJobsStorage__accountName", "stexample"),
                ("AzureWebJobsStorage__blobServiceUri", "https://blob.example.test"),
                ("AzureWebJobsStorage__queueServiceUri", "https://queue.example.test"),
                ("AzureWebJobsStorage__tableServiceUri", "https://table.example.test")),
            new NoCredential());

        Assert.Equal(new Uri("https://blob.example.test/raw-deliveries"), connection.Container(StorageNames.RawDeliveryContainer).Uri);
        Assert.Equal(new Uri("https://queue.example.test/sync-deliveries"), connection.Queue(StorageNames.DeliveryQueue).Uri);
        Assert.Equal(new Uri("https://table.example.test/SyncItems"), connection.Table(StorageNames.SyncItemsTable).Uri);
    }

    [Fact]
    public void WithoutEitherTheErrorNamesBothSettings()
    {
        var error = Assert.Throws<InvalidOperationException>(() => StorageConnection.FromSettings(Settings(), new NoCredential()));

        Assert.Contains("AzureWebJobsStorage", error.Message, StringComparison.Ordinal);
        Assert.Contains("AzureWebJobsStorage__accountName", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheConnectionStringIsNeverPrinted()
    {
        var connection = StorageConnection.FromSettings(
            Settings(("AzureWebJobsStorage", "DefaultEndpointsProtocol=https;AccountName=stexample;AccountKey=c2VjcmV0;EndpointSuffix=core.windows.net")),
            new NoCredential());

        Assert.DoesNotContain("AccountKey", connection.ToString(), StringComparison.Ordinal);
    }

    /// <summary>A credential that is never asked: the clients only ask for a token on their first request.</summary>
    private sealed class NoCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("No token in a unit test.");

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("No token in a unit test.");
    }
}
