# 13. Create the ADO work item for labelled Jira issues

Date: 2026-12-08 · Status: accepted

## Context

The sync only touched items that had a pair in `SyncItems`, and nothing created pairs (README, "Linking items"). Not
every Jira issue belongs in Azure DevOps, so a person asks for the sync with the button "Sync to ADO", which adds the
label `sync-ado` through a Jira Automation rule ([jira-sync-button.md](../jira-sync-button.md)).

Creating is a write that has no pair yet to protect it, so the two usual guards need help. Webhooks arrive more than
once, and the label change, a comment and another edit can arrive as separate deliveries within a second. The queue
trigger processes several messages at once, so two processors can see the same issue without a pair at the same time.

## Decision

1. **Direction.** Only Jira to Azure DevOps. Creating Jira issues from work items needs an ADO counterpart of the
   label and is not part of this decision.
2. **Configuration.** A project mapping may have `createInAdo` with `jiraLabel` and `workItemTypes`, a map from Jira
   issue type to ADO work item type (for example `Story` to `User Story`). Without `createInAdo` nothing is created.
3. **When.** A Jira event creates a work item when the issue has no pair, the event is not the sync's own, the label is
   on the issue, the issue type is mapped, and the status is mapped or ignored (ADR 0012). With the label but an
   unmapped issue type, the event is skipped as `UnmappedIssueType`. The label gates creation only: removing it later
   does not unlink, and a linked issue syncs with or without it.
4. **What.** The new work item gets the title (the issue key when the title is not synced), the description, the area
   path of the mapping, the mapped state (or the process default when the status is ignored), the tag `jira:<key>` and
   a hyperlink to the Jira issue.
5. **Idempotency.** The processor first looks for a work item with the tag `jira:<key>` in the project (WIQL). If one
   exists, it is adopted. Otherwise the work item is created. Then the pair is saved as a new row (no ETag), which
   succeeds for one writer only. A processor that loses this race and has created a work item deletes its own work
   item (to the recycle bin) and reports a conflict, so the queue retries the change against the stored pair. A work
   item that was adopted is never deleted.
6. **Echo.** The `workitem.created` and `workitem.updated` events of the new work item are the sync's own: echo
   suppression by identity stops them. If the identity does not match, the hash check does (the pair is stored with
   the hash of what was written), or the event is skipped as `NotLinked` (the pair is not stored yet). None of them
   writes to Jira.

## Consequences

- The managed identity needs the rights to create, edit and delete work items in the area path. Deleting is only used
  for a duplicate of its own.
- A duplicate whose deletion failed stays in the project with the tag. The next search adopts the lowest id; the
  duplicate is visible and can be removed by hand.
- The tag and the link make the origin visible in ADO. The Jira issue gets no link back yet.
- Creating from Azure DevOps, and syncing the link back into Jira, stay roadmap items.
