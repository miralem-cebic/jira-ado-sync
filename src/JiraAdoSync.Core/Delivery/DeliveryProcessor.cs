using System.Text;
using System.Text.Json;
using JiraAdoSync.Core.Ado;
using JiraAdoSync.Core.Config;
using JiraAdoSync.Core.Jira;
using JiraAdoSync.Core.Model;
using JiraAdoSync.Core.Ports;
using JiraAdoSync.Core.Sync;

namespace JiraAdoSync.Core.Delivery;

/// <summary>
/// The processing half of the webhook path (ADR 0004): load the stored body, parse it with the webhook parsers, find the
/// project mapping and run the sync processor. A body that can never succeed is dropped. A failure that can succeed later
/// is thrown, so that the queue retries it.
/// </summary>
public sealed class DeliveryProcessor
{
    private readonly IRawDeliveryStore _store;
    private readonly SyncProcessor _sync;
    private readonly SyncIdentities _identities;
    private readonly IReadOnlyList<ProjectMapping> _mappings;
    private readonly IDeliveryParking _parking;

    /// <param name="store">Keeps the raw bodies.</param>
    /// <param name="sync">Runs the sync for one change.</param>
    /// <param name="identities">The identities the sync writes as, for the echo check.</param>
    /// <param name="mappings">The project mappings from the configuration.</param>
    /// <param name="parking">Puts a delivery that a retry cannot fix into the poison queue at once (#30).</param>
    public DeliveryProcessor(
        IRawDeliveryStore store,
        SyncProcessor sync,
        SyncIdentities identities,
        IReadOnlyList<ProjectMapping> mappings,
        IDeliveryParking parking)
    {
        ArgumentNullException.ThrowIfNull(identities);
        ArgumentException.ThrowIfNullOrEmpty(identities.JiraServiceAccountId);
        ArgumentException.ThrowIfNullOrEmpty(identities.AdoServiceIdentity);

        _store = store ?? throw new ArgumentNullException(nameof(store));
        _sync = sync ?? throw new ArgumentNullException(nameof(sync));
        _identities = identities;
        _mappings = mappings ?? throw new ArgumentNullException(nameof(mappings));
        _parking = parking ?? throw new ArgumentNullException(nameof(parking));
    }

    /// <summary>Processes one queued delivery. Safe to call again for the same message.</summary>
    /// <param name="message">The message the receiver enqueued.</param>
    /// <param name="cancellationToken">Cancels the processing.</param>
    public async Task<DeliveryOutcome> ProcessAsync(DeliveryMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        var body = await _store.LoadAsync(message.BlobName, cancellationToken).ConfigureAwait(false);
        if (body is null)
        {
            return new DeliveryOutcome.Dropped(DropReason.BodyMissing);
        }

        Parsed? parsed;
        try
        {
            parsed = Parse(message.Source, Encoding.UTF8.GetString(body));
        }
        catch (JsonException)
        {
            return new DeliveryOutcome.Dropped(DropReason.NotJson);
        }

        if (parsed is null)
        {
            return new DeliveryOutcome.Dropped(DropReason.UnsupportedEvent);
        }

        var candidates = FindMappings(message.Source, parsed.ProjectName);
        if (candidates.Count == 0)
        {
            return new DeliveryOutcome.Dropped(DropReason.UnmappedProject);
        }

        // Several Jira projects can share one ADO project: the pair that holds the work item decides (#34).
        var mapping = await _sync.MappingForAsync(parsed.Change, candidates, cancellationToken).ConfigureAwait(false);

        // A Jira issue moved from a mapped project takes its pair along or releases it (#42).
        if (parsed.Change.Event.MovedFromKey is { } oldKey
            && FindMappings(Side.Jira, ProjectOf(oldKey)).FirstOrDefault() is { } oldMapping
            && !await _sync.MoveAsync(oldMapping, oldKey, mapping, parsed.Change.SourceItemId, cancellationToken).ConfigureAwait(false))
        {
            return new DeliveryOutcome.RetryLater(parsed.Change.SourceItemId);
        }

        SyncOutcome outcome;
        try
        {
            outcome = await _sync.ProcessAsync(parsed.Change, mapping, cancellationToken).ConfigureAwait(false);
        }
        catch (TargetRejectedException rejected) when (rejected.Failure == TargetFailure.Gone)
        {
            // The item was deleted on the other side: no retry and no replay can write it (#30).
            return new DeliveryOutcome.Dropped(DropReason.TargetGone);
        }
        catch (TargetRejectedException rejected)
        {
            // Retrying cannot fix it, but a fix of the cause and a replay can (#30). If parking fails, the queue retries.
            if (!await _parking.TryParkAsync(message, cancellationToken).ConfigureAwait(false))
            {
                throw;
            }

            return new DeliveryOutcome.Parked(parsed.Change.SourceItemId, rejected.Message);
        }

        return outcome is SyncOutcome.Conflict
            ? new DeliveryOutcome.RetryLater(parsed.Change.SourceItemId)
            : new DeliveryOutcome.Processed(outcome, parsed.Change.SourceItemId);
    }

    /// <summary>Parses the body with the webhook parser of its source. Returns null for an event the parser does not handle.</summary>
    private Parsed? Parse(Side source, string json) => source switch
    {
        Side.Jira => ParseJira(json),
        Side.Ado => ParseAdo(json),
        _ => null,
    };

    private Parsed? ParseJira(string json)
    {
        var change = JiraWebhookParser.Parse(json, _identities.JiraServiceAccountId);
        return change is null
            ? null
            : new Parsed(new SourceChange(Side.Jira, change.IssueKey, change.Event), change.ProjectKey);
    }

    private Parsed? ParseAdo(string json)
    {
        var change = AdoWebhookParser.Parse(json, _identities.AdoServiceIdentity);
        return change is null
            ? null
            : new Parsed(new SourceChange(Side.Ado, change.WorkItemId, change.Event), change.ProjectName);
    }

    /// <summary>The project key of a Jira issue key: the part before the last hyphen.</summary>
    private static string ProjectOf(string issueKey)
    {
        var hyphen = issueKey.LastIndexOf('-');
        return hyphen > 0 ? issueKey[..hyphen] : issueKey;
    }

    /// <summary>The mappings of the change's project: one for a Jira project, one or more for an ADO project (#34).</summary>
    private List<ProjectMapping> FindMappings(Side source, string projectName) => source == Side.Jira
        ? _mappings.Where(mapping => string.Equals(mapping.JiraProject, projectName, StringComparison.Ordinal)).ToList()
        : _mappings.Where(mapping => string.Equals(mapping.AdoProject, projectName, StringComparison.OrdinalIgnoreCase)).ToList();

    private sealed record Parsed(SourceChange Change, string ProjectName);
}
