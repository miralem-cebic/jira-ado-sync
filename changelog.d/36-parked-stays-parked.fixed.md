- A Jira issue parked in a status of `ignoreJiraStates` stays parked when its work item changes: an ADO edit of title or
  description reaches Jira without the status. Each pair stores the Jira status it was last synced with
  (`LastJiraStatus`, ADR 0018); the echo of such a write is still `NoChange` (#36).
