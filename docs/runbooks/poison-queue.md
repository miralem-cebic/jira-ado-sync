# Runbook: messages in the poison queue

Applies to ADR 0010. The delivery queue is `sync-deliveries`. A message that fails for the tenth time moves to
`sync-deliveries-poison`.

## Symptoms

- The alert `alert-jira-ado-sync-poison-queue` fired: a delivery failed ten times and moved to the poison queue. With
  the template parameter `alertEmail` it arrives as an e-mail; otherwise it is under Monitor, Alerts.
- The poison queue holds messages. Its length is in the storage account.
- The host log shows `Message has reached MaxDequeueCount` for the message.

## 1. Find the cause before the replay

- The processor logs every attempt with the delivery's blob name: `Delivery <Source> item <ItemId> (<BlobName>) ...`. A
  retry because of a lost save race is logged as a warning.
- Typical causes: Jira or Azure DevOps unavailable, or rate limited for longer than the window; a credential that has
  expired; a project missing from the configuration; a Jira workflow without a direct transition (roadmap, Phase 3).
- A write that the target refused (400, 401, 403, no transition) is not retried: the message is parked in the poison
  queue at once (ADR 0015), and the log says why: `Delivery <Source> item <ItemId> (<BlobName>) parked in the poison
  queue: <operation> answered <status>`. A change to an item that was deleted on the other side is dropped instead
  (`dropped: TargetGone`); there is nothing to replay.
- Fix the cause first. A replay of a message whose cause still exists ends in the poison queue again.

## 2. Check that the bodies still exist

A message carries its source and its blob name, for example `{"source":"jira","blobName":"jira/<sha256>"}`. The body is
in the `raw-deliveries` container under that name. A message whose body is gone cannot be replayed. Its change has to be
synced by hand, and the message stays in the poison queue until then.

## 3. Replay

    python3 -m venv .venv-replay && .venv-replay/bin/pip install -r scripts/requirements-replay.txt
    az login
    export AZURE_STORAGE_ACCOUNT_NAME=<storage account>
    .venv-replay/bin/python scripts/replay-poison.py --dry-run
    .venv-replay/bin/python scripts/replay-poison.py

Without shared keys (ADR 0017) the script signs in with your Entra ID account, which needs Storage Queue Data
Contributor and Storage Blob Data Reader on the account. An account with keys can use a connection string instead:
`read -rs AZURE_STORAGE_CONNECTION_STRING && export AZURE_STORAGE_CONNECTION_STRING`.

The script lists the messages of the poison queue. A message whose body is missing stays in the poison queue and is
reported. Every other message is sent to `sync-deliveries`, and then it is deleted from the poison queue. The processor
handles a replayed message like a new delivery. The processing is idempotent, so a message that was already applied is
skipped.

Do not delete a poison message without a replay decision.

## 4. Verify

The host log shows `processed` or `dropped` for each replayed message. The poison queue is empty when the replay is
complete.
