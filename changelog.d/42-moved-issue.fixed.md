- A Jira issue moved to another project no longer gets a second work item: the parser reads the old key from the
  changelog, and within the same ADO project the pair moves to the new key. Into another ADO project the old pair is
  released, so that two work items never write to one issue, and a labelled issue gets its work item in the new
  project (#42).
