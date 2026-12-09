- A failed write says why: the error message of Jira (`errorMessages`, `errors`) or Azure DevOps (`message`) goes into
  the exception, and from there into the log and the reason of a parked delivery. At most 300 characters, e-mail
  addresses removed; an HTML page or any other body adds nothing (#47).
