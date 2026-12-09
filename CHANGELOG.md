# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added

- Configuration from the app setting `SYNC_CONFIG_JSON`
  ([ADR 0014](docs/adr/0014-configuration-from-an-app-setting.md)): it wins over `SYNC_CONFIG_PATH` and `config.json`,
  so a mapping can be changed in the portal without a new package. The template sets it from its parameter
  `syncConfig`; `scripts/deploy-azure.sh` passes the configuration file there and no longer copies it into the package.
- Creating the ADO work item for labelled Jira issues
  ([ADR 0013](docs/adr/0013-create-ado-work-items-for-labelled-jira-issues.md)): `createInAdo` on a project mapping,
  with `jiraLabel` and `workItemTypes`. A Jira issue without a pair that carries the label gets a work item of the
  mapped type in the mapping's area path, with the tag `jira:<key>` and a link to the issue, and the pair is stored. A
  redelivery or a concurrent delivery creates one work item: a tagged work item from an earlier attempt is adopted, and
  a processor that loses the save deletes its own duplicate. The work item's own events are stopped by the identity or
  the hash check. The Jira parser reads labels and the issue type; a labelled issue of an unmapped type is skipped as
  `UnmappedIssueType`.
- `ignoreJiraStates` on each project mapping ([ADR 0012](docs/adr/0012-tolerate-unmapped-jira-states.md)): Jira
  statuses without an ADO counterpart, such as `On Hold`. While an issue sits in one of them, title, description and
  assignee sync, the state does not, in either direction. The loader rejects empty, duplicate and also-mapped entries.
  The echo of a write from an ignored state is stopped by the hash check too, not only by the identity.
- Deployment to Azure ([ADR 0011](docs/adr/0011-flex-consumption-and-bicep.md), `docs/deployment.md`): the Bicep
  template `infra/main.bicep` (Function App on Flex Consumption, storage account with the lifecycle rule for raw
  deliveries, Key Vault with RBAC, Application Insights, Log Analytics, the Key Vault roles), the script
  `scripts/deploy-azure.sh` (resources, missing secrets, code with the configuration, and a check with an unsigned and a
  signed delivery) and the workflow `Deploy` (started by hand, OpenID Connect login, no stored Azure credential). The
  manual path through the Azure portal is documented step by step.
- CI job `infra`: compiles the Bicep template with a pinned Bicep version and fails on any diagnostic
  (`scripts/check-infra.sh`).
- SBOM for releases (baseline rule SEC-002): `scripts/sbom.sh` writes the bill of materials of the Function as
  CycloneDX JSON, from the locked restore of `JiraAdoSync.Functions`. The release workflow attaches it to the GitHub
  release as `jira-ado-sync-<tag>.cdx.json`; CI writes it on every change. The tool, CycloneDX, is pinned in
  `.config/dotnet-tools.json` and listed in `docs/dependencies.md`.
- Guide for the Jira button "Sync to ADO" (`docs/jira-sync-button.md`): an Automation rule that adds the label `sync-ado`,
  so that only chosen issues are synced. The check in the sync itself is on the roadmap.
- Roadmap (`docs/roadmap.md`): phases from the walking skeleton (Functions host, REST clients, Table Storage state,
  webhook authentication) to real systems, breadth (creating items, assignee, comments, links, iterations) and
  conflict policies, with releases, open decisions and what is not planned.
- Design document (`docs/DESIGN.md`), MIT licence and an example configuration with its JSON Schema.
- Pure sync engine: echo suppression for the sync's own identity, a hash check over the synced field set,
  status mapping in both directions and last write wins.
- Configuration loader: rejects unknown properties, checks that the status map is one-to-one and reports every error at
  once. The shipped `config/config.example.json` is tested.
- Jira and Azure DevOps webhook parsers and request builders (Jira issue update and transition, ADO JSON Patch with a
  revision test), with plain-text conversion of ADF and HTML that round-trips.
- Project setup after [engineering-baseline](https://github.com/miralem-cebic/engineering-baseline) (profile `csharp`,
  topology `hosted-db`, `baseline.json`): `CLAUDE.md`, Claude Code settings and commands (`/tdd`, `/verify`,
  `/add-adr`), `CONTRIBUTING.md`, `CODE_OF_CONDUCT.md`, `SECURITY.md`, ADRs in `docs/adr/`, the dependency register
  `docs/dependencies.md`, `.env.example`, issue and pull request templates and `CODEOWNERS`.
- C# build rules from the baseline templates: `Directory.Build.props` (warnings as errors, `latest-all` analyzers,
  code style in the build, checked arithmetic, no unsafe code, locked and audited restore), central package versions,
  `BannedSymbols.txt`, `global.json` and `.editorconfig`; solution file `JiraAdoSync.slnx` and committed lock files.
- `scripts/verify.sh`, the local gate that CI and the release workflow run.
- CI: ShellCheck, the gate, a vulnerable package report, the Conventional Commit check of PR titles and the baseline
  conformance check in strict mode. Releases from `v*` tags with generated notes. Dependabot for NuGet, the .NET SDK
  and GitHub Actions. `scripts/apply-repo-settings.sh` for the repository settings.
- Sync processor (`SyncProcessor`) and the ports it needs: `IJiraClient`, `IAdoClient` and `ISyncStateStore`. The state
  save uses an ETag, so two concurrent events for one pair cannot both win. Tested against fakes: a delivery sent twice
  writes once, an echo of the sync's own write is not written, an older change does not overwrite a newer one, a failed
  write saves nothing, and a lost save race is reported as a conflict.
- Architecture decisions: changes arrive by webhook, not by polling (`docs/adr/0003-receive-changes-by-webhook.md`);
  deliveries are acknowledged and enqueued, because the vendors' retry rules make inline processing unsafe
  (`docs/adr/0004-acknowledge-and-enqueue-deliveries.md`).
- `SkipReason.NotLinked`: a change to an item without a stored pair is skipped. Creating the item on the other side is
  Phase 3.

- Webhook authentication (`WebhookAuthenticator`, ADR 0006): Jira's HMAC-SHA256 signature over the raw body and the
  ADO basic credentials, both compared in constant time. Malformed headers are rejected without an exception.
- Outbound retry policy (`RetryingHandler`, ADR 0005): retries a 429 for every method, 502, 503 and 504 for reads only,
  honours `Retry-After` up to 30 seconds and makes at most four attempts.
- Jira and Azure DevOps REST clients (`JiraClient`, `AdoClient`) in the new `JiraAdoSync.Adapters` project. They update
  the issue and transition it, and read the work item revision and send it in the JSON Patch test. Their tests use the
  documented response shapes.
- Schema test (`ConfigSchemaTests`): the shipped example, `config/config.schema.json` and the loader must agree on
  14 cases. NJsonSchema is a test-only dependency.
- Webhook receiver (`WebhookReceiver`) and delivery processor (`DeliveryProcessor`) behind the ports
  `IRawDeliveryStore` and `IDeliveryDispatcher` (ADR 0004). The receiver authenticates, rejects a body that is not JSON,
  stores the body under its source and SHA-256, enqueues a message and answers. The processor parses the stored body,
  maps the project and runs the sync. A redelivery keeps one stored body, and a lost save race is retried.
- Response codes of the receiver (ADR 0007): 202, 401, 400 and 503. The receiver never answers 500, 429 or 410.
- Azure storage adapters (`JiraAdoSync.Azure`): the raw deliveries in Blob Storage, the delivery queue on Storage Queue
  with Base64 encoding, and the pair store on Table Storage with ETag-checked saves. Tested against Azurite.
- Azure Functions host (`JiraAdoSync.Functions`, ADR 0008): the Jira and ADO webhook endpoints, the queue-triggered
  processor and the start-up configuration. The host validates the configuration and reads the secrets it names, and
  stops with a message that names the missing setting but never its value. Every response carries the baseline
  security headers. Local run: `docs/running-locally.md`.
- Authorization handlers for the REST clients: basic (Jira API token, ADO PAT) and bearer (ADO managed identity).
- Log lines per event: source, item, blob name and decision. Bodies and secrets are never logged.
- Webhook body limit of 2 MiB (ADR 0009): a larger body is answered with 413 before it is read to the end, and before it is
  authenticated or stored.
- Retry window and poison queue of the delivery queue (ADR 0010), with a runbook (`docs/runbooks/poison-queue.md`) and a
  replay script (`scripts/replay-poison.py`).
- Smoke script for a local host (`scripts/smoke-local.py`): the requests of the local run, with the status codes and the
  security headers checked.
- Tests for the Functions host (`JiraAdoSync.Functions.Tests`): the registration and the lifetime of the clients.
- Repository logo: `docs/assets/logo.svg` (light and dark variant) and the mark alone in `docs/assets/logo-mark.svg`.

### Changed

- README, roadmap and the button guide describe the state after the first tests against a real Azure DevOps
  organization: Jira and Azure DevOps hold only connections, the logic lives in the Function; service hooks belong to a
  project; the trade-off of filtering the Jira webhook on the label; the open limit of two Jira projects on one ADO
  project.
- `Azure.Storage.Blobs` 12.30.2, `Azure.Storage.Queues` 12.28.2 and
  `Microsoft.Azure.Functions.Worker.Extensions.Storage.Queues` 5.5.6 (bug fixes; replaces Dependabot #18, which left the
  lock files of the two test projects behind, so the locked restore failed with NU1004).
- README and roadmap describe the first installation on Azure and the project as a DevOps tool for developers. The
  roadmap has a section "Developer experience", and the Jira webhook is proposed as one admin webhook with a JQL
  filter, because REST-registered webhooks are meant for OAuth 2.0 and Connect apps and expire after 30 days.
- engineering-baseline v0.6.0: the `conformance` job is pinned to the release commit and `baseline.json` to `0.6.0`.
  Every rule the checker measures is `must` now, and waivers are gone, so `baseline.json` drops its empty `waivers`
  list and `CLAUDE.md` no longer describes waivers. The project passes every `must` rule.
- .NET SDK 11.0.100 (`global.json`) and `Microsoft.Extensions.Hosting` / `Microsoft.Extensions.Http` 11.0.0. The target
  stays `net10.0`. The tests use `JsonElement.Parse` instead of `JsonDocument.Parse(...).RootElement`, which the new
  analyzer CA2026 reports because it leaks the document.
- engineering-baseline v0.2.0: the `conformance` job is pinned to the release commit, and Dependabot moves the pin.
  `baseline.json` declares `"surface": "api"`, which replaces the four HOS waivers with the API header rules
  `HOS-009..012` (proposed; open until the Functions host sets the headers).
- .NET 10 instead of .NET 8, xUnit v3 on Microsoft.Testing.Platform instead of xUnit v2 (ADR 0002).
- `JiraSettings.SiteUrl` is a `Uri`.
- Configuration DTOs are private and read with a source-generated `JsonSerializerContext`.
- Configuration schema aligned with the loader: a `pat` authentication needs `patSetting`, whitespace-only names are
  rejected, and `https://` needs a host. The loader rejects an empty ADO state in a status map.
- Configuration: `jira.accountEmail`, `jira.serviceAccountId`, `jira.webhookSecretSetting`, `azureDevOps.serviceIdentity`,
  `azureDevOps.webhookUserSetting` and `azureDevOps.webhookPasswordSetting` are required. They name the sync's own identities
  and the settings that hold the webhook credentials. A configuration without them no longer loads.
- `host.json` sets the queue retry: `maxDequeueCount` 10 and `visibilityTimeout` one minute (ADR 0010).
- README rewritten: build and test, local run, configuration, Jira webhook and ADO service hook setup, a deployment
  outline that is not automated yet, and operations. The architecture diagram in `docs/DESIGN.md` is Mermaid, and its
  section 4 lists the `SyncItems` columns as the code writes them.


### Fixed

- Echo suppression on the ADO side never matched a real delivery: the parser read `revisedBy.uniqueName`, but service
  hook deliveries carry only `id`, `name` and `url`. It now takes the unique name from `name`
  (`Display name <unique name>`), and from `System.ChangedBy` in the same forms; a display name alone never counts.
  Until now only the hash check stopped ADO echoes.
- A failure while the webhook body is read is answered with 503 instead of an unhandled 500 (ADR 0007).
- The Jira and ADO clients are transient, so the handler lifetime of `IHttpClientFactory` applies. The processors are
  transient for the same reason.
- `WebhookSecrets` and `SyncHostSettings` print no value in `ToString()`.
