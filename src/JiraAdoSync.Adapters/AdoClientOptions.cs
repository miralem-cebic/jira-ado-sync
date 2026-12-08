namespace JiraAdoSync.Adapters;

/// <summary>Settings of <see cref="AdoClient"/> that do not come from the HTTP client.</summary>
/// <param name="JiraSiteUrl">The Jira site, for the link from a new work item to its Jira issue (ADR 0013).</param>
public sealed record AdoClientOptions(Uri JiraSiteUrl);
