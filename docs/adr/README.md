# Architecture decision records

Each record describes one decision: the context, what was decided, and what follows from it. An accepted record is
not edited; a decision that is replaced keeps its file, and its status points to the new record. New records:
`/add-adr <title>` in Claude Code, or copy the sections of an existing one.

The initial design (Azure Function, Table Storage, loop prevention, last write wins) is described in
[../DESIGN.md](../DESIGN.md). Decisions that change it get a record here.

| No. | Decision | Status |
| --- | --- | --- |
| [0001](0001-record-architecture-decisions.md) | Record architecture decisions | Accepted |
| [0002](0002-dotnet-10-with-the-baseline-build-rules.md) | .NET 10 with the engineering-baseline build rules | Accepted |
| [0003](0003-receive-changes-by-webhook.md) | Receive changes by webhook, not by polling | Accepted |
| [0004](0004-acknowledge-and-enqueue-deliveries.md) | Acknowledge and enqueue webhook deliveries | Accepted |
| [0005](0005-outbound-retry-strategy.md) | Outbound retry strategy | Accepted |
| [0006](0006-webhook-authentication.md) | Webhook authentication per source | Accepted |
| [0007](0007-webhook-receiver-status-codes.md) | Response codes of the webhook receiver | Accepted |
| [0008](0008-azure-functions-host.md) | Azure Functions host | Accepted |
| [0009](0009-maximum-webhook-body-size.md) | Maximum size of a webhook body | Accepted |
| [0010](0010-delivery-queue-retry-and-poison.md) | Retry window and poison queue of the delivery queue | Accepted |
| [0011](0011-flex-consumption-and-bicep.md) | Flex Consumption, provisioned with Bicep | Accepted |
| [0012](0012-tolerate-unmapped-jira-states.md) | Tolerate Jira states without an ADO counterpart | Accepted |
| [0013](0013-create-ado-work-items-for-labelled-jira-issues.md) | Create the ADO work item for labelled Jira issues | Accepted |
| [0014](0014-configuration-from-an-app-setting.md) | Configuration from an app setting | Accepted |
| [0015](0015-classify-permanent-target-failures.md) | Classify permanent failures of a write | Accepted |
| [0016](0016-lease-pairs-and-keep-newer-target-changes.md) | Lease a pair while it is written, and keep newer changes on the target | Accepted |
| [0017](0017-identity-based-storage-connection.md) | Identity-based storage connection | Accepted |
| [0018](0018-keep-a-parked-jira-issue-parked.md) | Keep a parked Jira issue parked | Accepted |
| [0019](0019-remember-the-newest-event-of-each-side.md) | Remember the newest event of each side | Accepted |
| [0020](0020-give-a-target-write-a-deadline-shorter-than-its-lease.md) | Give a target write a deadline shorter than its lease | Accepted |
| [0021](0021-a-project-site-on-github-pages-without-a-build-step.md) | A project site on GitHub Pages, without a build step | Accepted |
