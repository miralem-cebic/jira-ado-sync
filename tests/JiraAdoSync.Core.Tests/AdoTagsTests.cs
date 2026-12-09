using JiraAdoSync.Core.Ado;

namespace JiraAdoSync.Core.Tests;

/// <summary>A work item belongs to a Jira issue only when it carries exactly its tag, not one that starts with it (#37).</summary>
public class AdoTagsTests
{
    [Theory]
    [InlineData("jira:PROJ-1", true)]
    [InlineData("sync; jira:PROJ-1; backend", true)]
    [InlineData("JIRA:proj-1", true)]
    [InlineData("jira:PROJ-10", false)]
    [InlineData("jira:PROJ-1x; jira:PROJ-11", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void TheTagMustMatchAWholeTag(string? tags, bool expected)
    {
        Assert.Equal(expected, AdoTags.Contains(tags, AdoTags.ForJiraIssue("PROJ-1")));
    }
}
