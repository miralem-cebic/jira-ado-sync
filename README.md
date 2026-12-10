<p align="center">
  <img src="docs/assets/logo.svg" alt="jira-ado-sync" width="460">
</p>

<p align="center">
  <a href="https://github.com/miralem-cebic/jira-ado-sync/actions/workflows/ci.yml"><img src="https://github.com/miralem-cebic/jira-ado-sync/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <a href="LICENSE"><img src="https://img.shields.io/github/license/miralem-cebic/jira-ado-sync" alt="License: MIT"></a>
  <img src="https://img.shields.io/badge/.NET-10-512BD4" alt=".NET 10">
</p>

A configurable, bidirectional sync between **Jira Cloud** and **Azure DevOps** work items, built as an Azure Function.
Atlassian's built-in Azure DevOps connector only syncs in one direction. This project keeps both systems in step, so
that teams working in either tool see the same state.

It is built as a DevOps tool for developers: a team installs it in its own Azure subscription with one script or one
workflow run, configures it in one file, and runs it with the runbooks in this repository. The sync, its Azure
resources and its deployment are all code here.

The [project site](https://miralem-cebic.github.io/jira-ado-sync/) steps through the architecture, leads through the
setup and builds the configuration in the browser, with the checks of the host's loader.

> **Status:** Phase 1 (walking skeleton) is done in code and covered by tests. Phase 2 (real systems) is under way: a
> first installation runs on Azure (Flex Consumption), and its Azure DevOps side is connected. Against a real Azure
> DevOps organization, signed Jira deliveries created a work item for a labelled issue, updated it, and the work item's
> own echo ended as `EchoSuppressed`. The Jira side (service account and webhook) comes next; until then nothing has
> been synced from or to a real Jira site. The project is not production-ready. See the [roadmap](docs/roadmap.md).

## Architecture

```mermaid
flowchart TB
    jira["Jira Cloud"]
    ado["Azure DevOps"]

    subgraph fn["Azure Function App"]
        jiraIn["Jira webhook receiver<br/>POST /api/webhooks/jira"]
        adoIn["ADO service hook receiver<br/>POST /api/webhooks/ado"]
        proc["Delivery processor<br/>queue trigger"]
        engine["Sync engine<br/>pure logic"]
    end

    subgraph storage["Azure Storage"]
        blob[("Blob: raw-deliveries")]
        queue[["Queue: sync-deliveries"]]
        table[("Table: SyncItems")]
    end

    jira -- "webhook, HMAC-SHA256 signature" --> jiraIn
    ado -- "service hook, basic auth over HTTPS" --> adoIn
    jiraIn -- "store body, enqueue, answer 202" --> storage
    adoIn -- "store body, enqueue, answer 202" --> storage
    queue -- "trigger" --> proc
    proc -- "read stored body" --> blob
    proc --> engine
    proc -- "load and save state (ETag)" --> table
    proc -- "REST update and transition<br/>API token" --> jira
    proc -- "PATCH with /rev test<br/>managed identity" --> ado
```

Changes arrive by webhook, not by polling ([ADR 0003](docs/adr/0003-receive-changes-by-webhook.md)). The receivers only
authenticate, store the raw body and enqueue it ([ADR 0004](docs/adr/0004-acknowledge-and-enqueue-deliveries.md)), so
they answer quickly. The processor does the sync. Loop prevention (echo suppression and the hash check) and idempotent
processing are described in [docs/DESIGN.md](docs/DESIGN.md), sections 5 to 7.

Jira and Azure DevOps only hold connections to the Function: on the Jira side a webhook and a service account (and, for
creating work items, the label button), on the Azure DevOps side service hooks and the Function's identity. Mappings,
status rules, routing, creation and loop prevention live in the Function and its configuration.

## Goals

- Bidirectional sync of work items between Jira Cloud and Azure DevOps.
- Everything environment-specific is configuration, not code: sites, organizations, project mappings, status mappings,
  field selection, conflict policy.
- Safe to run against real data: loop prevention, idempotent processing, and a clear conflict policy.
- Deployable as an Azure Function by a developer: infrastructure as code, a deployment script and workflow, and a
  manual path through the portal ([docs/deployment.md](docs/deployment.md)).

## Non-goals (for now)

- Jira Data Center / Server.
- Attachments and custom field mapping (planned later, see the design doc).
- Syncing repositories, pipelines, or boards.

## Quick start: build and test

| Tool | Version | Used for |
|---|---|---|
| .NET SDK | the version in [global.json](global.json) (.NET 10) | build, tests, the Function |
| Node.js | 22 or later | Azurite and Azure Functions Core Tools, the baseline check |
| Python | 3 | the smoke and replay scripts (the replay script needs [scripts/requirements-replay.txt](scripts/requirements-replay.txt)) |

```bash
dotnet restore JiraAdoSync.slnx --locked-mode     # versions come from the lock files
dotnet build JiraAdoSync.slnx -c Release          # warnings are errors
dotnet test --solution JiraAdoSync.slnx -c Release
scripts/verify.sh                                 # the full gate, as CI runs it
```

`scripts/verify.sh` restores from the lock files, builds with every warning as an error, runs the tests and checks the
formatting. CI also runs ShellCheck on `scripts/*.sh`, writes the SBOM with `scripts/sbom.sh`, reports vulnerable
packages and runs the Conventional Commit check of pull request titles and the engineering-baseline conformance check in
strict mode.

The storage tests run against Azurite only when `SYNC_TEST_STORAGE` is set. With Azurite running (see below):

```bash
SYNC_TEST_STORAGE="UseDevelopmentStorage=true" dotnet test --solution JiraAdoSync.slnx -c Release
```

## Run locally

The Function runs on the Azure Functions Core Tools with Azurite as storage. The full steps, with the local settings and
a signed example request, are in [docs/running-locally.md](docs/running-locally.md). In short:

```bash
npm install -g azurite@3 azure-functions-core-tools@4
azurite --skipApiVersionCheck --location ./azurite-data   # the flag is needed for the current Azure SDK
dotnet publish src/JiraAdoSync.Functions -c Release -o ./local-app
# add config.json and local.settings.json to ./local-app, see docs/running-locally.md
cd ./local-app && func start --port 7071
```

The host creates the blob container, the queue and the table at startup. If a required setting is missing, it stops and
names the setting, never its value.

## Configuration

Non-secret settings are one JSON document. Start from [config/config.example.json](config/config.example.json) and
validate it against [config/config.schema.json](config/config.schema.json), or build it with the
[configuration builder](https://miralem-cebic.github.io/jira-ado-sync/#configure) of the project site. The host reads it from the app setting
`SYNC_CONFIG_JSON` when that is set, otherwise from the file that `SYNC_CONFIG_PATH` names, otherwise from `config.json`
next to the app ([ADR 0014](docs/adr/0014-configuration-from-an-app-setting.md)). In Azure the app setting is the way:
a change in the portal needs no new package. The loader rejects unknown properties and reports every error at once.
Check a configuration before it is applied with `dotnet JiraAdoSync.Functions.dll --check-config <file>` (or `-` for
standard input); `scripts/deploy-azure.sh` runs it before it changes anything in Azure.

| Key | Meaning |
|---|---|
| `jira.siteUrl` | Jira Cloud site, e.g. `https://example.atlassian.net` |
| `jira.authMode` | `apiToken`, the only value for now |
| `jira.accountEmail` | Account of the dedicated Jira service account, used with its API token |
| `jira.serviceAccountId` | Account ID of that service account. Its own changes are not echoed back |
| `jira.apiTokenSetting` | Name of the app setting that holds the API token |
| `jira.webhookSecretSetting` | Name of the app setting that holds the webhook secret |
| `azureDevOps.organization` | Organization name, not the URL |
| `azureDevOps.authMode` | `managedIdentity` (recommended) or `pat` (local testing only) |
| `azureDevOps.patSetting` | Required with `pat`, rejected with `managedIdentity`: name of the app setting that holds the PAT |
| `azureDevOps.serviceIdentity` | Unique name of the identity the sync writes to Azure DevOps as: the part in angle brackets of `revisedBy.name` in a delivery (for a managed identity a GUID). Its own changes are not echoed back |
| `azureDevOps.webhookUserSetting`, `azureDevOps.webhookPasswordSetting` | Names of the app settings with the basic-auth credentials of the service hook |
| `conflictPolicy` | `lastWriteWins` |
| `features` | `title`, `description`, `status`, `assignee`. Each defaults to `true`. `assignee` is reserved and has no effect yet: assignees are not synced until Jira accountIds can be mapped to ADO identities |
| `projectMappings[]` | `jiraProject`, `adoProject`, `areaPath` and a one-to-one `statusMap`. Unmapped statuses are not synced |
| `projectMappings[].createInAdo` | Optional. `jiraLabel` and `workItemTypes` (Jira issue type to ADO work item type): a Jira issue without a pair that carries the label gets its ADO work item ([ADR 0013](docs/adr/0013-create-ado-work-items-for-labelled-jira-issues.md)) |
| `projectMappings[].ignoreJiraStates` | Optional. Jira statuses without an ADO counterpart, such as `On Hold`: title and description still sync, the state does not, in either direction ([ADR 0012](docs/adr/0012-tolerate-unmapped-jira-states.md)) |

Secrets never go into this file. It names the setting that holds each secret, and the value comes from the app settings
or from Azure Key Vault.

The host reads these settings at startup: `AzureWebJobsStorage` (a storage connection string) or
`AzureWebJobsStorage__accountName` (the account, reached with the managed identity, ADR 0017), `SYNC_CONFIG_JSON` or
`SYNC_CONFIG_PATH` when set, the setting names above, and the PAT setting when `authMode` is `pat`.

### Jira webhook

1. Create a dedicated Jira service account and an API token for it. Store the token in the setting named by
   `jira.apiTokenSetting`.
2. A Jira administrator creates the webhook under Settings, System, WebHooks, for the events *Issue created* and
   *Issue updated*, with a JQL filter on the mapped projects. The URL is `https://<host>/api/webhooks/jira`, where
   `<host>` is the default domain of the Function App.
3. Give the webhook a secret and store the same value in the setting named by `jira.webhookSecretSetting`. Jira signs each
   delivery with an HMAC-SHA256 in the `X-Hub-Signature: sha256=<hex>` header. The host compares it in constant time
   ([ADR 0006](docs/adr/0006-webhook-authentication.md)).

The REST registration of webhooks is meant for OAuth 2.0 and Connect apps, and those webhooks expire after 30 days.
Whether one admin webhook for the site is the final choice is an open item in the roadmap. The signature format has not
been checked against a real Jira delivery yet (Phase 2).

### Azure DevOps service hook

1. In each mapped Azure DevOps project, open *Project settings*, *Service hooks*, and create a subscription of type
   *Web Hooks*. Service hooks belong to a project; there is no subscription for the whole organization, so a new mapped
   project needs its own two subscriptions.
2. Choose the triggers *Work item created* and *Work item updated*.
3. Set the URL to `https://<host>/api/webhooks/ado`, the authentication to *Basic*, and store
   the user and password in the settings named by `azureDevOps.webhookUserSetting` and
   `azureDevOps.webhookPasswordSetting`. Basic authentication must use HTTPS.
4. Leave *Resource details to send* at *All*. With less, a delivery leaves out the fields that did not change, and the
   sync cannot tell an empty description from a missing one; it then leaves the description unchanged.

### Azure DevOps identity

With `managedIdentity`, the Function writes to Azure DevOps with its managed identity, through a bearer token for the
Azure DevOps resource. Add that identity to the organization and let it create, edit and delete work items in each
mapped area path; it deletes only a duplicate it created itself (ADR 0013). Set `azureDevOps.serviceIdentity` to its
unique name, so its own changes are not echoed back. A service hook delivery names the identity in `revisedBy.name` as
`Display name <unique name>`; for a managed identity the unique name is a GUID. Read it from a stored delivery of a
change the sync made (container `raw-deliveries`, folder `ado/`).

A personal access token is supported only for local testing (`authMode: "pat"`).

### Linking items

The sync only touches items that have a row in the `SyncItems` table. A mapping with `createInAdo` creates the row: a
Jira issue without a pair that carries the label, for example set by the button in
[docs/jira-sync-button.md](docs/jira-sync-button.md), gets an ADO work item of the mapped type, with the tag
`jira:<key>` and a link to the issue ([ADR 0013](docs/adr/0013-create-ado-work-items-for-labelled-jira-issues.md)).
From then on the pair syncs in both directions, with or without the label. Changes to other items are skipped as
`NotLinked`, and a labelled issue of an unmapped type as `UnmappedIssueType`. Work items are not created in Jira.

## Deployment

[docs/deployment.md](docs/deployment.md) describes three ways to deploy the same resources, decided in
[ADR 0011](docs/adr/0011-flex-consumption-and-bicep.md):

- **Script:** `scripts/deploy-azure.sh <resource-group> <region> <config.json>` deploys
  [`infra/main.bicep`](infra/main.bicep), creates the missing Key Vault secrets, uploads the Function with your
  configuration and checks it.
- **GitHub Actions:** the workflow [Deploy](.github/workflows/deploy.yml) runs the same script, started by hand and
  logged in with OpenID Connect. No Azure credential is stored in GitHub.
- **Azure portal:** step by step, with Cloud Shell for the secrets and the upload.

| Resource | Notes |
|---|---|
| Function App | Flex Consumption plan, Linux, .NET 10 isolated worker, HTTPS only, system-assigned managed identity |
| Storage account | `AzureWebJobsStorage__accountName`, reached with the Function's managed identity; shared keys are off (ADR 0017): the blob container `raw-deliveries`, the queue `sync-deliveries` and the table `SyncItems`, which the host creates at startup. A lifecycle rule deletes raw deliveries after seven days. The poison queue `sync-deliveries-poison` appears when a message reaches it |
| Key Vault | The Jira API token, the Jira webhook secret and the service hook credentials. The app settings reference them |
| Application Insights | The host's log lines |

Every deployment ends with two requests: an unsigned delivery must get `401`, a signed one `202`. Only the second shows
that the Function reads its secrets from Key Vault. Do not run the smoke script against a deployed host: it sends a
signed delivery for `PROJ-1`.

The template turns shared key access off: the Function reaches storage with its managed identity and three data roles
(ADR 0017). An installation with a connection string in `AzureWebJobsStorage` keeps working; `docs/deployment.md`
describes how to switch it.

## Operations

- **Logs.** The host writes one line when a delivery is answered and one when it is processed. Each line carries the
  source, the item, the blob name and the decision. Bodies and secrets are never logged. When Jira or Azure DevOps
  refuse a write, the error says why: their error message, at most 300 characters, without e-mail addresses (#47).
- **Responses.** `202` when the delivery is stored and queued, `401` for a missing or wrong credential, `400` when the body
  is not JSON, `413` when the body is over 2 MiB ([ADR 0009](docs/adr/0009-maximum-webhook-body-size.md)), and `503` when
  the body or the message could not be written. Jira and Azure DevOps retry `503` ([ADR 0007](docs/adr/0007-webhook-receiver-status-codes.md)).
- **Retries.** The delivery queue retries a failed message for about ten attempts, one minute apart. A message that still
  fails moves to `sync-deliveries-poison` ([ADR 0010](docs/adr/0010-delivery-queue-retry-and-poison.md)).
- **Poison queue.** The runbook [docs/runbooks/poison-queue.md](docs/runbooks/poison-queue.md) describes how to find the
  cause first. The replay script moves messages back to the delivery queue. Run it as a dry run first:

  ```bash
  pip install -r scripts/requirements-replay.txt
  az login && export AZURE_STORAGE_ACCOUNT_NAME=<storage account>   # or AZURE_STORAGE_CONNECTION_STRING
  python3 scripts/replay-poison.py --dry-run
  ```

- **Smoke script.** [scripts/smoke-local.py](scripts/smoke-local.py) checks the status codes and security headers of a
  local host. It sends signed deliveries, so it is for local runs only.

## Layout

| Path | Content |
|---|---|
| `src/JiraAdoSync.Core/` | Pure core: sync engine, configuration, webhook parsers and request builders, ports. No I/O. |
| `src/JiraAdoSync.Adapters/` | Jira and Azure DevOps REST clients, retry policy, authorization handlers |
| `src/JiraAdoSync.Azure/` | Storage adapters (Blob, Queue, Table) and webhook delivery handling |
| `src/JiraAdoSync.Functions/` | Azure Functions host: HTTP triggers, queue trigger, start-up configuration |
| `tests/` | Unit and integration tests (xUnit v3), one project per layer |
| `config/` | JSON Schema and example configuration |
| `site/` | The [project site](https://miralem-cebic.github.io/jira-ado-sync/) on GitHub Pages ([ADR 0021](docs/adr/0021-a-project-site-on-github-pages-without-a-build-step.md)): architecture walkthrough, setup checklist, configuration builder. Plain HTML, CSS and JavaScript; tested with `node --test site/config.test.mjs`, previewed with `python3 -m http.server` at the repository root and `/site/` |
| `infra/` | Bicep template of the Azure resources, with an example parameters file |
| `scripts/` | `verify.sh` (the gate), `sbom.sh` (the SBOM of a release), `check-infra.sh`, `deploy-azure.sh`, `smoke-local.py`, `replay-poison.py`, `apply-repo-settings.sh`, `changelog.py` (changelog fragments in `changelog.d/`) |
| `docs/` | [Design](docs/DESIGN.md), [roadmap](docs/roadmap.md), [running locally](docs/running-locally.md), [deployment](docs/deployment.md), [choosing what is synced](docs/jira-sync-button.md), [decisions](docs/adr/README.md), [runbooks](docs/runbooks/poison-queue.md), [dependencies](docs/dependencies.md) |

The working agreement (test first, invariants, definition of done) is in [CLAUDE.md](CLAUDE.md).

## Engineering baseline

The quality rules follow [engineering-baseline](https://github.com/miralem-cebic/engineering-baseline). [baseline.json](baseline.json)
sets the profile: ecosystem `csharp`, topology `hosted-db`, surface `api` (a webhook API without browser content, so the API
header rules apply instead of the static-site ones). The project site in `site/` is documentation on GitHub Pages next to
the product, not one of its surfaces (ADR 0021). CI runs the conformance check of release v0.6.0 in strict mode; locally:

```bash
npx github:miralem-cebic/engineering-baseline check
```

The repository settings (squash merges, branch protection, the Update branch button, secret scanning) are applied
with [scripts/apply-repo-settings.sh](scripts/apply-repo-settings.sh):

```bash
scripts/apply-repo-settings.sh miralem-cebic/jira-ado-sync "verify,infra,pr-title,conformance / check"
```

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) and the [Code of Conduct](CODE_OF_CONDUCT.md). Report security issues privately, see
[SECURITY.md](SECURITY.md). Changes are listed in [CHANGELOG.md](CHANGELOG.md); a pull request adds a fragment in
[changelog.d/](changelog.d/README.md) instead.

## License

MIT. See [LICENSE](LICENSE).
