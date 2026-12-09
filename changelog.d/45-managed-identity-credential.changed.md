- The Azure DevOps client authenticates with `ManagedIdentityCredential` (the Function's system-assigned identity)
  instead of `DefaultAzureCredential`, which tried environment and developer credentials first and could write as
  another identity, so that echo suppression by identity no longer matched (#45). Local runs use `authMode: pat`.
