- The configuration loader no longer throws for a project mapping or an ADO state that is null: both are reported as
  errors. Every part of a mapping is checked even after an error, so a missing `statusMap` or `areaPath` no longer hides
  the errors in `ignoreJiraStates`, `createInAdo` or the one-to-one check (#33).
- A `patSetting` next to `authMode: managedIdentity` is rejected by the loader and the schema. Before, it silently
  switched the Azure DevOps client to the PAT, and echo suppression by identity no longer matched (#41).
