# 14. Configuration from an app setting

Date: 2026-12-08 · Status: accepted

## Context

The configuration file was part of the code package. On Flex Consumption the package runs read-only, so changing a
mapping meant building and uploading the package again, even when no code changed. The first installation showed what
that costs: a fresh Cloud Shell, the .NET SDK, a clone and a build for every new project mapping. The configuration
holds no secrets (DESIGN.md, section 9), so it does not need the protection of the package or of Key Vault.

## Decision

1. The host reads the configuration from the app setting `SYNC_CONFIG_JSON` when it is set. Otherwise it reads the
   file that `SYNC_CONFIG_PATH` names, otherwise `config.json` next to the app, as before.
2. The template sets `SYNC_CONFIG_JSON` from its parameter `syncConfig`. `scripts/deploy-azure.sh` and the workflow
   `Deploy` pass the configuration file there and no longer copy it into the package.
3. Without the template, the app setting is added by hand in the portal (Environment variables). A change there
   restarts the app with the new configuration.

## Consequences

- A new mapping or status is an edit in the portal, followed by the usual check (`401` unsigned, `202` signed).
- An invalid configuration stops the host at startup, as it did with the file. The log stream names the errors.
- The next template deployment replaces a value changed in the portal with the file's content: whoever deploys with
  the script keeps the file as the source of truth.
- A local run keeps working with `config.json`, or with `SYNC_CONFIG_JSON` in `local.settings.json`.
