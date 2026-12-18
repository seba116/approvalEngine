# M1.13 – Persistent Decisions and command recovery

An approval request keeps the exact policy versions, criteria, context and
signature settings used when it started. Publishing a new rule or changing
the current membership of a group leaves an active request on its original
plan. After a restart, retrieve the request by ID and continue with its
returned version and active step IDs.

## Upgrade an existing secure database

1. Stop writers and verify a restorable backup of the SQLite database,
   including any committed WAL content. Work on a copy first.
2. For a database without tenant keys, follow the
   [tenant migration guide](v1-tenant-business-key-migration.md). For an
   existing tenant file, install the [named criteria catalogue](m1-named-criteria.md)
   first if it is missing.
3. Run the following command against the intended tenant file.

```sh
dotnet run --project Approval.Api -- --migrate-execution "Data Source=/absolute/path/to/tenant.db"
```

4. Start the new host. Check that the selected policy IDs, active steps,
   existing signatures and versions match a sample of pre-upgrade requests.
   Run the next command against a test copy to check continuity.

The command adds nullable execution and manifest columns, an outcome table,
a unique index for accepted versions and SQLite triggers. Installation is
transactional and repeatable. It checks foreign keys before committing.
Secure startup verifies the schema and rejects missing or incompatible
storage. New secure databases, new tenant migration destinations and the
isolated demo initializer include this storage.

Historical rows retain their IDs and events. Without a manifest, the original
relational policy references, workflow rows and memberships remain in use.
New evidence starts with the next command. Earlier outcomes or missing field
origins are never fabricated. Before accepting writes, a failed cutover can
return to the backup and previous host. After new commits, preserve the
database and recover forward to avoid losing decisions.

## Save a versioned policy

`POST /api/rules` accepts an optional `executionDocument` string containing
version 1 JSON. Use it instead of the legacy `workflow` array. Omit `entry` to keep the existing
flat semantics. For a [Boolean Entry](m1-criteria-editor.md), include the
V2 document under `entry` and leave `policy.criteria` empty. An unordered policy uses
`policy.expression` and omits the document's root. An autonomous workflow
provides a root and omits `policy.expression`.

Each workflow node can carry an optional `label` for display in Studio.
Use nonblank text of up to 80 UTF-16 code units. Omit the label to display
the node ID. Labels are stored with the draft version. Signatures, routing
and replay continue to use the node ID.

The following is the **content of the string** for a secure tenant with a
numeric amount field, V2 permission for GT and a Finance group containing
eligible principal IDs. Serialize the object once when setting
`executionDocument` on the draft. The threshold is exclusive.

```json
{
  "version": 1,
  "minimumDistinctSignatures": 1,
  "root": {
    "id": "review",
    "type": "Decision",
    "decision": {
      "mode": "FirstMatch",
      "branches": [{
        "condition": {
          "semanticsVersion": 2,
          "mode": "conditional",
          "expression": { "kind": "comparison", "fieldKey": "amount", "op": "GT", "values": [100000] }
        },
        "workflow": {
          "id": "high",
          "label": "Large payment review",
          "type": "Approval",
          "requirement": { "type": "N_OF", "target": "Finance", "n": 2 }
        }
      }],
      "onNoMatch": {
        "kind": "Workflow",
        "workflow": {
          "id": "standard",
          "type": "Approval",
          "requirement": { "type": "N_OF", "target": "Finance", "n": 1 }
        }
      }
    }
  }
}
```

- A Decision accepts FirstMatch or ExclusiveMatch. Its ordered branches use
  [V2 In-Flow conditions](m1-decision-routing.md) with inline expressions or
  exact published references. Each condition uses the consuming tenant's
  explicit V2 operator permissions. [Demo](m1-decision-designer.md#try-a-decision-in-demo)
  binds inline conditions with fixed operators per field type and has no V2 catalogue.
- Sequence, Parallel and Alternative accept a `children` array and optional
  `onAllChildrenSkipped`. Both [fallback](m1-workflow-fallbacks.md) locations
  support Skip, Error and Workflow. Only Workflow carries a subworkflow.
- The maker submits definitions. The server captures the allowlist and the
  transitive published reference documents and verifies them again at
  publication by a separate checker. Unrecognized document properties,
  versions, missing pins, incompatible signatures and mixed formats fail.
  Static workflows undergo allocation validation. Conditional workflows use
  structural and capacity checks and the actual route is validated at start.
- [Signature minima](m1-completion.md) default to one. The engine setting
  `Approval:AllowApprovalWithoutSignatures` defaults to false. It is read
  from trusted host configuration and frozen per request. A policy minimum
  of zero alone cannot authorize an automatic approval.
- The rule response includes the authored execution document. Request views
  expose qualified subworkflows, step states and the selected policy minimum.
  Internal dependency documents and audit records stay in tenant storage.

## Recover a command

Use one command ID per intent. Retry with the original ID, actor, action,
step ID and expected version if delivery is uncertain. A retry of a journaled
command returns its original result or refusal, even after subsequent
commands. Fetch the request separately to see its current state. Reusing an
ID with a different payload is a conflict. After a stale refusal, fetch the
latest version and use a new command ID for a new attempt.

Permissions and principal identity are checked on each call. Accepted events,
version changes, terminal status, execution evidence and the command outcome
commit together. A refusal after admission to the command processor is
recorded without advancing the business version. Simulations and regression
runs never append request outcomes.

## Evidence and limits

The manifest binds schema, selected policies and execution definitions to
digests of the relational context, legacy steps, selection and groups.
`RequestOutcomes` stores the command, recorded time, result, state, evaluated
criteria paths, reference versions, selected branches, skips, newly activated
fallbacks and approval allocation. SHA-256 links each accepted outcome to
its predecessor or the manifest. A refusal references the current head.
Restoration checks the event stream and recomputes states, routing and
fallbacks using the frozen definitions. A mismatch blocks further execution.

Database restrictions and local digests protect against accidental changes.
A privileged database administrator could rewrite both data and hashes.
Independently protected checkpoints, external delivery, full forensic replay,
retention and the graphical editors are separate work.

[T-M1-13 journal tests](../tests/RequestJournalTests.cs),
[secure routing tests](../tests/SecuredExecutionTests.cs) and
[migration tests](../tests/ExecutionMigrationTests.cs) cover these guarantees.
