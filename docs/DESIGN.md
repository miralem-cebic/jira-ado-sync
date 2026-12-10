# Design: jira-ado-sync

## 1. Goals

- Bidirectional sync of work items between Jira Cloud and Azure DevOps (ADO).
- Generic and configurable. No organization, project, or path is hard-coded.
- Loop-safe: an update that the sync itself caused must not trigger another update.
- Deployable as an Azure Function (reference deployment).

## 2. Non-goals (v1)

- Jira Data Center / Server.
- Attachments, custom field mapping, boards, sprints as objects (only iteration assignment is in scope).
- Real-time conflict merge. v1 uses last-write-wins.

## 3. Architecture

```mermaid
flowchart TB
    jira["Jira Cloud"]
    ado["Azure DevOps"]

    subgraph fn["Azure Function App"]
        jiraIn["Jira webhook receiver<br/>POST /api/webhooks/jira"]
        adoIn["ADO service hook receiver<br/>POST /api/webhooks/ado"]
        proc["Delivery processor<br/>queue trigger"]
        engine["Sync engine<br/>pure logic"]
    end

    subgraph storage["Azure Storage"]
        blob[("Blob: raw-deliveries")]
        queue[["Queue: sync-deliveries"]]
        table[("Table: SyncItems")]
    end

    jira -- "webhook, HMAC-SHA256 signature" --> jiraIn
    ado -- "service hook, basic auth over HTTPS" --> adoIn
    jiraIn -- "store body, enqueue, answer 202" --> storage
    adoIn -- "store body, enqueue, answer 202" --> storage
    queue -- "trigger" --> proc
    proc -- "read stored body" --> blob
    proc --> engine
    proc -- "load and save state (ETag)" --> table
    proc -- "REST update and transition<br/>API token" --> jira
    proc -- "PATCH with /rev test<br/>managed identity" --> ado
```

Components:

- **Jira webhook receiver:** HTTP-triggered function. Reads at most 2 MiB (ADR 0009), authenticates the request, stores the raw delivery in Blob Storage
  and enqueues it, then answers `202` (ADR 0004; the other codes are in ADR 0007). Changes arrive by webhook, not by polling (ADR 0003).
- **ADO service hook receiver:** HTTP-triggered function, same pattern. Its basic credentials travel in a header, so
  they are checked before the body is read; a request without them gets `401` without reading up to 2 MiB. The
  credentials are compared as SHA-256 hashes in constant time, so the timing shows neither their content nor their
  length.
- **Processor:** queue-triggered function. Reads the stored delivery, parses it and runs the sync processor. A failure
  that can succeed later is thrown, so the queue retries it (ADR 0004).
- **Sync engine:** pure logic that maps a source change to a target change using the config. It has no direct dependency on either API, which makes it testable.
- **Adapters:** `JiraClient` and `AdoClient`, thin REST wrappers.
- **State store:** Azure Table Storage. One row per synced item.

The projects map to these components: `JiraAdoSync.Core` (pure: sync engine, parsers, ports), `JiraAdoSync.Adapters`
(REST clients and retry), `JiraAdoSync.Azure` (storage and delivery handling) and `JiraAdoSync.Functions` (host and triggers).

Deployment: the Function runs on the Flex Consumption plan. `infra/main.bicep` describes the Azure resources, and
`scripts/deploy-azure.sh` deploys them with the code (ADR 0011, `docs/deployment.md`).

## 4. Data model

Table `SyncItems`, one row per linked pair:

| Field | Meaning |
|---|---|
| `PartitionKey` | Mapping id from the config, the Jira project key (e.g. `PROJ`) |
| `RowKey` | Jira issue key, e.g. `PROJ-123` |
| `AdoWorkItemId` | ADO work item ID |
| `LastChangedAt` | Time of the last synced change, used by the last write wins policy |
| `LastWriter` | `jira` or `ado`, the side that last wrote |
| `LastSyncedHash` | Hash of the synced field set at last sync (see loop prevention) |
| `TitleHash`, `DescriptionHash`, `StatusHash` | Hash of each synced field at last sync; only the fields whose hash changed are written |
| `LastJiraStatus` | The Jira status the pair was last synced with; while it is in `ignoreJiraStates`, ADO events carry no status (ADR 0018) |
| `LeasedUntil` | Set while a processor writes the pair's target (ADR 0016); a second processor waits for its retry. The write ends within four minutes, before the lease does (ADR 0020) |
| `JiraSeenAt`, `AdoSeenAt` | Time of the newest event of that side that matched the stored state and was newer than `LastChangedAt`; an older event of that side is stale (ADR 0019) |

All four columns are required when a row is read. The three field hashes are optional: a row saved before they existed
writes every field once and stores them then. Saves check the ETag, so a concurrent write is a conflict and is retried.

Next to each pair, in the same partition, an index row with the row key `ado:<work item id>` and the column `JiraKey`
points to the pair, so that an ADO delivery finds it with two point reads instead of a scan of the partition (#46). The
index row is written in one transaction with the pair. A pair saved before the index existed is found by the partition
query, and its next save writes the index row.

## 5. Sync flow

1. Event arrives from one side (source).
2. Look up the pair in `SyncItems`. If none exists and a Jira issue carries the label of a mapping with `createInAdo`, create the ADO work item and store the pair (ADR 0013): adopt a work item with the tag `jira:<key>` from an earlier attempt, or create one; then save the pair as a new row, which one writer wins. A loser deletes the work item it created, unless the winner adopted that same work item by its tag (#78), and retries against the stored pair. Without a pair and without the label, stop (`NotLinked`).
3. Compare the event's changed fields with `LastSyncedHash`. If nothing in the synced field set changed, stop. An event
   newer than anything its side showed before stores its time as that side's seen time first (ADR 0019).
4. Apply the status and field mapping from the config to the target.
5. Write to the target and record the new `LastSyncedHash`, `LastWriterSystem`, and version.

A Jira issue moved to another project gets a new key, and the delivery's changelog has an item `Key` from the old key
(#42). If the old project is mapped, its pair follows: within the same ADO project the pair moves to the new key and
keeps its work item; into another ADO project the old pair is released, because Jira still answers to the old key and
two work items must not write to one issue. A labelled issue then gets its work item in the new project; the old one
stays where it is and is no longer synced.

Unknown and empty values: a field the delivery does not carry is unknown (null) and is not written. A title is never
empty on either side, so a blank title is unknown too. An empty description is known: Jira sends `description: null`,
Azure DevOps leaves the field out of the full state or sends a change without `newValue`. It is written as an empty
value, so clearing a description syncs. The hash treats null and empty alike. A parser returns null for a delivery whose
`timestamp` or `rev` is not a usable number, and never throws for a body that is JSON.

## 6. Loop prevention

Two safeguards, both required:

1. **Echo suppression via the sync identity.** Writes made by this function use a dedicated service account (Jira) and a dedicated identity (ADO). Events whose actor is that identity are dropped. This includes the events of a work item the sync created; if the identity does not match, the hash of the stored pair stops them, or they find no pair yet (ADR 0013).
2. **Hash check.** If the resulting synced field set equals `LastSyncedHash`, no write is issued. This catches races and duplicate deliveries.

Only the fields that changed since the last sync are written, by their field hashes, so that a title change does not
replace the formatted description on the other side. The stored `LastSyncedHash` still covers the whole item, and an
unchanged field still holds the value of its stored hash on the target, so the echo of a partial write matches it.

Webhooks can be delivered more than once, so processing is idempotent by design.

## 7. Conflict policy

- **v1 `lastWriteWins`:** the change with the newer timestamp wins. Jira uses `updated`, ADO uses `ChangedDate`. Clock skew is handled by comparing against the last synced value, not wall-clock time. Two more guards keep an older change from overwriting a newer one (ADR 0016): only one processor writes a pair at a time (a lease on its row, and a write that is cancelled before the lease runs out, ADR 0020), and a client leaves out a synced field that someone else changed on the target after the event, by the target's changelog or updates; the target's own event then carries that newer value to the source. An event is also stale when a newer event of its own side matched the stored state: its change was undone on its side before it was synced (ADR 0019). The other side's events are not affected by that.
- **Planned `sourceOfTruthPerField`:** a field is owned by one side (e.g. status from ADO, description from Jira).
- **Planned `flagForReview`:** if both sides changed since last sync, add a comment on both items and skip the write.

## 8. Mapping configuration

See `config/config.example.json`. Key points:

- `projectMappings` defines which Jira project maps to which ADO project and area path. Several Jira projects can map
  to one ADO project, for example with different area paths: an ADO change belongs to the mapping whose pair holds the
  work item (#34).
- `statusMap` maps Jira status names to ADO states. Workflows differ between teams, so this is always explicit. Unmapped statuses are logged and not synced.
- `createInAdo` creates the ADO work item for a Jira issue without a pair that carries `jiraLabel`, with the work item type that `workItemTypes` maps the issue type to (ADR 0013). The label gates creation only.
- `ignoreJiraStates` lists Jira statuses that have no ADO counterpart. While an issue sits in one of them, title and description sync, the state does not, in either direction (ADR 0012). A status is in `statusMap` or on this list, never both.
- `linkTypeMap` maps Jira link types to ADO link types. Unmapped links are skipped.
- `features` toggles each synced field.

## 9. Secrets

Secrets never live in the config file.

- **Jira:** API token of a dedicated service account. Stored in Key Vault; the app setting references it.
- **ADO:** Managed Identity of the Function, granted access to the ADO organization. A PAT is supported for local testing only.
- **Settings:** the configuration names the settings for the Jira API token and webhook secret, and for the ADO service hook credentials (`jira.apiTokenSetting`, `jira.webhookSecretSetting`, `azureDevOps.webhookUserSetting`, `azureDevOps.webhookPasswordSetting`). The host reads them at startup. In Azure they are Key Vault references (`@Microsoft.KeyVault(...)`); the deployment script generates the webhook secret and the service hook password (ADR 0011). The configuration itself comes from the app setting `SYNC_CONFIG_JSON`, or from a file (ADR 0014).
- **Webhook authentication:** per source. Jira signs deliveries of admin webhooks that have a secret with an HMAC in the
  `X-Hub-Signature` header. ADO sends basic authentication, which must use HTTPS. Requests without a valid credential are
  rejected. The exact checks are in ADR 0006.

## 10. Testing

- Unit tests for the sync engine (mapping, hashing, conflict logic). These use no network.
- Contract tests for the adapters against recorded responses.
- A sandbox mapping with two throwaway projects for end-to-end runs.

## 11. Open questions

- Whether Jira webhooks should be registered per project or globally (depends on the admin rights of the user installing it).
- Whether iteration sync should map Jira sprints to ADO iterations by name or by a config table.
- Retry strategy: decided in ADR 0005. Open: the status code of a failed `/rev` test, which needs a real response.
