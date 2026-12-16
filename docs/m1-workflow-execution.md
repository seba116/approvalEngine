# M1.09 – Workflow execution and initial context

Request creation, retrieval, commands and isolated simulation return the same
[request view](../contracts/approval.openapi.yaml). Use `workflowStates` to
inspect a qualified node ID and `activeStepIds` to find the approval steps
currently open for signature. The request's `status` records its overall outcome.

## Example

Consider a Sequence containing an Alternative between Legal and Audit, followed
by Operations. The table shows the effects of three events for a valid allocation
of distinct signers.

| Event | Alternative | Legal | Audit | Operations | Request |
| --- | --- | --- | --- | --- | --- |
| Start | Active | Active | Active | Inactive | Pending |
| Legal signs | StructurallyComplete | StructurallyComplete | Closed | Active | InProgress |
| Operations signs | StructurallyComplete | StructurallyComplete | Closed | StructurallyComplete | Approved |

`Workflow.Inspect` reconstructs this view from the frozen workflow, memberships
and ordered step signatures. A legacy Alternative closes sibling work on local
completion. The existing allocation checks enforce order, distinct signers and
any historical final signature expression. Terminal requests close open work.
Combination Rules use unordered collection and have an empty node list.

The [node state](../Approval.Engine/WorkflowNodeState.cs) tracks selection
separately. Existing nodes use `NotApplicable`. Conditional branches can move
from `AwaitingSelection` to `Selected` or `NotSelected`. Only a selected
conditional branch can activate. Active nodes can complete structurally, close,
skip explicitly or enter `Error` with a reason code. All four outcomes are
terminal for that activation. [Decision routing](m1-decision-routing.md) is
available in the engine alongside [collective fallbacks](m1-workflow-fallbacks.md).

## Initial context

Supply the exact schema code, version and declared scalar fields when starting
a request or simulation. Omit an absent optional field. New requests reject
unknown keys, nulls, invalid types, missing required values and values outside
the configured options. Numeric option matching preserves the supplied spelling.
The legacy `ContextProcessor.Prepare` helper still filters unrelated fields.

`snapshot.contextRevision` and every event's `contextRevision` refer to the
immutable initial revision 1. The request version advances with each accepted
command. Selection uses the initial values and the stored policy version IDs
remain fixed across publication changes and restarts.

Each entry in `snapshot.contextProvenance` identifies a key in
`snapshot.context`, its source, actor, capture time and start command ID.
The snapshot supplies the schema code and version. The server derives these
fields from the existing request context, start event and trusted identity flag.
Authenticated requests, demo requests, simulations and regression runs carry
distinct sources. Historical requests without a start event report `Legacy`
with unknown actor, time and command ID. This projection uses the existing
SQLite schema.

Studio resends the full sequence of attempts for each isolated draft or
published simulation. Each run creates a fresh start event. The server checks
the supplied simulation basis before applying commands. Studio also compares
the snapshots, excluding the new start time and command ID. A mismatch prompts
the user to start a new simulation. See [Decision simulation](m1-decision-simulation.md)
for comparisons, reviewed test cases and historical verification.

## Verification

[RequestExecution](../Approval.Application/RequestExecution.cs) evaluates
commands against a detached view. The service handles authorization, storage,
timestamps and transactions. Simulation and regression use the same command
logic as live execution.

T-M1-09 covers [node transitions and legacy allocations](../tests/WorkflowExecutionStateTests.cs),
[SQLite reload, fixed versions and replay](../tests/RequestExecutionTests.cs),
[HTTP simulation parity](../tests/ApiTests.cs) and
[authenticated provenance](../tests/SecuredApiTests.cs).
