using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using JiraAdoSync.Core.Ports;

namespace JiraAdoSync.Adapters;

/// <summary>
/// Sorts a failed response into the three kinds of #30: the item is gone, the write is rejected, or the failure is
/// transient. The message names the operation and the status code, and the reason the target gave (#47): the error
/// messages of a Jira or Azure DevOps error document, at most <see cref="MaxReasonLength"/> characters, with e-mail
/// addresses removed. Nothing else of the body and no header goes into it.
/// </summary>
internal static partial class TargetResponse
{
    /// <summary>The longest reason that goes into a message.</summary>
    public const int MaxReasonLength = 300;

    private const int MaxBodyBytes = 16 * 1024;

    /// <summary>Returns for a success. Otherwise throws <see cref="TargetRejectedException"/> or, for a transient failure, <see cref="HttpRequestException"/>.</summary>
    /// <param name="response">The response to check.</param>
    /// <param name="operation">What was called, e.g. "Azure DevOps PATCH work item".</param>
    /// <param name="itemEndpoint">
    /// True when the address names one issue or work item, so that 404 and 410 mean it is gone. On other addresses (a
    /// project, a query) 404 means a wrong configuration and counts as rejected.
    /// </param>
    /// <param name="cancellationToken">Cancels the read of the error body.</param>
    public static async Task EnsureSuccessAsync(
        HttpResponseMessage response,
        string operation,
        bool itemEndpoint,
        CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var status = response.StatusCode;
        var reason = Reason(await ReadBoundedAsync(response, cancellationToken).ConfigureAwait(false));
        var message = string.Create(
            CultureInfo.InvariantCulture,
            $"{operation} answered {(int)status} ({status}){(reason is null ? "." : ": " + reason)}");

        if (status is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            throw new TargetRejectedException(itemEndpoint ? TargetFailure.Gone : TargetFailure.Rejected, message);
        }

        if (status is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new TargetRejectedException(TargetFailure.Rejected, message);
        }

        // 409, 412, 429 and 5xx can succeed later: the queue retries the delivery.
        throw new HttpRequestException(message, inner: null, status);
    }

    /// <summary>
    /// The error messages of an error document: Azure DevOps <c>message</c>, Jira <c>errorMessages</c> and the entries
    /// of <c>errors</c> as "field: message". Null for anything else, e.g. an HTML page.
    /// </summary>
    internal static string? Reason(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        var parts = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String)
            {
                parts.Add(message.GetString()!);
            }

            if (root.TryGetProperty("errorMessages", out var messages) && messages.ValueKind == JsonValueKind.Array)
            {
                parts.AddRange(messages.EnumerateArray()
                    .Where(entry => entry.ValueKind == JsonValueKind.String)
                    .Select(entry => entry.GetString()!));
            }

            if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Object)
            {
                parts.AddRange(errors.EnumerateObject()
                    .Where(entry => entry.Value.ValueKind == JsonValueKind.String)
                    .Select(entry => entry.Name + ": " + entry.Value.GetString()));
            }
        }
        catch (JsonException)
        {
            return null;
        }

        var text = Whitespace().Replace(Email().Replace(string.Join(" ", parts.Where(part => part.Length > 0)), "[e-mail]"), " ").Trim();
        if (text.Length == 0)
        {
            return null;
        }

        return text.Length <= MaxReasonLength ? text : string.Concat(text.AsSpan(0, MaxReasonLength), "…");
    }

    /// <summary>Reads at most <see cref="MaxBodyBytes"/> of the body, so that a large error page never fills memory.</summary>
    private static async Task<string?> ReadBoundedAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Content is null)
        {
            return null;
        }

        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            var buffer = new byte[MaxBodyBytes];
            var total = 0;
            int read;
            while (total < buffer.Length
                && (read = await stream.ReadAsync(buffer.AsMemory(total), cancellationToken).ConfigureAwait(false)) > 0)
            {
                total += read;
            }

            return Encoding.UTF8.GetString(buffer, 0, total);
        }
    }

    [GeneratedRegex(@"[^\s'""<>()\[\]]+@[^\s'""<>()\[\]]+\.[A-Za-z]{2,}")]
    private static partial Regex Email();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
