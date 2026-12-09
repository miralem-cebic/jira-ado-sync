using Azure;
using Azure.Storage.Queues;
using JiraAdoSync.Core.Delivery;
using JiraAdoSync.Core.Ports;

namespace JiraAdoSync.Azure;

/// <summary>
/// Puts a delivery into the poison queue at once (#30), in the form the Functions runtime uses there: the message of the
/// delivery queue, Base64 encoded. scripts/replay-poison.py replays it like any other poison message. The client must
/// come from <see cref="StorageClients.CreateDeliveryQueue"/>.
/// </summary>
public sealed class StorageQueueParking(QueueClient poisonQueue) : IDeliveryParking
{
    private readonly QueueClient _poisonQueue = poisonQueue ?? throw new ArgumentNullException(nameof(poisonQueue));

    /// <inheritdoc />
    public async Task<bool> TryParkAsync(DeliveryMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        try
        {
            await _poisonQueue.SendMessageAsync(DeliveryMessageJson.Serialize(message), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (RequestFailedException)
        {
            return false;
        }
    }
}
