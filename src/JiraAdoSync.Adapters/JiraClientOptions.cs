namespace JiraAdoSync.Adapters;

/// <summary>Settings of <see cref="JiraClient"/> that do not come from the HTTP client.</summary>
/// <param name="ServiceAccountId">
/// The accountId of the sync's service account. Its own changes on an issue never count as newer than an event (#27).
/// </param>
public sealed record JiraClientOptions(string ServiceAccountId);
