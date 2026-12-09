# 19. Remember the newest event of each side

Date: 2026-12-09 · Status: accepted

## Context

Last write wins compares an event with `LastChangedAt`, the time of the last change that was written. An event whose
synced fields equal the stored hash is `NoChange` and stores nothing. A change that was undone on its own side before it
was synced then came back (#77): the pair is synced with A, someone sets B and puts A back. If the event for B fails
on its write, or arrives late, the event for A is `NoChange`, `LastChangedAt` stays where it was, and the retry of B is
newer than it. B is written, and the two sides stay different without an error. The guards of ADR 0016 do not help:
they read the target's history, and the undo happened on the source.

Moving `LastChangedAt` forward for such an event is not enough. One time for both sides would make an event of the other
side stale too: an Azure DevOps event that changes only an unsynced field would hold back a Jira change still in the
queue, which is the same silent difference the other way round.

## Decision

1. Each pair stores, per side, the time of the newest event of that side that matched the stored state and was newer
   than `LastChangedAt` (`JiraSeenAt`, `AdoSeenAt` in `SyncItems`). Such an event writes nothing to the target; it only
   stores its time. A repeat of an event is not newer and stores nothing.
2. An event is stale when it is older than `LastChangedAt`, as before, or older than the seen time of its own side. The
   other side's seen time does not count.
3. Only the plain hash match stores a seen time. The ADO event that differs from a hash stored without a status
   (ADR 0012, step 4a of the engine) does not.
4. The seen time is saved with the row's ETag. A lease on the row stays (ADR 0016): a processor that is still writing
   relies on it, and a lease left by a failed write must not hold the time back until it runs out. A save that loses is
   a conflict and is retried.
5. A write keeps both seen times.

## Consequences

- An older event of a side no longer undoes what that side showed later, whether its write failed and was retried or
  the webhook came late.
- A newer event without a synced change costs one table write, for example each edit of an unsynced field. A repeated
  delivery costs nothing.
- When the newer event arrives while the older one is still writing, the older value still reaches the target; its save
  then loses and its retry is stale. Covering that would need a read of the source's history before the write.
- `SyncItems` gets the optional columns `JiraSeenAt` and `AdoSeenAt`. Rows stored before behave as before until such an
  event comes.
