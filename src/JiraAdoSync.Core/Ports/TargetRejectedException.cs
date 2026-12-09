namespace JiraAdoSync.Core.Ports;

/// <summary>Why a write to Jira or Azure DevOps cannot succeed by retrying it (#30).</summary>
public enum TargetFailure
{
    /// <summary>The issue or work item no longer exists (404, 410). No retry and no replay can write it.</summary>
    Gone,

    /// <summary>
    /// The target refused the write (400, 401, 403, no transition to the status). A fix of the configuration, the
    /// workflow, a permission or a token makes it possible again, so the delivery is kept for a replay.
    /// </summary>
    Rejected,
}

/// <summary>
/// Thrown by a client port when a write fails in a way that a retry cannot fix (#30). Any other exception counts as
/// transient, and the queue retries the delivery. The message names the operation and the status code; it never holds a
/// response body, a header or personal data.
/// </summary>
public sealed class TargetRejectedException : Exception
{
    /// <summary>Creates a rejection.</summary>
    /// <param name="failure">Whether the item is gone or the write was refused.</param>
    /// <param name="message">The operation and the status code, for the log.</param>
    public TargetRejectedException(TargetFailure failure, string message)
        : base(message)
    {
        Failure = failure;
    }

    /// <summary>Creates a rejection of the kind <see cref="TargetFailure.Rejected"/>.</summary>
    public TargetRejectedException()
    {
    }

    /// <summary>Creates a rejection of the kind <see cref="TargetFailure.Rejected"/>.</summary>
    /// <param name="message">The operation and the status code, for the log.</param>
    public TargetRejectedException(string message)
        : base(message)
    {
    }

    /// <summary>Creates a rejection of the kind <see cref="TargetFailure.Rejected"/>.</summary>
    /// <param name="message">The operation and the status code, for the log.</param>
    /// <param name="innerException">The failure that caused it.</param>
    public TargetRejectedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Whether the item is gone or the write was refused.</summary>
    public TargetFailure Failure { get; } = TargetFailure.Rejected;
}
