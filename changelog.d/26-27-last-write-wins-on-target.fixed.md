- An older change no longer overwrites a newer one on the target (ADR 0016). Only one processor writes a pair at a
  time: it leases the pair's row (`LeasedUntil`, five minutes) before it writes, and a second event of the pair is retried
  and decided again from the saved state (#26). Before writing, the clients read the target's recent history (the Jira
  changelog, the last Azure DevOps updates) and leave out a synced field that someone else changed after the event; the
  target's own event carries that change to the other side (#27).
