using System.Text.Json;
using JiraAdoSync.Core.Model;

namespace JiraAdoSync.Core.Jira;

/// <summary>A Jira issue change, ready for the sync engine.</summary>
public sealed record JiraIssueChange(string ProjectKey, string IssueKey, SyncEvent Event);

/// <summary>
/// Parses Jira Cloud webhook payloads for issue created and updated events.
/// Returns null for other events, so the caller can acknowledge and ignore them.
/// Throws <see cref="JsonException"/> only if the body is not JSON at all.
/// </summary>
public static class JiraWebhookParser
{
    private static readonly string[] SupportedEvents = { "jira:issue_created", "jira:issue_updated" };
    private static readonly long MinMillis = DateTimeOffset.MinValue.ToUnixTimeMilliseconds();
    private static readonly long MaxMillis = DateTimeOffset.MaxValue.ToUnixTimeMilliseconds();

    /// <param name="json">Raw webhook body.</param>
    /// <param name="serviceAccountId">accountId of the sync's own Jira service account. Its changes are echoes.</param>
    public static JiraIssueChange? Parse(string json, string serviceAccountId)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var webhookEvent = JsonHelpers.GetString(root, "webhookEvent");
        if (webhookEvent is null || Array.IndexOf(SupportedEvents, webhookEvent) < 0)
        {
            return null;
        }

        if (!JsonHelpers.TryGetObject(root, "issue", out var issue)
            || !JsonHelpers.TryGetObject(issue, "fields", out var fields))
        {
            return null;
        }

        var issueKey = JsonHelpers.GetString(issue, "key");
        if (issueKey is null)
        {
            return null;
        }

        // Jira always sends a millisecond timestamp for webhooks. Without it, last-write-wins cannot work.
        var millis = JsonHelpers.GetLong(root, "timestamp");
        if (millis is null || millis < MinMillis || millis > MaxMillis)
        {
            return null;
        }

        var projectKey = JsonHelpers.TryGetObject(fields, "project", out var project)
            ? JsonHelpers.GetString(project, "key")
            : null;
        projectKey ??= issueKey.Split('-')[0];

        // The actor may be missing (e.g. for automation-triggered updates). Then the echo check
        // cannot match, and the hash check in the engine prevents the loop instead.
        var actorId = JsonHelpers.TryGetObject(root, "user", out var user)
            ? JsonHelpers.GetString(user, "accountId")
            : null;
        var changedByService = actorId is not null
            && string.Equals(actorId, serviceAccountId, StringComparison.Ordinal);

        // Jira sends null for an empty description: it is known to be empty. A missing property leaves it unknown.
        string? description = null;
        if (fields.TryGetProperty("description", out var descriptionNode))
        {
            description = descriptionNode.ValueKind == JsonValueKind.Null
                ? string.Empty
                : AdfText.ToPlainText(descriptionNode);
        }

        var status = JsonHelpers.TryGetObject(fields, "status", out var statusNode)
            ? JsonHelpers.GetString(statusNode, "name")
            : null;

        var issueType = JsonHelpers.TryGetObject(fields, "issuetype", out var issueTypeNode)
            ? JsonHelpers.GetString(issueTypeNode, "name")
            : null;

        // Assignee is not synced yet. It needs a user mapping between Jira accountIds and ADO identities.
        var evt = new SyncEvent(
            Source: Side.Jira,
            ChangedByServiceIdentity: changedByService,
            ChangedAt: DateTimeOffset.FromUnixTimeMilliseconds(millis.Value),
            Title: JsonHelpers.NonBlank(JsonHelpers.GetString(fields, "summary")),
            Description: description,
            Status: status,
            Assignee: null)
        {
            Labels = Labels(fields),
            MovedFromKey = MovedFromKey(root, issueKey),
            IssueType = issueType,
        };

        return new JiraIssueChange(projectKey, issueKey, evt);
    }

    /// <summary>The string entries of <c>fields.labels</c>. Anything else in the array, or no array, is ignored.</summary>
    private static string[] Labels(JsonElement fields)
    {
        if (!fields.TryGetProperty("labels", out var labels) || labels.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return labels.EnumerateArray()
            .Where(label => label.ValueKind == JsonValueKind.String)
            .Select(label => label.GetString()!)
            .ToArray();
    }

    /// <summary>
    /// The key the issue had before a move to another project (#42): the changelog of the delivery then has an item
    /// <c>Key</c> from the old to the new key. Null when the issue was not moved.
    /// </summary>
    private static string? MovedFromKey(JsonElement root, string issueKey)
    {
        if (!JsonHelpers.TryGetObject(root, "changelog", out var changelog)
            || !changelog.TryGetProperty("items", out var items)
            || items.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var item in items.EnumerateArray())
        {
            if (string.Equals(JsonHelpers.GetString(item, "field"), "Key", StringComparison.OrdinalIgnoreCase)
                && JsonHelpers.GetString(item, "fromString") is { Length: > 0 } oldKey
                && !string.Equals(oldKey, issueKey, StringComparison.Ordinal))
            {
                return oldKey;
            }
        }

        return null;
    }
}
