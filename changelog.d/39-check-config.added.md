- A configuration can be checked before it is applied: `dotnet JiraAdoSync.Functions.dll --check-config <file>` (or
  `-` for standard input) uses the host's loader, prints every error on its own line and exits with 1, without
  starting the host or reading a secret. `scripts/deploy-azure.sh` builds the Function and runs the check before it
  changes anything in Azure; `docs/deployment.md` shows the check in Cloud Shell before an edit in the portal (#39).
