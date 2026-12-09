using System.Net;
using System.Text.Json;
using JiraAdoSync.Core.Config;
using JiraAdoSync.Core.Model;
using static JiraAdoSync.Adapters.Tests.StubHttpHandler;

namespace JiraAdoSync.Adapters.Tests;

/// <summary>
/// The clients read the target's recent history and leave out a field that someone else changed after the event (#27).
/// </summary>
public class TargetFreshnessClientTests
{
    private static readonly DateTimeOffset EventTime = new(2026, 1, 1, 10, 5, 0, TimeSpan.Zero);

    private static readonly ProjectMapping Mapping = new()
    {
        Id = "proj",
        JiraProject = "PROJ",
        AdoProject = "Project",
        AreaPath = "Project",
        StatusMap = new Dictionary<string, string> { ["Done"] = "Closed" },
    };

    private static readonly CanonicalItem TitleAndText = new("From Jira", "Text from Jira", null, null);

    private static string AdoUpdates(string revisedBy) => $$"""
    { "count": 1, "value": [ { "rev": 8, "revisedBy": { "uniqueName": "{{revisedBy}}" },
      "fields": { "System.Title": { "newValue": "From ADO" }, "System.ChangedDate": { "newValue": "2026-01-01T10:10:00Z" } } } ] }
    """;

    private static string JiraIssue(string author) => $$"""
    { "fields": { "status": { "name": "To Do" } },
      "changelog": { "histories": [ { "author": { "accountId": "{{author}}" }, "created": "2026-01-01T10:10:00.000+0000",
        "items": [ { "field": "summary", "fieldId": "summary" } ] } ] } }
    """;

    private static (AdoClient Client, StubHttpHandler Stub) Ado()
    {
        var stub = new StubHttpHandler();
        var http = new HttpClient(stub) { BaseAddress = new Uri("https://dev.azure.com/org/") };
        return (new AdoClient(http, new AdoClientOptions(new Uri("https://example.atlassian.net/"), "svc-ado")), stub);
    }

    private static (JiraClient Client, StubHttpHandler Stub) Jira()
    {
        var stub = new StubHttpHandler();
        var http = new HttpClient(stub) { BaseAddress = new Uri("https://example.atlassian.net/") };
        return (new JiraClient(http, new JiraClientOptions("svc")), stub);
    }

    private static string[] PatchedPaths(CapturedRequest request) =>
        JsonElement.Parse(request.Body!).EnumerateArray().Select(op => op.GetProperty("path").GetString()!).ToArray();

    [Fact]
    public async Task ATitleChangedOnTheWorkItemAfterTheEventIsNotOverwritten()
    {
        var (client, stub) = Ado();
        stub.Enqueue(Reply(HttpStatusCode.OK, "{\"id\":42,\"rev\":8,\"fields\":{\"System.ChangedDate\":\"2026-01-01T10:10:00Z\"}}"));
        stub.Enqueue(Reply(HttpStatusCode.OK, AdoUpdates("someone@example.test")));
        stub.Enqueue(Reply(HttpStatusCode.OK));

        await client.ApplyAsync("42", TitleAndText, Mapping, EventTime, CancellationToken.None);

        Assert.Contains("/updates", stub.Requests[1].PathAndQuery, StringComparison.Ordinal);
        var paths = PatchedPaths(stub.Requests[2]);
        Assert.Contains("/fields/System.Description", paths);
        Assert.DoesNotContain("/fields/System.Title", paths);
    }

    [Fact]
    public async Task AWorkItemThatDidNotChangeAfterTheEventIsWrittenWithoutReadingItsUpdates()
    {
        var (client, stub) = Ado();
        stub.Enqueue(Reply(HttpStatusCode.OK, "{\"id\":42,\"rev\":8,\"fields\":{\"System.ChangedDate\":\"2026-01-01T10:00:00Z\"}}"));
        stub.Enqueue(Reply(HttpStatusCode.OK));

        await client.ApplyAsync("42", TitleAndText, Mapping, EventTime, CancellationToken.None);

        Assert.Equal([HttpMethod.Get, HttpMethod.Patch], stub.Requests.Select(request => request.Method));
        Assert.Contains("/fields/System.Title", PatchedPaths(stub.Requests[1]));
    }

    [Fact]
    public async Task NothingIsWrittenWhenEveryFieldIsNewerOnTheWorkItem()
    {
        var (client, stub) = Ado();
        stub.Enqueue(Reply(HttpStatusCode.OK, "{\"id\":42,\"rev\":8,\"fields\":{\"System.ChangedDate\":\"2026-01-01T10:10:00Z\"}}"));
        stub.Enqueue(Reply(HttpStatusCode.OK, AdoUpdates("someone@example.test")));

        await client.ApplyAsync("42", new CanonicalItem("From Jira", null, null, null), Mapping, EventTime, CancellationToken.None);

        Assert.DoesNotContain(stub.Requests, request => request.Method == HttpMethod.Patch);
    }

    [Fact]
    public async Task TheSyncsOwnChangeOnTheWorkItemDoesNotBlock()
    {
        var (client, stub) = Ado();
        stub.Enqueue(Reply(HttpStatusCode.OK, "{\"id\":42,\"rev\":8,\"fields\":{\"System.ChangedDate\":\"2026-01-01T10:10:00Z\"}}"));
        stub.Enqueue(Reply(HttpStatusCode.OK, AdoUpdates("svc-ado")));
        stub.Enqueue(Reply(HttpStatusCode.OK));

        await client.ApplyAsync("42", TitleAndText, Mapping, EventTime, CancellationToken.None);

        Assert.Contains("/fields/System.Title", PatchedPaths(stub.Requests[2]));
    }

    [Fact]
    public async Task ASummaryChangedInJiraAfterTheEventIsNotOverwritten()
    {
        var (client, stub) = Jira();
        stub.Enqueue(Reply(HttpStatusCode.OK, JiraIssue("someone")));
        stub.Enqueue(Reply(HttpStatusCode.NoContent));

        await client.ApplyAsync("PROJ-1", TitleAndText, EventTime, CancellationToken.None);

        Assert.Contains("expand=changelog", stub.Requests[0].PathAndQuery, StringComparison.Ordinal);
        var fields = JsonElement.Parse(stub.Requests[1].Body!).GetProperty("fields");
        Assert.False(fields.TryGetProperty("summary", out _));
        Assert.True(fields.TryGetProperty("description", out _));
    }

    [Fact]
    public async Task TheServiceAccountsOwnChangeInJiraDoesNotBlock()
    {
        var (client, stub) = Jira();
        stub.Enqueue(Reply(HttpStatusCode.OK, JiraIssue("svc")));
        stub.Enqueue(Reply(HttpStatusCode.NoContent));

        await client.ApplyAsync("PROJ-1", TitleAndText, EventTime, CancellationToken.None);

        var fields = JsonElement.Parse(stub.Requests[1].Body!).GetProperty("fields");
        Assert.Equal("From Jira", fields.GetProperty("summary").GetString());
    }

    [Fact]
    public async Task AStatusChangeUsesTheStatusFromTheSameRead()
    {
        var (client, stub) = Jira();
        stub.Enqueue(Reply(HttpStatusCode.OK, "{\"fields\":{\"status\":{\"name\":\"To Do\"}}}"));
        stub.Enqueue(Reply(HttpStatusCode.OK, "{\"transitions\":[{\"id\":\"31\",\"to\":{\"name\":\"Done\"}}]}"));
        stub.Enqueue(Reply(HttpStatusCode.NoContent));

        await client.ApplyAsync("PROJ-1", new CanonicalItem(null, null, "Done", null), EventTime, CancellationToken.None);

        Assert.Equal([HttpMethod.Get, HttpMethod.Get, HttpMethod.Post], stub.Requests.Select(request => request.Method));
    }
}
