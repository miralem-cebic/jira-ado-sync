using Azure.Data.Tables;
using JiraAdoSync.Core.Model;

namespace JiraAdoSync.Azure;

/// <summary>Maps a <see cref="SyncState"/> to its row in the <c>SyncItems</c> table (DESIGN.md, section 4).</summary>
public static class SyncStateEntity
{
    private const string TitleHash = "TitleHash";
    private const string DescriptionHash = "DescriptionHash";
    private const string StatusHash = "StatusHash";

    /// <summary>The row of a linked pair: the mapping id is the partition key, the Jira issue key the row key.</summary>
    public static TableEntity ToEntity(string mappingId, SyncState state)
    {
        ArgumentException.ThrowIfNullOrEmpty(mappingId);
        ArgumentNullException.ThrowIfNull(state);

        var entity = new TableEntity(mappingId, state.JiraKey)
        {
            ["AdoWorkItemId"] = state.AdoWorkItemId,
            ["LastSyncedHash"] = state.LastSyncedHash,
            ["LastChangedAt"] = state.LastChangedAt,
            ["LastWriter"] = state.LastWriter == Side.Jira ? "jira" : "ado",
        };

        if (state.FieldHashes is { } fields)
        {
            entity[TitleHash] = fields.Title;
            entity[DescriptionHash] = fields.Description;
            entity[StatusHash] = fields.Status;
        }

        return entity;
    }

    /// <summary>Reads the state back from its row. Throws <see cref="InvalidOperationException"/> when a column is missing.</summary>
    public static SyncState ToState(TableEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);

        var changedAt = entity.GetDateTimeOffset("LastChangedAt")
            ?? throw new InvalidOperationException("The SyncItems row has no LastChangedAt.");

        return new SyncState(
            entity.RowKey,
            Required(entity, "AdoWorkItemId"),
            Required(entity, "LastSyncedHash"),
            changedAt,
            Required(entity, "LastWriter") == "jira" ? Side.Jira : Side.Ado)
        {
            FieldHashes = FieldHashesOf(entity),
        };
    }

    /// <summary>The field hashes of a row, or null for a row saved before they existed or with one of them missing (#28).</summary>
    private static FieldHashes? FieldHashesOf(TableEntity entity) =>
        entity.GetString(TitleHash) is { } title
        && entity.GetString(DescriptionHash) is { } description
        && entity.GetString(StatusHash) is { } status
            ? new FieldHashes(title, description, status)
            : null;

    private static string Required(TableEntity entity, string column) =>
        entity.GetString(column) ?? throw new InvalidOperationException($"The SyncItems row has no {column}.");
}
