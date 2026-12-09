using System.Text;
using JiraAdoSync.Core.Config;
using JiraAdoSync.Core.Delivery;
using JiraAdoSync.Core.Model;
using JiraAdoSync.Core.Ports;
using JiraAdoSync.Core.Sync;

namespace JiraAdoSync.Core.Tests;

/// <summary>
/// A failure that a retry cannot fix is not retried ten times (#30): a target that is gone drops the delivery, a target
/// that rejects the write parks it in the poison queue at once, and anything else is still thrown for the queue to retry.
/// </summary>
public class PermanentFailureTests
{
    private const string JiraUpdate =
        "{\"webhookEvent\":\"jira:issue_updated\",\"timestamp\":1767261600000,\"user\":{\"accountId\":\"someone-else\"}," +
        "\"issue\":{\"key\":\"PROJ-1\",\"fields\":{\"summary\":\"New title\",\"status\":{\"name\":\"In Progress\"}," +
        "\"project\":{\"key\":\"PROJ\"}}}}";

    private static readonly ProjectMapping Mapping = new()
    {
        Id = "proj",
        JiraProject = "PROJ",
        AdoProject = "Project",
        AreaPath = "Project",
        StatusMap = new Dictionary<string, string> { ["In Progress"] = "Active" },
    };

    private static (DeliveryProcessor Processor, DeliveryMessage Message, FakeDeliveryParking Parking) Create(
        Exception failure,
        bool parkingFails = false)
    {
        var store = new InMemoryRawDeliveryStore();
        var bytes = Encoding.UTF8.GetBytes(JiraUpdate);
        var message = new DeliveryMessage(Side.Jira, DeliveryKey.For(Side.Jira, bytes));
        store.Seed(message.BlobName, bytes);

        var state = new InMemorySyncStateStore();
        state.Seed("proj", new SyncState("PROJ-1", "42", "hash-before", DateTimeOffset.UnixEpoch, Side.Ado));
        var sync = new SyncProcessor(new FakeJiraClient(), new FakeAdoClient { FailWith = failure }, state, TimeProvider.System);
        var parking = new FakeDeliveryParking { FailParking = parkingFails };
        var processor = new DeliveryProcessor(store, sync, new SyncIdentities("svc", "svc-ado"), [Mapping], parking);
        return (processor, message, parking);
    }

    [Fact]
    public async Task AWriteToATargetThatIsGoneIsDropped()
    {
        var (processor, message, parking) = Create(new TargetRejectedException(TargetFailure.Gone, "ADO answered 404."));

        var outcome = await processor.ProcessAsync(message, CancellationToken.None);

        Assert.Equal(new DeliveryOutcome.Dropped(DropReason.TargetGone), outcome);
        Assert.Empty(parking.Parked);
    }

    [Fact]
    public async Task ARejectedWriteIsParkedAtOnce()
    {
        var (processor, message, parking) = Create(new TargetRejectedException(TargetFailure.Rejected, "ADO answered 400."));

        var outcome = await processor.ProcessAsync(message, CancellationToken.None);

        var parked = Assert.IsType<DeliveryOutcome.Parked>(outcome);
        Assert.Equal("PROJ-1", parked.SourceItemId);
        Assert.Equal("ADO answered 400.", parked.Reason);
        Assert.Equal(message, Assert.Single(parking.Parked));
    }

    [Fact]
    public async Task ARejectedWriteThatCannotBeParkedIsThrownSoTheQueueRetries()
    {
        var (processor, message, _) = Create(
            new TargetRejectedException(TargetFailure.Rejected, "ADO answered 400."),
            parkingFails: true);

        await Assert.ThrowsAsync<TargetRejectedException>(() => processor.ProcessAsync(message, CancellationToken.None));
    }

    [Fact]
    public async Task ATransientFailureIsStillThrownForTheQueueToRetry()
    {
        var (processor, message, parking) = Create(new HttpRequestException("503"));

        await Assert.ThrowsAsync<HttpRequestException>(() => processor.ProcessAsync(message, CancellationToken.None));
        Assert.Empty(parking.Parked);
    }
}
