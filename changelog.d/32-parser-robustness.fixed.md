- The webhook parsers no longer throw for a `timestamp` or `rev` that is not a number, or for a timestamp outside the
  range of a date: they return null, and the delivery is dropped instead of going through ten retries into the poison
  queue (#32).
- A delivery without a usable title no longer writes an empty title, which Jira and Azure DevOps reject: a missing or
  blank title is unknown and left unchanged (#40). The README asks for *Resource details to send: All* on the service
  hooks.
- Clearing a description now syncs: an empty description is written as empty (Jira `description: null`, an empty ADO
  field), while a description the delivery does not carry is left unchanged (#29).
