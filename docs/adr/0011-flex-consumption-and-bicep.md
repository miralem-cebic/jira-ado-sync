# 11. Flex Consumption, provisioned with Bicep

Date: 2026-12-07 · Status: accepted

## Context

Phase 2 needs a deployment that a developer can repeat, and that a team without the tools can follow in the portal.
The first installation was made by hand and showed what the code needs from Azure. The Linux Consumption plan does not
run .NET 10, and Microsoft retires it in September 2028; Flex Consumption is the serverless Linux plan for .NET 10. The
host reads `AzureWebJobsStorage` as a connection string (ADR 0008). The secrets must stay out of the configuration and
the repository (DESIGN.md, section 9). A Key Vault created with public network access off answered
`ForbiddenByConnection` to Cloud Shell, and the Function would not have resolved its Key Vault references either.

## Decision

1. The Function runs on the **Flex Consumption** plan: Linux, .NET 10 isolated worker, system-assigned managed identity,
   HTTPS only, TLS 1.2, at most 40 instances by default.
2. The resources are described in **Bicep** (`infra/main.bicep`), deployed into a resource group: Function App and
   plan, storage account with the lifecycle rule of ADR 0004, Key Vault, Application Insights and Log Analytics.
   Terraform was rejected: it needs a state backend and another tool, and the project targets Azure only. CI compiles
   the template with a pinned Bicep version and fails on any diagnostic (`scripts/check-infra.sh`).
3. The secrets live in **Key Vault**, and the app settings reference them. The template holds no secret value.
   `scripts/deploy-azure.sh` generates the webhook secret and the service hook password where they are missing, and
   never prints them. The Function has Key Vault Secrets User; the deployer gets Key Vault Secrets Officer.
4. The Key Vault keeps **public network access on**, with Azure RBAC. Access needs an Entra ID token and a role. A
   private endpoint needs virtual network integration of the Function, which this deployment does not have.
5. The storage account allows **shared key access**, because `AzureWebJobsStorage` and the deployment storage are
   connection strings. Identity-based storage access is a roadmap item.
6. One script deploys everything: resources, missing secrets, code with the configuration file, and a check with an
   unsigned (`401`) and a signed (`202`) delivery. The GitHub workflow `Deploy` runs the same script, started by hand
   and logged in with OpenID Connect, so no Azure credential is stored in GitHub. The manual path in the portal is
   documented in `docs/deployment.md`.

## Consequences

- Deploying needs Contributor and Role Based Access Control Administrator (or Owner) on the resource group.
- The configuration file is part of the code package. A change of configuration is a new deployment, and a rollback is
  the deployment of an earlier commit or tag.
- The storage connection string sits in two app settings. It goes away with identity-based storage access.
- The Key Vault is reachable from the internet, protected by authentication and roles. A team that requires private
  networking needs a virtual network, which is not part of this template.
- The template, the script and the workflow have not run against a real subscription yet; the first installation was
  made by hand in the portal. The first automated run confirms them.
- The alert on the poison queue (ADR 0010) is not part of the template yet.
