using System.Globalization;
using System.Text.Json;
using JiraAdoSync.Core.Model;

namespace JiraAdoSync.Core.Ado;

/// <summary>
/// Reads the updates of an Azure DevOps work item, from GET {project}/_apis/wit/workItems/{id}/updates. Pure function,
/// no HTTP. An unexpected shape gives no change, so the write goes ahead as before.
/// </summary>
public static class AdoUpdates
{
    /// <summary>
    /// The synced fields (System.Title, System.Description, System.State) that an identity other than the sync's changed
    /// after <paramref name="after"/> (#27). The time of an update is its System.ChangedDate; revisedDate is when the
    /// revision was replaced, not when it was made. Changes of other fields do not count.
    /// </summary>
    /// <param name="updatesJson">The updates of the work item.</param>
    /// <param name="after">The time of the change that is about to be written.</param>
    /// <param name="serviceIdentity">The unique name of the identity the sync writes as.</param>
    public static SyncedFields FieldsChangedAfter(string updatesJson, DateTimeOffset after, string serviceIdentity)
    {
        using var doc = JsonDocument.Parse(updatesJson);
        var changed = SyncedFields.None;

        if (doc.RootElement.ValueKind != JsonValueKind.Object
            || !doc.RootElement.TryGetProperty("value", out var updates)
            || updates.ValueKind != JsonValueKind.Array)
        {
            return changed;
        }

        foreach (var update in updates.EnumerateArray())
        {
            if (!JsonHelpers.TryGetObject(update, "fields", out var fields)
                || ChangedAt(fields) is not { } changedAt
                || changedAt <= after
                || IsService(update, serviceIdentity))
            {
                continue;
            }

            foreach (var field in fields.EnumerateObject())
            {
                changed |= field.Name switch
                {
                    "System.Title" => SyncedFields.Title,
                    "System.Description" => SyncedFields.Description,
                    "System.State" => SyncedFields.Status,
                    _ => SyncedFields.None,
                };
            }
        }

        return changed;
    }

    private static DateTimeOffset? ChangedAt(JsonElement fields) =>
        JsonHelpers.TryGetObject(fields, "System.ChangedDate", out var changedDate)
        && JsonHelpers.GetString(changedDate, "newValue") is { } text
        && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
            ? time
            : null;

    private static bool IsService(JsonElement update, string serviceIdentity) =>
        update.TryGetProperty("revisedBy", out var revisedBy)
        && string.Equals(AdoIdentity.UniqueName(revisedBy), serviceIdentity, StringComparison.OrdinalIgnoreCase);
}
