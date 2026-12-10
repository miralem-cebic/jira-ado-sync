# 20. Give a target write a deadline shorter than its lease

Date: 2026-12-10 · Status: accepted

## Context

ADR 0016 leases a pair for five minutes while its target is written, so that no second processor writes it at the same
time. The lease was meant to be longer than the slowest write, but for a write to Jira it is not (#79). The retry policy
of ADR 0005 makes up to four attempts per request and waits up to 30 seconds before each retry and after a delayed
response; `HttpClient.Timeout` (100 seconds by default) caps one request with its retries. A write to Jira makes up to
four requests (read the issue, update it, read the transitions, transition it), so it can take up to 400 seconds. When
the lease runs out meanwhile, a second processor can lease the pair and write a newer value, and the first one then
writes its older value over it. A write to Azure DevOps makes at most three requests, and its PATCH carries the `/rev`
test.

A heartbeat that renews the lease would keep a stuck write holding the pair. A fencing token needs a target that checks
it, and Jira has no conditional write.

## Decision

1. The write to the target gets a deadline of four minutes, a minute shorter than the lease
   (`SyncProcessor.WriteDeadline`). It is a cancellation token from the injected `TimeProvider`, linked to the caller's
   token, and covers every request of the write with its retries.
2. A write still running at the deadline is cancelled and ends as a `TimeoutException`. Nothing is saved, and the queue
   retries the change as after any failed write. A cancellation by the caller, such as the host shutting down, stays
   a cancellation.
3. The lease stays five minutes. The minute between the deadline and the end of the lease covers a request that is in
   flight when it is cancelled.
4. The creation of a work item (ADR 0013) has no lease and no deadline; the insert of the new row decides it.

## Consequences

- A write never runs past the lease on its pair, so the lease of ADR 0016 holds for writes to Jira as well.
- A write that is cancelled may have changed part of the target, as a write that fails after its first request may
  today. Its retry decides again from the stored state and writes the change again: the update of a Jira issue is
  idempotent, and a transition to the status the issue already has is skipped.
- A write stuck in rate limits for four minutes fails instead of finishing late. It is retried like any other failed
  write and counts against the attempts of ADR 0010.
- A change of the retry policy (ADR 0005) or of the lease has to keep the deadline shorter than the lease. The comment
  on `WriteDeadline` names this relation.
