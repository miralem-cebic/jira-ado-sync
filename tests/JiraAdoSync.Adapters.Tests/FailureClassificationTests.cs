using System.Net;
using JiraAdoSync.Core.Config;
using JiraAdoSync.Core.Model;
using JiraAdoSync.Core.Ports;
using static JiraAdoSync.Adapters.Tests.StubHttpHandler;

namespace JiraAdoSync.Adapters.Tests;

/// <summary>
/// The clients tell a failure that a retry cannot fix from one that it can (#30): the item is gone (404, 410), the write
/// is rejected (400, 401, 403, no transition), or the failure is transient and thrown as before.
/// </summary>
public class FailureClassificationTests
{
    private static readonly ProjectMapping Mapping = new()
    {
        Id = "proj",
        JiraProject = "PROJ",
        AdoProject = "Project",
        AreaPath = "Project",
        StatusMap = new Dictionary<string, string> { ["Done"] = "Closed" },
    };

    private static readonly CanonicalItem Title = new("Title", null, null, null);

    private static (AdoClient Client, StubHttpHandler Stub) Ado()
    {
        var stub = new StubHttpHandler();
        var http = new HttpClient(stub) { BaseAddress = new Uri("https://dev.azure.com/org/") };
        return (new AdoClient(http, new AdoClientOptions(new Uri("https://example.atlassian.net/"), "svc-ado")), stub);
    }

    private static (JiraClient Client, StubHttpHandler Stub) Jira()
    {
        var stub = new StubHttpHandler();
        return (new JiraClient(new HttpClient(stub) { BaseAddress = new Uri("https://example.atlassian.net/") }, new JiraClientOptions("svc")), stub);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Gone)]
    public async Task AWorkItemThatIsGoneIsReportedAsGone(HttpStatusCode status)
    {
        var (client, stub) = Ado();
        stub.Enqueue(Reply(status));

        var error = await Assert.ThrowsAsync<TargetRejectedException>(() =>
            client.ApplyAsync("42", Title, Mapping, DateTimeOffset.UnixEpoch, CancellationToken.None));

        Assert.Equal(TargetFailure.Gone, error.Failure);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task ARejectedPatchIsReportedAsRejected(HttpStatusCode status)
    {
        var (client, stub) = Ado();
        stub.Enqueue(Reply(HttpStatusCode.OK, "{\"id\":42,\"rev\":7}"));
        stub.Enqueue(Reply(status));

        var error = await Assert.ThrowsAsync<TargetRejectedException>(() =>
            client.ApplyAsync("42", Title, Mapping, DateTimeOffset.UnixEpoch, CancellationToken.None));

        Assert.Equal(TargetFailure.Rejected, error.Failure);
        Assert.Contains(((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AProjectThatIsNotFoundOnCreateIsRejectedNotGone()
    {
        // A 404 on the project means a wrong configuration, which can be fixed and replayed; nothing is gone.
        var (client, stub) = Ado();
        stub.Enqueue(Reply(HttpStatusCode.NotFound));

        var error = await Assert.ThrowsAsync<TargetRejectedException>(() =>
            client.CreateAsync("PROJ-1", "User Story", Title, Mapping, CancellationToken.None));

        Assert.Equal(TargetFailure.Rejected, error.Failure);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.PreconditionFailed)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task ATransientFailureIsThrownAsBefore(HttpStatusCode status)
    {
        var (client, stub) = Ado();
        stub.Enqueue(Reply(HttpStatusCode.OK, "{\"id\":42,\"rev\":7}"));
        stub.Enqueue(Reply(status));

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.ApplyAsync("42", Title, Mapping, DateTimeOffset.UnixEpoch, CancellationToken.None));
    }

    [Fact]
    public async Task AJiraIssueThatIsGoneIsReportedAsGone()
    {
        var (client, stub) = Jira();
        stub.Enqueue(Reply(HttpStatusCode.NotFound));

        var error = await Assert.ThrowsAsync<TargetRejectedException>(() =>
            client.ApplyAsync("PROJ-1", Title, DateTimeOffset.UnixEpoch, CancellationToken.None));

        Assert.Equal(TargetFailure.Gone, error.Failure);
    }

    [Fact]
    public async Task AnExpiredJiraTokenIsRejected()
    {
        var (client, stub) = Jira();
        stub.Enqueue(Reply(HttpStatusCode.Unauthorized));

        var error = await Assert.ThrowsAsync<TargetRejectedException>(() =>
            client.ApplyAsync("PROJ-1", Title, DateTimeOffset.UnixEpoch, CancellationToken.None));

        Assert.Equal(TargetFailure.Rejected, error.Failure);
    }

    [Fact]
    public async Task AMissingJiraTransitionIsRejected()
    {
        var (client, stub) = Jira();
        stub.Enqueue(Reply(HttpStatusCode.OK, "{\"fields\":{\"status\":{\"name\":\"To Do\"}}}"));
        stub.Enqueue(Reply(HttpStatusCode.OK, "{\"transitions\":[]}"));

        var error = await Assert.ThrowsAsync<TargetRejectedException>(() =>
            client.ApplyAsync("PROJ-1", new CanonicalItem(null, null, "Done", null), DateTimeOffset.UnixEpoch, CancellationToken.None));

        Assert.Equal(TargetFailure.Rejected, error.Failure);
    }
}
