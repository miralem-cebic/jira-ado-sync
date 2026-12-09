using System.Net;
using JiraAdoSync.Core.Config;
using JiraAdoSync.Core.Model;
using JiraAdoSync.Core.Ports;
using static JiraAdoSync.Adapters.Tests.StubHttpHandler;

namespace JiraAdoSync.Adapters.Tests;

/// <summary>
/// A failed write says why (#47): the error message of Jira or Azure DevOps goes into the exception and from there into
/// the log, bounded, with e-mail addresses removed. A body that is not an error document adds nothing.
/// </summary>
public class RejectionReasonTests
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
        var http = new HttpClient(stub) { BaseAddress = new Uri("https://example.atlassian.net/") };
        return (new JiraClient(http, new JiraClientOptions("svc")), stub);
    }

    private static async Task<Exception> AdoPatchFailsWith(HttpStatusCode status, string body)
    {
        var (client, stub) = Ado();
        stub.Enqueue(Reply(HttpStatusCode.OK, "{\"id\":42,\"rev\":7}"));
        stub.Enqueue(Reply(status, body));
        return await Record.ExceptionAsync(() =>
            client.ApplyAsync("42", Title, Mapping, DateTimeOffset.UnixEpoch, CancellationToken.None)).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The write did not fail.");
    }

    [Fact]
    public async Task TheMessageOfAnAdoRejectionIsKept()
    {
        var error = await AdoPatchFailsWith(
            HttpStatusCode.BadRequest,
            "{\"message\":\"TF401320: Rule Error for field State. Error code: Required, InvalidEmpty.\",\"typeKey\":\"RuleValidationException\"}");

        var rejected = Assert.IsType<TargetRejectedException>(error);
        Assert.Contains("TF401320: Rule Error for field State", rejected.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("typeKey", rejected.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheMessagesOfAJiraRejectionAreKept()
    {
        var (client, stub) = Jira();
        stub.Enqueue(Reply(HttpStatusCode.OK, "{\"fields\":{\"status\":{\"name\":\"To Do\"}}}"));
        stub.Enqueue(Reply(
            HttpStatusCode.BadRequest,
            "{\"errorMessages\":[\"Issue is locked.\"],\"errors\":{\"summary\":\"Field 'summary' cannot be set. It is not on the appropriate screen, or unknown.\"}}"));

        var error = await Assert.ThrowsAsync<TargetRejectedException>(() =>
            client.ApplyAsync("PROJ-1", Title, DateTimeOffset.UnixEpoch, CancellationToken.None));

        Assert.Contains("Issue is locked.", error.Message, StringComparison.Ordinal);
        Assert.Contains("summary: Field 'summary' cannot be set", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EmailAddressesAreRemoved()
    {
        var error = await AdoPatchFailsWith(
            HttpStatusCode.Forbidden,
            "{\"message\":\"TF400813: The user 'someone@example.test' is not authorized to access this resource.\"}");

        Assert.DoesNotContain("someone@example.test", error.Message, StringComparison.Ordinal);
        Assert.Contains("TF400813", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALongMessageIsCut()
    {
        var error = await AdoPatchFailsWith(HttpStatusCode.BadRequest, "{\"message\":\"" + new string('x', 5000) + "\"}");

        Assert.True(error.Message.Length < 500, $"The message has {error.Message.Length} characters.");
    }

    [Fact]
    public async Task ABodyThatIsNotAnErrorDocumentAddsNothing()
    {
        var error = await AdoPatchFailsWith(HttpStatusCode.BadRequest, "<html><body>Bad request for someone@example.test</body></html>");

        Assert.DoesNotContain("html", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("(BadRequest).", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ATransientFailureSaysWhyAndKeepsItsStatus()
    {
        var error = await AdoPatchFailsWith(HttpStatusCode.ServiceUnavailable, "{\"message\":\"The service is in maintenance.\"}");

        var transient = Assert.IsType<HttpRequestException>(error);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, transient.StatusCode);
        Assert.Contains("The service is in maintenance.", transient.Message, StringComparison.Ordinal);
    }
}
