using System.Text;
using JiraAdoSync.Core.Delivery;
using JiraAdoSync.Core.Model;

namespace JiraAdoSync.Azure.Tests;

/// <summary>
/// An ADO delivery carries its credentials in a header, so it is rejected before up to 2 MiB of body are read (#43). A
/// Jira delivery is signed over the body, so it has to be read first.
/// </summary>
public class CredentialsBeforeBodyTests
{
    private const string AdoUpdate = "{\"eventType\":\"workitem.updated\",\"resource\":{\"workItemId\":42}}";

    private static WebhookReceiver Receiver() =>
        new(new WebhookSecrets("jira-secret", "hook-user", "hook-password"), new RecordingRawStore(), new RecordingDispatcher());

    private static string Basic(string user, string password) =>
        "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + password));

    [Theory]
    [InlineData(null)]
    [InlineData("Basic aG9vay11c2VyOndyb25n")]
    [InlineData("Bearer token")]
    public async Task AnAdoDeliveryWithoutTheRightCredentialsIsRejectedBeforeItsBodyIsRead(string? authorization)
    {
        var stream = new MemoryStream(Encoding.UTF8.GetBytes(AdoUpdate));

        var answer = await WebhookDelivery.HandleAsync(
            stream, stream.Length, Side.Ado, null, authorization, Receiver(), TestContext.Current.CancellationToken);

        Assert.Equal(401, answer.StatusCode);
        Assert.Equal(0, stream.Position);
    }

    [Fact]
    public async Task AnAdoDeliveryWithTheRightCredentialsIsReadAndAccepted()
    {
        var stream = new MemoryStream(Encoding.UTF8.GetBytes(AdoUpdate));

        var answer = await WebhookDelivery.HandleAsync(
            stream, stream.Length, Side.Ado, null, Basic("hook-user", "hook-password"), Receiver(), TestContext.Current.CancellationToken);

        Assert.Equal(202, answer.StatusCode);
    }

    [Fact]
    public async Task AnUnsignedJiraDeliveryIsStillRejected()
    {
        var stream = new MemoryStream(Encoding.UTF8.GetBytes("{}"));

        var answer = await WebhookDelivery.HandleAsync(
            stream, stream.Length, Side.Jira, null, null, Receiver(), TestContext.Current.CancellationToken);

        Assert.Equal(401, answer.StatusCode);
    }
}
