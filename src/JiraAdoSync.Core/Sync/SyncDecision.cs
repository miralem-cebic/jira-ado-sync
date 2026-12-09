using System.Diagnostics.CodeAnalysis;
using JiraAdoSync.Core.Model;

namespace JiraAdoSync.Core.Sync;

/// <summary>Why the engine decided not to write to the target.</summary>
public enum SkipReason
{
    /// <summary>The change was made by the sync identity itself.</summary>
    EchoSuppressed,

    /// <summary>The synced field set equals the last synced state.</summary>
    NoChange,

    /// <summary>The source status has no mapping. The change is not synced.</summary>
    UnmappedStatus,

    /// <summary>The event is older than the last applied change (last write wins).</summary>
    StaleEvent,

    /// <summary>The item has no stored pair, and the mapping does not create one for it (ADR 0013).</summary>
    NotLinked,

    /// <summary>The Jira issue asks for a work item, but its issue type has no ADO work item type (ADR 0013).</summary>
    UnmappedIssueType,
}

/// <summary>Result of <see cref="SyncEngine.Decide"/>: either <see cref="Skip"/> or <see cref="Apply"/>, nothing else.</summary>
[SuppressMessage(
    "Design",
    "CA1034:Nested types should not be visible",
    Justification = "Closed union: only nested types can call the private constructor, so no other case can exist.")]
public abstract record SyncDecision
{
    private SyncDecision() { }

    /// <summary>Nothing is written to the target.</summary>
    /// <param name="Reason">Why the change is not synced.</param>
    public sealed record Skip(SkipReason Reason) : SyncDecision
    {
        /// <summary>
        /// For <see cref="SkipReason.NoChange"/>: the time of an event newer than anything the pair has seen from its side,
        /// to store as that side's seen time (#77). Null when nothing needs storing.
        /// </summary>
        public DateTimeOffset? SeenAt { get; init; }
    }

    /// <summary>
    /// The target must be written with <see cref="Item"/>: the fields that changed since the last sync, the others null
    /// (#28). <see cref="Hash"/> and <see cref="FieldHashes"/> describe the whole item and become the new stored state.
    /// </summary>
    /// <param name="Item">The field values to write to the target. A null field is left unchanged.</param>
    /// <param name="Hash">Hash of the whole item, to store as the last synced hash once the write succeeded.</param>
    /// <param name="FieldHashes">The hash of each field of the whole item, stored with <paramref name="Hash"/>.</param>
    public sealed record Apply(CanonicalItem Item, string Hash, FieldHashes FieldHashes) : SyncDecision
    {
        /// <summary>The Jira status of the pair after this sync, to store with it (#36).</summary>
        public string? LastJiraStatus { get; init; }
    }

    /// <summary>
    /// The Jira issue has no pair and asks for one: the ADO work item must be created with <see cref="Item"/>
    /// (ADR 0013). <see cref="Hash"/> becomes the last synced hash of the new pair.
    /// </summary>
    /// <param name="Item">The field values of the new work item.</param>
    /// <param name="Hash">Hash of <paramref name="Item"/>.</param>
    /// <param name="WorkItemType">The ADO work item type, from the issue type of the Jira issue.</param>
    public sealed record Create(CanonicalItem Item, string Hash, string WorkItemType) : SyncDecision
    {
        /// <summary>The Jira status of the new pair, to store with it (#36).</summary>
        public string? LastJiraStatus { get; init; }
    }
}
