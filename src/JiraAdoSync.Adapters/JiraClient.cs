using System.Text;
using System.Text.Json.Nodes;
using JiraAdoSync.Core.Jira;
using JiraAdoSync.Core.Model;
using JiraAdoSync.Core.Ports;

namespace JiraAdoSync.Adapters;

/// <summary>
/// Writes to Jira Cloud through the REST API v3. The host supplies the <see cref="HttpClient"/> with the site as base
/// address, the service account credentials and the <see cref="RetryingHandler"/>. Failed writes throw, so the queue retries.
/// </summary>
public sealed class JiraClient : IJiraClient
{
    private readonly HttpClient _http;
    private readonly JiraClientOptions _options;

    /// <param name="http">The configured client for the Jira site.</param>
    /// <param name="options">The sync's service account, whose own changes never count as newer.</param>
    public JiraClient(HttpClient http, JiraClientOptions options)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <inheritdoc />
    public async Task ApplyAsync(string issueKey, CanonicalItem item, DateTimeOffset changedAt, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(issueKey);
        ArgumentNullException.ThrowIfNull(item);

        var issuePath = "rest/api/3/issue/" + Uri.EscapeDataString(issueKey);

        // One read gives the current status and the changelog. A field that someone else changed on the issue after the
        // event is newer: it is not overwritten (#27). Its own event syncs it to Azure DevOps.
        var issue = await GetAsync($"{issuePath}?fields=status&expand=changelog", cancellationToken).ConfigureAwait(false);
        item = item.Without(JiraChangelog.FieldsChangedAfter(issue, changedAt, _options.ServiceAccountId));

        if (item.Title is not null || item.Description is not null)
        {
            await SendAsync(HttpMethod.Put, issuePath, JiraRequests.BuildIssueUpdate(item), cancellationToken)
                .ConfigureAwait(false);
        }

        if (item.JiraStatus is not null)
        {
            var current = JsonNode.Parse(issue)?["fields"]?["status"]?["name"]?.GetValue<string>();
            await TransitionAsync(issueKey, issuePath, current, item.JiraStatus, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task TransitionAsync(
        string issueKey,
        string issuePath,
        string? current,
        string targetStatus,
        CancellationToken cancellationToken)
    {
        if (string.Equals(current, targetStatus, StringComparison.Ordinal))
        {
            return;
        }

        var transitions = await GetAsync($"{issuePath}/transitions", cancellationToken).ConfigureAwait(false);
        var transitionId = JiraRequests.FindTransitionId(transitions, targetStatus)
            ?? throw new TargetRejectedException(
                TargetFailure.Rejected,
                $"No Jira transition of {issueKey} leads from '{current}' to '{targetStatus}'. The workflow needs one.");

        await SendAsync(
            HttpMethod.Post,
            $"{issuePath}/transitions",
            JiraRequests.BuildTransition(transitionId),
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> GetAsync(string path, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(new Uri(path, UriKind.Relative), cancellationToken).ConfigureAwait(false);
        await TargetResponse.EnsureSuccessAsync(response, "Jira GET " + What(path), itemEndpoint: true, cancellationToken).ConfigureAwait(false);
        return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task SendAsync(HttpMethod method, string path, string body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await TargetResponse.EnsureSuccessAsync(response, $"Jira {method} {What(path)}", itemEndpoint: true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Names the resource of a path for a log line: the issue or its transitions, without the key or a query.</summary>
    private static string What(string path) =>
        path.Contains("/transitions", StringComparison.Ordinal) ? "issue transitions" : "issue";
}
