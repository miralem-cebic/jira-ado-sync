- The ADO endpoint checks the basic credentials before it reads the body, so a request without them gets `401` without
  up to 2 MiB being read (#43).
- The service hook credentials are compared as SHA-256 hashes in constant time; the comparison no longer returns early
  for a value of another length, which told the length of the configured user name and password (#44).
