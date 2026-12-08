# 12. Tolerate Jira states without an ADO counterpart

Date: 2026-12-07 · Status: accepted

## Context

Jira workflows often have more states than the Azure DevOps process they are paired with: a Jira project may have
`Backlog`, `On Hold` or `Waiting for external` next to `To Do`, `In Progress` and `Done`, while the ADO work item knows
`New`, `Active`, `Resolved` and `Closed`. The status map must stay one-to-one, so that the reverse direction is
unambiguous (DESIGN.md, section 8). The Jira statuses left over had no target, and the engine answered a Jira event in
such a state with `Skip(UnmappedStatus)`. That also blocked a title or description edit made while the issue was parked.

A first version of this feature, written in an earlier branch, dropped the status from Jira events in an ignored state.
It stored the hash of that write without a status. The echo of the write came back from ADO with the work item's
unchanged state, which the engine translated into a Jira status. The hash then differed, and only the identity check
could stop the echo. Loop prevention needs both guards (DESIGN.md, section 6), and without the hash check the echo
would have moved the Jira issue out of its parked state.

## Decision

1. Each project mapping has an optional list `ignoreJiraStates` of Jira status names, case-sensitive. The loader
   rejects an empty entry, an entry listed twice, and a status that is both in `statusMap` and on the list. The schema
   forbids duplicates as well.
2. A Jira event in an ignored state is synced without its status: the canonical item has no `JiraStatus`, its hash has
   no status, and no `System.State` is written to ADO. Title, description and assignee sync as usual.
3. An ADO event whose canonical item differs from the last synced hash only by carrying a status is `NoChange`, when
   that hash was stored without a status. This is the echo of a write from an ignored state, or an ADO state change
   while the Jira issue is parked. While the issue is parked, the state does not sync in either direction.
4. A Jira status that is neither mapped nor ignored is still skipped as `UnmappedStatus`. Echo suppression by identity
   is unchanged.

## Consequences

- The ADO echo of a write from an ignored state is stopped by the hash check alone, tested in
  `SyncEngineTests.AdoEchoOfAWriteFromAnIgnoredStateIsStoppedByTheHashCheck`.
- An ADO state change while the Jira issue is parked is not written to Jira. When the issue leaves the ignored state,
  its new Jira status is written to ADO, as with any status change.
- An ADO change of title or description while the Jira issue is parked is written to Jira with the status that the ADO
  state maps to, which moves the Jira issue out of its parked state. Avoiding that needs the last Jira status in the
  stored state; it is a roadmap item.
- Configurations without `ignoreJiraStates` behave as before.
