# Deploying to Azure

jira-ado-sync runs as an Azure Function on the Flex Consumption plan. The same resources can be deployed in three
ways: with a script from your machine, with a GitHub Actions workflow, or by hand in the Azure portal. All three end
with the same check: an unsigned delivery is answered `401`, a signed one `202`. The decisions behind the setup are in
[ADR 0011](adr/0011-flex-consumption-and-bicep.md).

## What gets deployed

[`infra/main.bicep`](../infra/main.bicep) describes the resources. Names with a suffix get a short hash of the resource
group, because they must be unique in Azure.

| Resource | Default name | Purpose |
| --- | --- | --- |
| Function App | `func-jira-ado-sync-<suffix>` | Linux, .NET 10 isolated worker, HTTPS only, system-assigned managed identity |
| Flex Consumption plan | `asp-jira-ado-sync` | Scales to zero; at most 40 instances by default |
| Storage account | `stjiraadosync<suffix>` | `AzureWebJobsStorage`: container `raw-deliveries`, queue `sync-deliveries`, table `SyncItems` (the host creates them at startup), and the deployment package. A lifecycle rule deletes raw deliveries after seven days (ADR 0004) |
| Key Vault | `kv-jira-ado-sync-<suffix>` | The four secrets below. Azure RBAC, public network access on (ADR 0011), purge protection on, audit log in Log Analytics |
| Application Insights, Log Analytics | `appi-jira-ado-sync`, `log-jira-ado-sync` | The host's log lines and the Key Vault audit log, 30 days |
| Alerts | `alert-jira-ado-sync-poison-queue`, `-processing-failures`, `-webhook-5xx` | Log alerts on Application Insights, every five minutes. With the parameter `alertEmail` they also send an e-mail (action group `ag-jira-ado-sync`) |

Purge protection cannot be turned off again: a deleted secret stays recoverable for 90 days, and a vault with the same
name cannot be created in that time.

The app settings reference the secrets in Key Vault (`@Microsoft.KeyVault(...)`). The configuration file names the app
settings (`jira.apiTokenSetting` and the others); the defaults match [config.example.json](../config/config.example.json).
The template parameter `appSettingNames` changes them.

| Key Vault secret | App setting | Value |
| --- | --- | --- |
| `jira-api-token` | `JIRA_API_TOKEN` | API token of the Jira service account. A placeholder until the account exists |
| `jira-webhook-secret` | `JIRA_WEBHOOK_SECRET` | Generated. The same value goes into the Jira webhook |
| `ado-webhook-user` | `ADO_WEBHOOK_USER` | `jira-ado-sync` |
| `ado-webhook-password` | `ADO_WEBHOOK_PASSWORD` | Generated. Goes into the Azure DevOps service hook |

## Before you start

- **Subscription and tenant.** The subscription must belong to the Entra ID tenant that the Azure DevOps organization
  is connected to. Otherwise the managed identity of the Function cannot be added to Azure DevOps.
- **Rights.** Contributor and Role Based Access Control Administrator (or Owner) on the resource group. The template
  assigns two Key Vault roles.
- **Region.** It must offer the Flex Consumption plan: `az functionapp list-flexconsumption-locations -o table`.
- **Configuration.** A file made from [config.example.json](../config/config.example.json) with real values, or
  built with the [configuration builder](https://miralem-cebic.github.io/jira-ado-sync/#configure), kept out
  of the repository (`config/config.json` is git-ignored). Until the Jira service account exists,
  `jira.serviceAccountId` may hold a placeholder: nothing is written while no pair is linked and no mapping has
  `createInAdo` (README, "Linking items").
  Do not use your personal Jira account here: the sync drops every change of that account as its own echo.

## Option A: script from your machine

```bash
az login
az account set --subscription <subscription>
scripts/deploy-azure.sh <resource-group> <region> /path/to/config.json [infra/main.parameters.json]
```

[`scripts/deploy-azure.sh`](../scripts/deploy-azure.sh) needs the Azure CLI, the .NET SDK from `global.json`, Python 3,
`zip`, `openssl` and `curl`. It creates the resource group if it is missing and deploys `infra/main.bicep`. It gives you
the role Key Vault Secrets Officer and creates the secrets that are missing, without printing them. Your configuration
file becomes the app setting `SYNC_CONFIG_JSON` (ADR 0014). Then it builds the Function and uploads the package. At the end it sends an unsigned and a signed test delivery.
The signed one is stored and dropped as an unsupported event; neither Jira nor Azure DevOps is called.

Running it again is safe. Existing secrets are kept, and code and configuration are replaced. For your own names, copy
[`infra/main.parameters.example.json`](../infra/main.parameters.example.json) to `infra/main.parameters.json`
(git-ignored) and pass it as the fourth argument.

## Option B: GitHub Actions

The workflow [Deploy](../.github/workflows/deploy.yml) runs the same script. It is started by hand, runs from `main`
only, runs the gate (`scripts/verify.sh`) first, and logs in with OpenID Connect, so no Azure credential is stored in
GitHub.

One-time setup, with the Azure CLI:

```bash
# A deploy identity with a federated credential for the GitHub environment "azure"
app_id="$(az ad app create --display-name jira-ado-sync-deploy --query appId -o tsv)"
object_id="$(az ad sp create --id "$app_id" --query id -o tsv)"
az ad app federated-credential create --id "$app_id" --parameters '{
  "name": "github-environment-azure",
  "issuer": "https://token.actions.githubusercontent.com",
  "subject": "repo:<owner>/<repository>:environment:azure",
  "audiences": ["api://AzureADTokenExchange"]
}'

# Its rights on the resource group
az group create --name <resource-group> --location <region>
scope="$(az group show --name <resource-group> --query id -o tsv)"
az role assignment create --assignee-object-id "$object_id" --assignee-principal-type ServicePrincipal \
  --role Contributor --scope "$scope"
az role assignment create --assignee-object-id "$object_id" --assignee-principal-type ServicePrincipal \
  --role "Role Based Access Control Administrator" --scope "$scope"
```

Then create the environment `azure` under Settings, Environments:

- **Deployment branches and tags:** selected branches, `main` only. The workflow refuses other branches as well.
- **Required reviewers**, if a deployment should be approved.
- **Environment secrets**, not variables, with the values below. None of them is a credential, but they name the
  installation (tenant, subscription, Jira site, service account, ADO organization). In a public repository anyone can
  read the run logs, and only secrets are masked there; variables would be printed in every step.

| Secret | Value |
| --- | --- |
| `AZURE_CLIENT_ID` | `$app_id` from above |
| `AZURE_TENANT_ID` | `az account show --query tenantId -o tsv` |
| `AZURE_SUBSCRIPTION_ID` | `az account show --query id -o tsv` |
| `AZURE_DEPLOYER_OBJECT_ID` | `$object_id` from above |
| `AZURE_RESOURCE_GROUP` | The resource group |
| `AZURE_LOCATION` | The region, e.g. `germanywestcentral` |
| `SYNC_CONFIG_JSON` | The whole configuration file |
| `INFRA_PARAMETERS_JSON` | Optional: the content of a parameters file |

Start it under Actions, Deploy, Run workflow. A second installation gets its own environment, with its own federated
credential, and the environment's name as the workflow input.

## Option C: by hand in the Azure portal

The portal path needs no tools on your machine. Use the names from the table above, or your own, and the tag
`project=jira-ado-sync` on every resource.

1. Create the resource group, a Log Analytics workspace and Application Insights on that workspace.
2. Create the storage account: Standard, LRS. The portal creates the Function App with a connection string; to work
   without keys, follow [Switch storage to the managed identity](#switch-storage-to-the-managed-identity) afterwards
   (ADR 0017).
3. Create the Key Vault with the permission model "Azure role-based access control" and public access from all
   networks. Give yourself the role **Key Vault Secrets Officer** on it.
4. Create the Function App: hosting **Flex Consumption**, runtime **.NET 10 (isolated)**, the storage account from step
   2, Application Insights from step 1. Then turn on the system-assigned identity, set "HTTPS only" and TLS 1.2, and
   check that `AzureWebJobsStorage` is a connection string. Remove `AzureWebJobsStorage__*` entries if there are any.
5. Give the Function App's identity the role **Key Vault Secrets User** on the Key Vault.
6. Open Cloud Shell (Bash) and create the secrets:

   ```bash
   kv=<key-vault-name>
   az keyvault secret set --vault-name "$kv" --name jira-webhook-secret --value "$(openssl rand -hex 32)" --output none
   az keyvault secret set --vault-name "$kv" --name ado-webhook-user --value "jira-ado-sync" --output none
   az keyvault secret set --vault-name "$kv" --name ado-webhook-password --value "$(openssl rand -hex 32)" --output none
   az keyvault secret set --vault-name "$kv" --name jira-api-token --value "placeholder" --output none
   ```

7. Add the four app settings from the table above, each with the value
   `@Microsoft.KeyVault(VaultName=<key-vault-name>;SecretName=<secret>)`. After saving, each shows "Key vault
   Reference" with a green check. Do not set `FUNCTIONS_WORKER_RUNTIME`: Flex Consumption sets the runtime itself.
8. Add a lifecycle rule to the storage account: delete block blobs with the prefix `raw-deliveries/` seven days after
   their last change.
9. Add the configuration as the app setting `SYNC_CONFIG_JSON`: Environment variables, Add, the whole JSON document as
   the value (ADR 0014). Check it first, for example with `python3 -m json.tool` in Cloud Shell: a value that is not
   valid JSON stops the host.
10. Deploy the code from Cloud Shell. The package needs no configuration file:

   ```bash
   git clone https://github.com/miralem-cebic/jira-ado-sync.git && cd jira-ado-sync
   curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --jsonfile global.json --install-dir ~/.dotnet
   export PATH="$HOME/.dotnet:$PATH"
   dotnet publish src/JiraAdoSync.Functions -c Release -o publish
   (cd publish && zip -qr ../publish.zip .)
   az functionapp deployment source config-zip -g <resource-group> -n <function-app> --src publish.zip
   ```

11. Check it as in [Checks](#checks).

## Checks

```bash
host=<default host name of the Function App>
curl -i -X POST "https://$host/api/webhooks/jira" -d '{}'          # 401, with the four security headers

secret="$(az keyvault secret show --vault-name <key-vault-name> --name jira-webhook-secret --query value -o tsv)"
body='{"webhookEvent":"deploy-check"}'
signature="$(printf '%s' "$body" | openssl dgst -sha256 -hmac "$secret" -hex | sed 's/^.* //')"
curl -i -X POST "https://$host/api/webhooks/jira" -H "Content-Type: application/json" \
  -H "X-Hub-Signature: sha256=$signature" -d "$body"                # 202
unset secret signature
```

The `401` shows that the host started with a valid configuration. Only the `202` shows that it reads the webhook secret
from Key Vault: if it cannot, it uses the text of the reference as the secret and rejects every delivery. In
Application Insights, `traces | where message has "delivery" | order by timestamp desc` shows `answered with Accepted`
and `dropped: UnsupportedEvent` for the signed request.

## After the deployment

1. **Jira API token.** Create the token of the Jira service account and store it as a new version of `jira-api-token`
   in the portal (Key Vault, Secrets, `jira-api-token`, New version), not on a command line that keeps a history.
   Restart the Function App afterwards, because it caches Key Vault references.
2. **Jira webhook.** A Jira administrator registers it with the URL `https://<host>/api/webhooks/jira`, the value of
   `jira-webhook-secret`, the events *Issue created* and *Issue updated*, and a JQL filter on the mapped projects
   (README, "Jira webhook").
3. **Azure DevOps identity.** Add the managed identity (the object ID is the script's output `Managed identity`) to the
   organization and let it create, edit and delete work items in each mapped area path, for example as a member of the
   project's Contributors. It deletes only a duplicate it created itself (ADR 0013). Set `azureDevOps.serviceIdentity` to its unique
   name: after the first change the sync makes in ADO, open that delivery in `raw-deliveries/ado/` and take the part in
   angle brackets of `revisedBy.name` (`func-… <unique name>`, a GUID for a managed identity).
4. **Azure DevOps service hook.** In each mapped project, a Web Hooks subscription for *Work item created* and *Work
   item updated* to `https://<host>/api/webhooks/ado`, with basic authentication: user `ado-webhook-user`, password
   `ado-webhook-password`, and *Resource details to send* set to *All* (README, "Azure DevOps service hook").
5. **Configuration changes.** Check the new configuration first: an invalid `SYNC_CONFIG_JSON` stops the Function, and
   both webhooks answer `502` until it is fixed. The check uses the host's own loader and lists every error (#39). In
   Cloud Shell (Bash):

   ```bash
   git clone https://github.com/miralem-cebic/jira-ado-sync.git && cd jira-ado-sync
   curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --jsonfile global.json --install-dir ~/.dotnet
   export PATH="$HOME/.dotnet:$PATH"
   dotnet publish src/JiraAdoSync.Functions -c Release -o publish
   dotnet publish/JiraAdoSync.Functions.dll --check-config -   # paste the JSON, then Ctrl-D
   ```

   It prints "The configuration is valid" or every error, one per line. Then edit the app setting `SYNC_CONFIG_JSON`
   in the portal; the app restarts with it. Then run the [Checks](#checks). With the script or the workflow, change the
   file or the secret `SYNC_CONFIG_JSON` and deploy again: the script runs the same check before it changes anything in
   Azure, and the template sets the app setting from it and replaces a value changed in the portal.

## Switch storage to the managed identity

The template deploys without storage keys (ADR 0017). An installation made by hand, or deployed before, has a
connection string in `AzureWebJobsStorage`. It keeps working; to switch it, in the portal:

1. Storage account, Access control (IAM): give the Function App's identity **Storage Blob Data Owner**, **Storage
   Queue Data Contributor** and **Storage Table Data Contributor**; give yourself **Storage Queue Data Contributor** and
   **Storage Blob Data Reader** for the poison queue replay.
2. Function App, Settings, Deployment settings (Flex Consumption): set the authentication of the deployment storage to
   the system-assigned identity.
3. Function App, Environment variables: add `AzureWebJobsStorage__accountName` with the account name, then delete
   `AzureWebJobsStorage` and `DEPLOYMENT_STORAGE_CONNECTION_STRING`. **Apply.** The app restarts.
4. Run the [Checks](#checks) (`401`, then `202`) and look for errors in the log stream. If the roles are not effective
   yet, the host fails to start for a few minutes; wait and check again.
5. Storage account, Configuration: turn "Allow storage account key access" off, and rotate both keys.

## Rollback

A deployment replaces code and configuration in one package, and the resources are described by the template. To roll
back, deploy the previous commit or release tag: run the script from that checkout, or start the workflow with "Use
workflow from" set to that tag. Secrets are not touched.

## Troubleshooting

| Symptom | Cause | Fix |
| --- | --- | --- |
| `502` from the web server after a change to the environment variables | The change was not applied, or `SYNC_CONFIG_JSON` is missing or invalid, so the host does not start; `--check-config` lists the errors (step 5 above) | Environment variables: Apply, then confirm. Check the value with `az functionapp config appsettings list` |
| Every request fails after a configuration change, the log stream names configuration errors | `SYNC_CONFIG_JSON` is not valid | Fix the value; the loader lists every error at once |
| `ForbiddenByConnection` when a secret is written | Public network access of the Key Vault is off | Key Vault, Networking: allow public access from all networks. A private endpoint with virtual network integration is not covered here |
| `Forbidden` without `ByConnection` | The role Key Vault Secrets Officer is missing or not effective yet | Assign it; wait a few minutes |
| "Failed to fetch host key" after the upload | The host did not start, often because of an invalid configuration (a placeholder, a cut-off paste) | Log stream of the Function App; fix the file; deploy again |
| The signed check gets `401` | The Function cannot read Key Vault | Role Key Vault Secrets User, the app settings' green check, network access; then restart |
| The host stops at startup and names a setting | The app setting is missing | Add it (step 7) |
| Flex Consumption is not offered | The region does not have it | Pick another region for all resources |
