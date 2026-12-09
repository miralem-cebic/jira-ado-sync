using System.Net;
using System.Text.Json.Nodes;
using JiraAdoSync.Core.Config;
using JiraAdoSync.Core.Model;
using static JiraAdoSync.Adapters.Tests.StubHttpHandler;

namespace JiraAdoSync.Adapters.Tests;

public class AdoClientTests
{
    private static (AdoClient Client, StubHttpHandler Stub) Create()
    {
        var stub = new StubHttpHandler();
        var http = new HttpClient(stub) { BaseAddress = new Uri("https://dev.example.test/") };
        return (new AdoClient(http, new AdoClientOptions(new Uri("https://jira.example.test"), "svc-ado")), stub);
    }

    private static ProjectMapping Mapping(string adoProject = "Project") => new()
    {
        Id = "proj",
        JiraProject = "PROJ",
        AdoProject = adoProject,
        AreaPath = "Project\\Team",
        StatusMap = new Dictionary<string, string>
        {
            ["In Progress"] = "Active",
            ["Done"] = "Closed",
        },
    };

    [Fact]
    public async Task PatchCarriesTheRevisionThatWasReadFirst()
    {
        var (client, stub) = Create();
        stub.Enqueue(Reply(HttpStatusCode.OK, "{\"id\":42,\"rev\":7}"));
        stub.Enqueue(Reply(HttpStatusCode.OK, "{}"));

        await client.ApplyAsync("42", new CanonicalItem("Title", null, "In Progress", null), Mapping(), DateTimeOffset.UnixEpoch, CancellationToken.None);

        Assert.Equal(2, stub.Requests.Count);
        var read = stub.Requests[0];
        Assert.Equal(HttpMethod.Get, read.Method);
        Assert.Equal("/Project/_apis/wit/workitems/42?api-version=7.1", read.PathAndQuery);

        var patch = stub.Requests[1];
        Assert.Equal(HttpMethod.Patch, patch.Method);
        Assert.Equal("/Project/_apis/wit/workitems/42?api-version=7.1", patch.PathAndQuery);
        Assert.Equal("application/json-patch+json", patch.ContentType);

        var operations = JsonNode.Parse(patch.Body!)!.AsArray();
        Assert.Equal("test", operations[0]!["op"]!.GetValue<string>());
        Assert.Equal("/rev", operations[0]!["path"]!.GetValue<string>());
        Assert.Equal(7, operations[0]!["value"]!.GetValue<int>());
        Assert.Contains(operations, operation =>
            operation!["path"]!.GetValue<string>() == "/fields/System.State"
            && operation["value"]!.GetValue<string>() == "Active");
    }

    [Fact]
    public async Task ProjectNameIsEscapedInThePath()
    {
        var (client, stub) = Create();
        stub.Enqueue(Reply(HttpStatusCode.OK, "{\"id\":42,\"rev\":1}"));
        stub.Enqueue(Reply(HttpStatusCode.OK, "{}"));

        await client.ApplyAsync("42", new CanonicalItem("Title", null, null, null), Mapping("My Project"), DateTimeOffset.UnixEpoch, CancellationToken.None);

        Assert.Equal("/My%20Project/_apis/wit/workitems/42?api-version=7.1", stub.Requests[0].PathAndQuery);
    }

    [Fact]
    public async Task ItemWithoutAnyFieldSendsNothing()
    {
        var (client, stub) = Create();

        await client.ApplyAsync("42", new CanonicalItem(null, null, null, null), Mapping(), DateTimeOffset.UnixEpoch, CancellationToken.None);

        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task RejectedPatchThrowsSoTheQueueRetries()
    {
        var (client, stub) = Create();
        stub.Enqueue(Reply(HttpStatusCode.OK, "{\"id\":42,\"rev\":7}"));
        stub.Enqueue(Reply(HttpStatusCode.Conflict));

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.ApplyAsync("42", new CanonicalItem("Title", null, null, null), Mapping(), DateTimeOffset.UnixEpoch, CancellationToken.None));
    }

    [Fact]
    public async Task CreatePostsTheWorkItemTypeAndReturnsTheNewId()
    {
        var (client, stub) = Create();
        stub.Enqueue(Reply(HttpStatusCode.OK, "{\"id\":101,\"rev\":1}"));

        var id = await client.CreateAsync(
            "PROJ-7",
            "User Story",
            new CanonicalItem("Login bug", null, "In Progress", null),
            Mapping(),
            CancellationToken.None);

        Assert.Equal("101", id);
        var request = Assert.Single(stub.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/Project/_apis/wit/workitems/$User%20Story?api-version=7.1", request.PathAndQuery);
        Assert.Equal("application/json-patch+json", request.ContentType);

        var link = JsonNode.Parse(request.Body!)!.AsArray()
            .Single(operation => operation!["path"]!.GetValue<string>() == "/relations/-")!["value"]!;
        Assert.Equal("https://jira.example.test/browse/PROJ-7", link["url"]!.GetValue<string>());
    }

    [Fact]
    public async Task RejectedCreateIsParkedNotRetried()
    {
        var (client, stub) = Create();
        stub.Enqueue(Reply(HttpStatusCode.BadRequest));

        await Assert.ThrowsAsync<JiraAdoSync.Core.Ports.TargetRejectedException>(() => client.CreateAsync(
            "PROJ-7", "User Story", new CanonicalItem("Title", null, null, null), Mapping(), CancellationToken.None));
    }

    [Fact]
    public async Task FindCreatedReturnsTheLowestTaggedWorkItem()
    {
        var (client, stub) = Create();
        stub.Enqueue(Reply(HttpStatusCode.OK, "{\"workItems\":[{\"id\":205,\"url\":\"u\"},{\"id\":101,\"url\":\"u\"}]}"));
        stub.Enqueue(Reply(HttpStatusCode.OK,
            "{\"value\":[{\"id\":205,\"fields\":{\"System.Tags\":\"jira:PROJ-7\"}},{\"id\":101,\"fields\":{\"System.Tags\":\"jira:PROJ-7\"}}]}"));

        var id = await client.FindCreatedAsync("PROJ-7", Mapping(), CancellationToken.None);

        Assert.Equal("101", id);
        Assert.Equal(2, stub.Requests.Count);
        var request = stub.Requests[0];
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/Project/_apis/wit/wiql?api-version=7.1", request.PathAndQuery);
        Assert.Equal("application/json", request.ContentType);
        Assert.Contains("jira:PROJ-7", JsonNode.Parse(request.Body!)!["query"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task FindCreatedKeepsOnlyAWorkItemWithExactlyTheTag()
    {
        // The tag search may match jira:PROJ-10 for jira:PROJ-1: only an exact tag is adopted (#37).
        var (client, stub) = Create();
        stub.Enqueue(Reply(HttpStatusCode.OK, "{\"workItems\":[{\"id\":7},{\"id\":9}]}"));
        stub.Enqueue(Reply(HttpStatusCode.OK,
            "{\"value\":[{\"id\":7,\"fields\":{\"System.Tags\":\"jira:PROJ-10\"}},{\"id\":9,\"fields\":{\"System.Tags\":\"sync; jira:PROJ-1\"}}]}"));

        var id = await client.FindCreatedAsync("PROJ-1", Mapping(), CancellationToken.None);

        Assert.Equal("9", id);
        Assert.EndsWith("/Project/_apis/wit/workitems?ids=7,9&fields=System.Tags&api-version=7.1", stub.Requests[1].PathAndQuery, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FindCreatedFindsNothingWhenNoWorkItemCarriesExactlyTheTag()
    {
        var (client, stub) = Create();
        stub.Enqueue(Reply(HttpStatusCode.OK, "{\"workItems\":[{\"id\":7}]}"));
        stub.Enqueue(Reply(HttpStatusCode.OK, "{\"value\":[{\"id\":7,\"fields\":{\"System.Tags\":\"jira:PROJ-10\"}}]}"));

        Assert.Null(await client.FindCreatedAsync("PROJ-1", Mapping(), CancellationToken.None));
    }

    [Fact]
    public async Task FindCreatedReturnsNullWhenNoWorkItemCarriesTheTag()
    {
        var (client, stub) = Create();
        stub.Enqueue(Reply(HttpStatusCode.OK, "{\"workItems\":[]}"));

        Assert.Null(await client.FindCreatedAsync("PROJ-7", Mapping(), CancellationToken.None));
    }

    [Fact]
    public async Task DeleteMovesTheWorkItemToTheRecycleBin()
    {
        var (client, stub) = Create();
        stub.Enqueue(Reply(HttpStatusCode.OK, "{}"));

        await client.DeleteAsync("102", Mapping(), CancellationToken.None);

        var request = Assert.Single(stub.Requests);
        Assert.Equal(HttpMethod.Delete, request.Method);
        Assert.Equal("/Project/_apis/wit/workitems/102?api-version=7.1", request.PathAndQuery);
    }
}
