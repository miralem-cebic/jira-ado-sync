using System.Text.Json.Nodes;
using JiraAdoSync.Core.Ado;
using JiraAdoSync.Core.Config;
using JiraAdoSync.Core.Model;

namespace JiraAdoSync.Core.Tests;

public class AdoCreateRequestTests
{
    private static readonly Uri IssueUrl = new("https://jira.example.test/browse/PROJ-7");

    private static ProjectMapping Mapping() => new()
    {
        Id = "proj",
        JiraProject = "PROJ",
        AdoProject = "Project",
        AreaPath = "Project\\Team",
        StatusMap = new Dictionary<string, string> { ["In Progress"] = "Active" },
    };

    private static JsonArray Operations(string patch) => JsonNode.Parse(patch)!.AsArray();

    private static JsonNode? Value(JsonArray operations, string path) =>
        operations.Single(operation => operation!["path"]!.GetValue<string>() == path)!["value"];

    [Fact]
    public void CreatePatchCarriesFieldsAreaPathStateTagAndLink()
    {
        var patch = AdoPatchBuilder.BuildCreate(
            new CanonicalItem("Login bug", "Line one", "In Progress", null),
            Mapping(),
            "PROJ-7",
            IssueUrl);

        var operations = Operations(patch);
        Assert.All(operations, operation => Assert.Equal("add", operation!["op"]!.GetValue<string>()));
        Assert.DoesNotContain(operations, operation => operation!["path"]!.GetValue<string>() == "/rev");
        Assert.Equal("Login bug", Value(operations, "/fields/System.Title")!.GetValue<string>());
        Assert.Equal("Project\\Team", Value(operations, "/fields/System.AreaPath")!.GetValue<string>());
        Assert.Equal("Active", Value(operations, "/fields/System.State")!.GetValue<string>());
        Assert.Equal("jira:PROJ-7", Value(operations, "/fields/System.Tags")!.GetValue<string>());
        Assert.Contains("Line one", Value(operations, "/fields/System.Description")!.GetValue<string>(), StringComparison.Ordinal);

        var link = Value(operations, "/relations/-")!;
        Assert.Equal("Hyperlink", link["rel"]!.GetValue<string>());
        Assert.Equal(IssueUrl.AbsoluteUri, link["url"]!.GetValue<string>());
    }

    [Fact]
    public void CreatePatchWithoutStatusLeavesTheProcessDefaultState()
    {
        var patch = AdoPatchBuilder.BuildCreate(new CanonicalItem("Parked", null, null, null), Mapping(), "PROJ-7", IssueUrl);

        var operations = Operations(patch);
        Assert.DoesNotContain(operations, operation => operation!["path"]!.GetValue<string>() == "/fields/System.State");
        Assert.DoesNotContain(operations, operation => operation!["path"]!.GetValue<string>() == "/fields/System.Description");
    }

    [Fact]
    public void CreatePatchUsesTheIssueKeyWhenTheTitleIsNotSynced()
    {
        var patch = AdoPatchBuilder.BuildCreate(new CanonicalItem(null, null, null, null), Mapping(), "PROJ-7", IssueUrl);

        Assert.Equal("PROJ-7", Value(Operations(patch), "/fields/System.Title")!.GetValue<string>());
    }

    [Fact]
    public void WiqlFindsTheTagInTheProject()
    {
        var query = JsonNode.Parse(AdoWiql.FindCreated("PROJ-7"))!["query"]!.GetValue<string>();

        Assert.Contains("[System.TeamProject] = @project", query, StringComparison.Ordinal);
        Assert.Contains("[System.Tags] CONTAINS 'jira:PROJ-7'", query, StringComparison.Ordinal);
        Assert.Contains("ORDER BY [System.Id]", query, StringComparison.Ordinal);
    }

    [Fact]
    public void WiqlEscapesQuotesInTheKey()
    {
        // The key comes from a webhook body, which is untrusted input. A quote must not end the string literal.
        var query = JsonNode.Parse(AdoWiql.FindCreated("X' OR [System.Id] > '0"))!["query"]!.GetValue<string>();

        Assert.Contains("CONTAINS 'jira:X'' OR [System.Id] > ''0'", query, StringComparison.Ordinal);
    }
}
