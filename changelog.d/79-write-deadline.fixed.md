- A write to the target no longer runs past the five-minute lease on its pair. Four requests to Jira with their retries
  could take longer, and a second processor could then write a newer value that the first one overwrote. The write now
  has a deadline of four minutes; a write still running then is cancelled and retried by the queue (#79, ADR 0020).
