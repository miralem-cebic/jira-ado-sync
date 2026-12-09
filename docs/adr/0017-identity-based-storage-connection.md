# 17. Identity-based storage connection

Date: 2026-12-09 · Status: accepted

## Context

ADR 0008 made `AzureWebJobsStorage` a connection string, and the template put the account key into two plain app
settings (`AzureWebJobsStorage`, `DEPLOYMENT_STORAGE_CONNECTION_STRING`), with shared key access on (#38). Anyone who can
read the app settings had full data-plane access to the raw deliveries, the queues and the pair table, and the key was
neither rotated nor kept in Key Vault. The Functions runtime and the Azure SDK both reach storage with a managed identity
as well.

## Decision

1. The host reads the storage connection from the settings the runtime uses for the same account: the connection string
   in `AzureWebJobsStorage`, or, without it, the account in `AzureWebJobsStorage__accountName` (or the service addresses
   in `AzureWebJobsStorage__blobServiceUri`, `__queueServiceUri`, `__tableServiceUri`) with the Function's
   system-assigned identity. A connection string wins, so an installation that has one keeps working unchanged.
2. The template sets `AzureWebJobsStorage__accountName`, stores the deployment package with the system-assigned identity,
   gives that identity Storage Blob Data Owner, Storage Queue Data Contributor and Storage Table Data Contributor on the
   account, and turns shared key access off. Whoever deploys gets Storage Blob Data Reader and Storage Queue Data
   Contributor, to replay the poison queue.
3. `scripts/replay-poison.py` takes `AZURE_STORAGE_ACCOUNT_NAME` with the Entra ID sign-in, or a connection string as
   before.

## Consequences

- No storage key exists in the app settings of a template deployment, and none can be used: the account refuses shared
  keys.
- Right after a first deployment the role assignments can take a few minutes to apply; the host fails to start until
  then. The deployment check of `scripts/deploy-azure.sh` waits up to three minutes.
- Storage Explorer and the portal's data views need an Entra ID sign-in with a data role on such an account.
- An installation made by hand keeps its connection string until it is switched (docs/deployment.md, "Switch storage to
  the managed identity").
