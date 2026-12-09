using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using JiraAdoSync.Core.Ado;
using JiraAdoSync.Core.Config;
using JiraAdoSync.Core.Model;
using JiraAdoSync.Core.Ports;

namespace JiraAdoSync.Adapters;

/// <summary>
/// Writes to Azure DevOps through the Work Items REST API 7.1. It reads the revision first and sends it in the JSON Patch
/// <c>test</c> operation, so a write that raced another change fails. The host supplies the <see cref="HttpClient"/> with
/// the organization as base address and the identity credentials. Failed writes throw, so the queue retries.
/// </summary>
public sealed class AdoClient : IAdoClient
{
    private const string ApiVersion = "7.1";

    private readonly HttpClient _http;
    private readonly AdoClientOptions _options;

    /// <param name="http">The configured client for the Azure DevOps organization.</param>
    /// <param name="options">The Jira site, for the link from a new work item to its issue.</param>
    public AdoClient(HttpClient http, AdoClientOptions options)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <inheritdoc />
    public async Task ApplyAsync(
        string workItemId,
        CanonicalItem item,
        ProjectMapping mapping,
        DateTimeOffset changedAt,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(workItemId);
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(mapping);

        if (item.Title is null && item.Description is null && item.JiraStatus is null)
        {
            return;
        }

        var path = $"{Uri.EscapeDataString(mapping.AdoProject)}/_apis/wit/workitems/{Uri.EscapeDataString(workItemId)}"
            + $"?api-version={ApiVersion}";

        var (revision, lastChanged) = await ReadRevisionAsync(path, cancellationToken).ConfigureAwait(false);

        // A field that someone else changed on the work item after the event is newer: it is not overwritten (#27). Its
        // own event syncs it to Jira. The updates are read only when the work item changed after the event at all.
        if (lastChanged > changedAt)
        {
            var newer = await FieldsChangedAfterAsync(mapping, workItemId, revision, changedAt, cancellationToken)
                .ConfigureAwait(false);
            item = item.Without(newer);
            if (item.Title is null && item.Description is null && item.JiraStatus is null)
            {
                return;
            }
        }

        var patch = AdoPatchBuilder.Build(revision, item, mapping);

        using var request = new HttpRequestMessage(HttpMethod.Patch, path)
        {
            Content = new StringContent(patch, Encoding.UTF8, "application/json-patch+json"),
        };
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await TargetResponse.EnsureSuccessAsync(response, "Azure DevOps PATCH work item", itemEndpoint: true, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<string?> FindCreatedAsync(string jiraKey, ProjectMapping mapping, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(jiraKey);
        ArgumentNullException.ThrowIfNull(mapping);

        var path = $"{Uri.EscapeDataString(mapping.AdoProject)}/_apis/wit/wiql?api-version={ApiVersion}";
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(AdoWiql.FindCreated(jiraKey), Encoding.UTF8, "application/json"),
        };
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await TargetResponse.EnsureSuccessAsync(response, "Azure DevOps WIQL query", itemEndpoint: false, cancellationToken).ConfigureAwait(false);

        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var ids = JsonNode.Parse(json)?["workItems"]?.AsArray()
            .Select(workItem => workItem?["id"]?.GetValue<int>())
            .OfType<int>()
            .ToList() ?? [];
        if (ids.Count == 0)
        {
            return null;
        }

        // CONTAINS may match a tag that only starts with ours (jira:PROJ-10 for jira:PROJ-1): keep exact matches (#37).
        var tagged = await ExactlyTaggedAsync(mapping, ids, AdoTags.ForJiraIssue(jiraKey), cancellationToken).ConfigureAwait(false);
        return tagged.Count == 0 ? null : tagged.Min().ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>The ids among <paramref name="ids"/> whose System.Tags carries exactly <paramref name="tag"/>.</summary>
    private async Task<List<int>> ExactlyTaggedAsync(
        ProjectMapping mapping,
        List<int> ids,
        string tag,
        CancellationToken cancellationToken)
    {
        // The batch read takes at most 200 ids; a Jira key has one work item, so more candidates do not occur.
        var list = string.Join(',', ids.Take(200).Select(id => id.ToString(CultureInfo.InvariantCulture)));
        var path = $"{Uri.EscapeDataString(mapping.AdoProject)}/_apis/wit/workitems?ids={list}&fields=System.Tags"
            + $"&api-version={ApiVersion}";

        using var response = await _http.GetAsync(new Uri(path, UriKind.Relative), cancellationToken).ConfigureAwait(false);
        await TargetResponse.EnsureSuccessAsync(response, "Azure DevOps GET work items", itemEndpoint: false, cancellationToken).ConfigureAwait(false);

        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return JsonNode.Parse(json)?["value"]?.AsArray()
            .Where(workItem => AdoTags.Contains(
                workItem?["fields"]?["System.Tags"] is JsonValue tags && tags.TryGetValue<string>(out var text) ? text : null,
                tag))
            .Select(workItem => workItem?["id"]?.GetValue<int>())
            .OfType<int>()
            .ToList() ?? [];
    }

    /// <inheritdoc />
    public async Task<string> CreateAsync(
        string jiraKey,
        string workItemType,
        CanonicalItem item,
        ProjectMapping mapping,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(jiraKey);
        ArgumentException.ThrowIfNullOrEmpty(workItemType);
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(mapping);

        var issueUrl = new Uri(_options.JiraSiteUrl, "browse/" + Uri.EscapeDataString(jiraKey));
        var patch = AdoPatchBuilder.BuildCreate(item, mapping, jiraKey, issueUrl);
        var path = $"{Uri.EscapeDataString(mapping.AdoProject)}/_apis/wit/workitems/${Uri.EscapeDataString(workItemType)}"
            + $"?api-version={ApiVersion}";

        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(patch, Encoding.UTF8, "application/json-patch+json"),
        };
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await TargetResponse.EnsureSuccessAsync(response, "Azure DevOps POST work item", itemEndpoint: false, cancellationToken).ConfigureAwait(false);

        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var id = JsonNode.Parse(json)?["id"]?.GetValue<int>()
            ?? throw new InvalidOperationException("The created work item response contains no id.");
        return id.ToString(CultureInfo.InvariantCulture);
    }

    /// <inheritdoc />
    public async Task DeleteAsync(string workItemId, ProjectMapping mapping, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(workItemId);
        ArgumentNullException.ThrowIfNull(mapping);

        var path = $"{Uri.EscapeDataString(mapping.AdoProject)}/_apis/wit/workitems/{Uri.EscapeDataString(workItemId)}"
            + $"?api-version={ApiVersion}";
        using var response = await _http.DeleteAsync(new Uri(path, UriKind.Relative), cancellationToken).ConfigureAwait(false);

        // A duplicate that is already gone needs no delete.
        if (response.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Gone)
        {
            return;
        }

        await TargetResponse.EnsureSuccessAsync(response, "Azure DevOps DELETE work item", itemEndpoint: true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The revision of the work item and the time of its last change, if the response has one.</summary>
    private async Task<(int Revision, DateTimeOffset? LastChanged)> ReadRevisionAsync(string path, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(new Uri(path, UriKind.Relative), cancellationToken).ConfigureAwait(false);
        await TargetResponse.EnsureSuccessAsync(response, "Azure DevOps GET work item", itemEndpoint: true, cancellationToken).ConfigureAwait(false);

        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        var revision = json?["rev"]?.GetValue<int>()
            ?? throw new InvalidOperationException("The work item response contains no revision.");
        var changedDate = json?["fields"]?["System.ChangedDate"] is JsonValue value && value.TryGetValue<string>(out var text)
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
                ? parsed
                : (DateTimeOffset?)null;
        return (revision, changedDate);
    }

    /// <summary>
    /// The synced fields that an identity other than the sync's changed after <paramref name="changedAt"/>, from the last
    /// updates of the work item (#27). Fifty updates reach back far enough for any change that is still in the queue.
    /// </summary>
    private async Task<SyncedFields> FieldsChangedAfterAsync(
        ProjectMapping mapping,
        string workItemId,
        int revision,
        DateTimeOffset changedAt,
        CancellationToken cancellationToken)
    {
        const int Window = 50;
        var skip = Math.Max(0, revision - Window).ToString(CultureInfo.InvariantCulture);
        var path = $"{Uri.EscapeDataString(mapping.AdoProject)}/_apis/wit/workItems/{Uri.EscapeDataString(workItemId)}/updates"
            + $"?$top={Window}&$skip={skip}&api-version={ApiVersion}";

        using var response = await _http.GetAsync(new Uri(path, UriKind.Relative), cancellationToken).ConfigureAwait(false);
        await TargetResponse.EnsureSuccessAsync(response, "Azure DevOps GET work item updates", itemEndpoint: true, cancellationToken).ConfigureAwait(false);

        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return AdoUpdates.FieldsChangedAfter(json, changedAt, _options.ServiceIdentity);
    }
}
