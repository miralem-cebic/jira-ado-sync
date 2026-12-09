- A write that cannot succeed by retrying is no longer retried ten times (#30, ADR 0015). A change to an issue or work
  item that was deleted is dropped as `TargetGone`. A write the target refused (400, 401, 403, a 404 on a project, a
  Jira workflow without a transition) is parked in the poison queue at once, with the reason in the log, for a replay
  after the cause is fixed. Transient failures (409, 412, 429, 5xx) keep the ten attempts.
