using JiraAdoSync.Core.Delivery;

namespace JiraAdoSync.Core.Ports;

/// <summary>
/// Puts a delivery that a retry cannot fix into the poison queue at once, instead of after ten failed attempts (#30). The
/// replay of the poison queue (ADR 0010) handles it like any other poison message. The host implements it with Storage
/// Queue.
/// </summary>
public interface IDeliveryParking
{
    /// <summary>Parks the message. Returns false when the write failed, so that the caller can let the queue retry instead.</summary>
    Task<bool> TryParkAsync(DeliveryMessage message, CancellationToken cancellationToken);
}
