using JiraAdoSync.Azure;
using Microsoft.Extensions.Hosting;

namespace JiraAdoSync.Functions;

/// <summary>Creates the container, the queues and the table at startup if they are missing. Idempotent.</summary>
public sealed class StorageResourcesInitializer(StorageConnection storage) : IHostedService
{
    private readonly StorageConnection _storage = storage ?? throw new ArgumentNullException(nameof(storage));

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken) => StorageResources.EnsureCreatedAsync(_storage, cancellationToken);

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
