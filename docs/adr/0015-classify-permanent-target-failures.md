# 15. Classify permanent failures of a write

Date: 2026-12-09 · Status: accepted

## Context

ADR 0010 gives every delivery ten attempts, one minute apart, before it moves to the poison queue. Every exception of
the processor counted as transient. A write that can never succeed went through all ten attempts, and each repeated its
reads and writes against Jira or Azure DevOps (#30):

- The issue or work item was deleted (404, 410). Every later change of its pair failed ten times.
- The target refused the write (400 for a field or a state the process does not allow, 401 for an expired token, 403
  for a missing permission, a Jira workflow without a transition to the status). A retry ten minutes later fails the
  same way; only a fix of the cause helps, and then a replay of the message.

## Decision

1. The clients sort a failed response into three kinds. A 404 or 410 on the address of one issue or work item means
   **gone**. A 400, 401 or 403, a 404 on a project or query, and a missing Jira transition mean **rejected**. Everything
   else (409, 412, 429, 5xx, network errors) stays **transient**. They throw `TargetRejectedException` with the kind for
   the first two; the message holds the operation and the status code only.
2. The delivery processor drops a delivery whose target is gone (`TargetGone`): no retry and no replay can write it.
3. It parks a rejected delivery in `sync-deliveries-poison` at once, in the form the runtime uses there, and logs the
   reason. The replay of ADR 0010 handles it like any other poison message. If parking fails, the exception is thrown,
   and the queue retries as before.
4. Transient failures keep the ten attempts of ADR 0010.

## Consequences

- An expired token or a workflow without a transition reaches the poison queue and its alert within a minute instead of
  ten, and Jira and Azure DevOps get one failed write instead of ten.
- A change to a deleted item is logged as dropped and is gone; there is nothing to write it to.
- A JSON Patch `test` on the revision that fails because the work item changed between read and write is answered with
  412 and stays transient. Should Azure DevOps answer it with 400, the delivery is parked instead of retried, and a
  replay applies it.
- Deleting the own duplicate of a lost creation race (ADR 0013) treats 404 and 410 as done.
