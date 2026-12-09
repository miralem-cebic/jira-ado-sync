using System.Globalization;
using System.Net;
using JiraAdoSync.Core.Ports;

namespace JiraAdoSync.Adapters;

/// <summary>
/// Sorts a failed response into the three kinds of #30: the item is gone, the write is rejected, or the failure is
/// transient. Only the operation and the status code go into the message, never the body or a header.
/// </summary>
internal static class TargetResponse
{
    /// <summary>Returns for a success. Otherwise throws <see cref="TargetRejectedException"/> or, for a transient failure, <see cref="HttpRequestException"/>.</summary>
    /// <param name="response">The response to check.</param>
    /// <param name="operation">What was called, e.g. "Azure DevOps PATCH work item".</param>
    /// <param name="itemEndpoint">
    /// True when the address names one issue or work item, so that 404 and 410 mean it is gone. On other addresses (a
    /// project, a query) 404 means a wrong configuration and counts as rejected.
    /// </param>
    public static void EnsureSuccess(HttpResponseMessage response, string operation, bool itemEndpoint)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var status = response.StatusCode;
        var message = string.Create(CultureInfo.InvariantCulture, $"{operation} answered {(int)status} ({status}).");

        if (status is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            throw new TargetRejectedException(itemEndpoint ? TargetFailure.Gone : TargetFailure.Rejected, message);
        }

        if (status is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new TargetRejectedException(TargetFailure.Rejected, message);
        }

        // 409, 412, 429 and 5xx can succeed later: the queue retries the delivery.
        response.EnsureSuccessStatusCode();
    }
}
