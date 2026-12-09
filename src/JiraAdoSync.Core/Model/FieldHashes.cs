namespace JiraAdoSync.Core.Model;

/// <summary>
/// Hashes of the single synced fields at the last sync (#28). They tell which fields changed since then, so that only
/// those are written. The status is the Jira status name; the assignee is not synced and has no hash.
/// </summary>
/// <param name="Title">SHA-256 of the title.</param>
/// <param name="Description">SHA-256 of the description.</param>
/// <param name="Status">SHA-256 of the Jira status name.</param>
public sealed record FieldHashes(string Title, string Description, string Status);
