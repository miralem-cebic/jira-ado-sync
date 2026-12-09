using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using JiraAdoSync.Core.Model;

namespace JiraAdoSync.Core.Jira;

/// <summary>
/// Reads the changelog of a Jira issue, from GET /rest/api/3/issue/{key}?expand=changelog. Pure function, no HTTP. An
/// unexpected shape gives no change, so the write goes ahead as before.
/// </summary>
public static partial class JiraChangelog
{
    /// <summary>
    /// The synced fields (summary, description, status) that someone other than the service account changed after
    /// <paramref name="after"/> (#27). Changes of other fields do not count.
    /// </summary>
    /// <param name="issueJson">The issue with its changelog.</param>
    /// <param name="after">The time of the change that is about to be written.</param>
    /// <param name="serviceAccountId">The accountId of the sync's own service account.</param>
    public static SyncedFields FieldsChangedAfter(string issueJson, DateTimeOffset after, string serviceAccountId)
    {
        using var doc = JsonDocument.Parse(issueJson);
        var changed = SyncedFields.None;

        if (!JsonHelpers.TryGetObject(doc.RootElement, "changelog", out var changelog)
            || !changelog.TryGetProperty("histories", out var histories)
            || histories.ValueKind != JsonValueKind.Array)
        {
            return changed;
        }

        foreach (var history in histories.EnumerateArray())
        {
            var author = JsonHelpers.TryGetObject(history, "author", out var authorNode)
                ? JsonHelpers.GetString(authorNode, "accountId")
                : null;
            if (string.Equals(author, serviceAccountId, StringComparison.Ordinal)
                || ParseTime(JsonHelpers.GetString(history, "created")) is not { } created
                || created <= after
                || !history.TryGetProperty("items", out var items)
                || items.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var item in items.EnumerateArray())
            {
                changed |= (JsonHelpers.GetString(item, "fieldId") ?? JsonHelpers.GetString(item, "field")) switch
                {
                    "summary" => SyncedFields.Title,
                    "description" => SyncedFields.Description,
                    "status" => SyncedFields.Status,
                    _ => SyncedFields.None,
                };
            }
        }

        return changed;
    }

    /// <summary>Parses Jira's "2026-01-01T10:10:00.000+0000"; the offset has no colon, which .NET wants.</summary>
    private static DateTimeOffset? ParseTime(string? text)
    {
        if (text is null)
        {
            return null;
        }

        var normalised = OffsetWithoutColon().Replace(text, "$1:$2");
        return DateTimeOffset.TryParse(normalised, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
            ? time
            : null;
    }

    [GeneratedRegex(@"([+-]\d{2})(\d{2})$")]
    private static partial Regex OffsetWithoutColon();
}
