# Dependencies

Every package needs an entry here with its reason. Versions are set once in `Directory.Packages.props` and locked in
the `packages.lock.json` files; Dependabot proposes updates weekly.

## Runtime

Besides the .NET 10 base class library, which supplies JSON, hashing, HTML encoding and regular expressions, the host
uses these packages. The core and the Jira and ADO adapters use none of them. The Azure packages stay in
`JiraAdoSync.Azure` and `JiraAdoSync.Functions`.

| Package | Purpose | Native alternative considered | Licence |
|---|---|---|---|
| `Azure.Storage.Blobs` | Raw deliveries in a blob container (ADR 0004) | None: the REST API directly would duplicate the SDK's signing and retry | MIT |
| `Azure.Storage.Queues` | The delivery queue between receiver and processor (ADR 0004) | None, as above | MIT |
| `Azure.Data.Tables` | The `SyncItems` table with the ETag-checked saves (DESIGN.md, section 4) | None, as above | MIT |
| `Azure.Identity` | The managed identity of the Function for Azure DevOps (`ManagedIdentityCredential`, system-assigned) | A PAT only: rejected, because it is a long-lived secret (DESIGN.md, section 9) | MIT |
| `Azure.Core` (transitive) | Token and client infrastructure of the Azure SDK | — | MIT |
| `Microsoft.Azure.Functions.Worker` 2.52.0, with `Worker.Core` and `Worker.Grpc` (transitive) | The isolated worker host of the Functions runtime | The in-process model: not available for .NET 10 isolated | MIT |
| `Microsoft.Azure.Functions.Worker.Extensions.Http` 3.3.0 | HTTP triggers of the two webhook endpoints | None | MIT |
| `Microsoft.Azure.Functions.Worker.Extensions.Storage.Queues` 5.5.6 | The queue trigger of the processor | None | MIT |
| `Microsoft.Azure.Functions.Worker.Sdk` 2.1.0 | Build-time generation of the function metadata. Not shipped at run time. It also builds the generated `WorkerExtensions` project for `net8.0`: those are the extensions that the Functions host loads, and the host of runtime v4 runs on .NET 8. The SDK fixes that framework and stops the build if it is changed; the Function itself runs on .NET 10. The framework moves with an SDK update when the host moves | None | MIT |
| `Microsoft.Extensions.Hosting` 11.0.1 | The generic host that the worker runs in, with dependency injection and hosted services | None | MIT |
| `Microsoft.Extensions.Http` 11.0.1 | Typed `HttpClient`s with the handler chain of the retry policy and the authorization | Creating `HttpClient` by hand: rejected, because it leaks sockets and does not compose handlers | MIT |
| `Grpc.Net.Client`, `Grpc.Core.Api`, `Google.Protobuf` (transitive, through `Worker.Grpc`) | The channel to the Functions host | None: required by the worker | Apache-2.0, Apache-2.0, BSD-3-Clause |

## Build and test

| Package | Purpose | Native alternative considered | Licence |
|---|---|---|---|
| `Microsoft.CodeAnalysis.BannedApiAnalyzers` | Enforces `BannedSymbols.txt` (no wall clock, no blocking waits) | None in the SDK | MIT |
| `xunit.v3.mtp-v2` | Test framework on Microsoft.Testing.Platform | MSTest (Microsoft): xUnit v3 is what the other baseline projects use and measure | Apache 2.0 |
| `NJsonSchema` 11.6.2, with its transitive `Newtonsoft.Json`, `Namotion.Reflection` and `NJsonSchema.Annotations` | Validates `config.example.json` and `config.schema.json` in `ConfigSchemaTests`, so the schema for editors and the loader cannot drift. Test only, not in the shipped package. NJsonSchema reads every schema as draft 4, so the schema uses only keywords that draft 4 and 2020-12 share | The base class library has no JSON Schema validator. JsonSchema.Net was considered: it supports draft 2020-12, but its binary package is offered under a maintenance-fee agreement for revenue-generating users with at least US$10,000 gross revenue (the source is MIT). A hand-written validator would test our own code | MIT (all four packages) |
| Node.js, its built-in `node:test` (no npm package) | Runs `site/config.test.mjs`, the tests of the configuration builder of the project site (ADR 0021), in CI and in the workflow `Pages`. Preinstalled on the GitHub runners; the baseline check needs Node too | A .NET test of the JavaScript: rejected, it would need a JavaScript engine as a package. Jest or Vitest: rejected, `node:test` needs no package | MIT |

## Release tooling (not shipped)

.NET tools run with `dotnet tool run`; their versions are pinned in `.config/dotnet-tools.json`, which Dependabot's NuGet
updates cover.

| Tool | Purpose | Native alternative considered | Licence |
|---|---|---|---|
| `CycloneDX` 6.3.2 (OWASP CycloneDX) | Writes the SBOM of the Function in `scripts/sbom.sh` (baseline rule SEC-002): every package in the restored closure of `JiraAdoSync.Functions`, with hashes and licences, as CycloneDX JSON. The release attaches it; CI writes it on every change | The SDK has no SBOM output. Microsoft's `sbom-tool` (`Microsoft.Sbom.DotNetTool`) was considered: it writes SPDX for a build output folder and finds the packages by scanning folders with Component Detection. CycloneDX reads the restore result of the project that ships, marks build-only packages (analyzers, the Functions SDK) as `excluded`, and writes the format engineering-baseline uses for its own releases | Apache-2.0 |

## Scripts (not shipped)

The scripts in `scripts/` run outside the solution. `smoke-local.py` uses only the Python standard library. The replay script
needs the two packages below, pinned in `scripts/requirements-replay.txt`.

| Package | Purpose | Native alternative considered | Licence |
|---|---|---|---|
| `azure-storage-queue` 12.14.1 | Reads and sends the messages of the poison queue in `scripts/replay-poison.py` (ADR 0010) | The REST API directly: rejected, the SDK does the signing and the Base64 encoding of the queue trigger | MIT |
| `azure-storage-blob` 12.24.0 | Checks that the raw body of a poison message still exists (ADR 0010) | The REST API directly, as above | MIT |
| `azure-identity` 1.27.1 | Signs the replay in with the operator's Entra ID account when the storage account allows no shared keys (ADR 0017) | `az storage` with `--auth-mode login` per message: rejected, the script would lose the Base64 handling and the body check | MIT |

## Infrastructure and deployment (not shipped)

`infra/` and the deployment script use tools, not packages. Nothing of them is part of the Function package.

| Tool | Purpose | Native alternative considered | Licence |
|---|---|---|---|
| Azure CLI | Deploys the template, writes the Key Vault secrets and uploads the package (`scripts/deploy-azure.sh`, workflow `Deploy`). Preinstalled on the GitHub runners | The ARM REST API directly: rejected, the CLI does the login, the Bicep compilation and the zip upload | MIT |
| Bicep CLI 0.49.2 | Compiles `infra/main.bicep`; CI pins the version (`scripts/check-infra.sh`) | ARM JSON templates: rejected, they are harder to read and review. Terraform: rejected, it needs a state backend and another tool (ADR 0011) | MIT |
