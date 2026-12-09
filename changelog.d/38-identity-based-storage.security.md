- Storage without keys (#38, ADR 0017): the host reads `AzureWebJobsStorage__accountName` and reaches the account with
  the Function's managed identity when no connection string is set. The template sets it, gives the identity Storage
  Blob Data Owner, Queue Data Contributor and Table Data Contributor, stores the deployment package with the identity,
  and turns shared key access off; the deployer gets the roles for the poison queue replay. A connection string in
  `AzureWebJobsStorage` still wins, so existing installations keep working. `replay-poison.py` signs in with Entra ID
  through `AZURE_STORAGE_ACCOUNT_NAME`.
