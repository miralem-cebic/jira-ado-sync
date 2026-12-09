# 16. Lease a pair while it is written, and keep newer changes on the target

Date: 2026-12-09 · Status: accepted

## Context

Last write wins compared an event only with the time stored for its pair. Two ways let an older change overwrite a
newer one, and the two sides then stayed different:

- **Parallel events (#26).** The processor wrote the target first and saved the state with the row's ETag afterwards.
  When two events of one pair ran at the same time, the loser of the save had already written the target. Its retry
  was then `StaleEvent`, so nothing repaired the target.
- **A delayed event (#27).** An event that waited in the queue was written after someone had changed the same field on
  the target. The target's own event, newer than the stored time, then wrote that change to the source. Each side ended
  with the other's value.

## Decision

1. **Lease.** Before the processor writes the target of a linked pair, it saves the row unchanged with a lease
   (`LeasedUntil`, five minutes) and the ETag it read. Only one processor gets the lease. A processor that finds a live
   lease, or loses the lease write, writes nothing and reports a conflict; the queue retries it, and it decides again from
   the state the first one saved. The final save, with the lease's ETag, ends the lease. A lease left by a crash runs out.
2. **Newer target fields.** Before writing, the client reads the target's recent history: Jira's changelog (with the
   current status, in the read it already made), and in Azure DevOps the last fifty updates, only when the work item
   changed after the event at all. A synced field (title, description, status) that an identity other than the sync's
   changed after the event is left out of the write. Changes of unsynced fields and the sync's own changes do not count.
   The target's own event then writes that newer value to the source, because it is newer than the stored time.
3. The engine, the hashes and echo suppression are unchanged.

## Consequences

- An older event no longer overwrites a newer change, whether the two run in parallel or one waits in the queue.
- A Jira write costs one more read (the changelog); an ADO write costs one more read only when the work item changed
  after the event. A write stays one write.
- A second event of a pair that arrives during a write waits about a minute for its retry. A lease left by a crash
  blocks the pair for at most five minutes; ten retries of ADR 0010 outlast it.
- Jira returns the most recent changelog entries with the issue, the first page only. A change older than that page
  cannot be newer than an event that is still in the queue.
- `SyncItems` gets the optional column `LeasedUntil`; the clients need the sync's own identities
  (`AdoClientOptions.ServiceIdentity`, `JiraClientOptions.ServiceAccountId`).
