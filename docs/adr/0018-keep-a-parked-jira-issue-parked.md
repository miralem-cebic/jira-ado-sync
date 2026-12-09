# 18. Keep a parked Jira issue parked

Date: 2026-12-09 · Status: accepted

## Context

ADR 0012 lets a Jira issue sit in a status without an ADO counterpart (`ignoreJiraStates`, for example `On Hold`).
Its consequences name a gap: an ADO change of title or description while the issue is parked was written to Jira with
the status that the ADO state maps to, which moved the issue out of its parked state (#36). The stored state did not
know the Jira status, so the engine could not tell.

## Decision

1. Each pair stores the Jira status it was last synced with (`LastJiraStatus` in `SyncItems`): the status of a Jira
   event, the status written to Jira for an ADO event, or the one before when an ADO event writes none. A created pair
   stores the status of its Jira issue.
2. An ADO event for a pair whose last Jira status is in `ignoreJiraStates` carries no status: title and description
   reach Jira, the parked status stays. The hash is built the same way, so the echo of such a write, and an ADO state
   change alone, are `NoChange`.
3. When the Jira issue leaves the ignored state, its Jira event carries the new status as before, and the pair is no
   longer parked.

This replaces the third consequence of ADR 0012. Pairs stored before keep the old behaviour until their next sync
stores the status.

## Consequences

- A parked Jira issue stays parked, whatever changes on the ADO side.
- An ADO state change while the issue is parked is not written; when the issue leaves the ignored state, its new Jira
  status is written to ADO, as before.
- `SyncItems` gets the optional column `LastJiraStatus`.
