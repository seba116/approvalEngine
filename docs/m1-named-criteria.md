# Named Boolean criteria

A named criterion is a reusable conditional expression within one tenant and one schema code. A reference identifies a specific revision by both `definitionId` and `version`. New revisions have no effect on existing references. The secure API can publish and resolve these expressions. [Studio](m1-criteria-editor.md) supports pinned versions in Boolean Entry conditions. Legacy policies retain flat V1 Entry criteria. [Persistent Decisions](m1-execution-persistence.md) accept V2 references in workflow branches.

## Database upgrade

New secure databases and new destinations of the legacy tenant migration include the catalogue. For an existing tenant-keyed SQLite file, stop the host and back up the database before running the offline command against the intended file.

```sh
dotnet run --project Approval.Api -- --migrate-named-criteria "Data Source=/absolute/path/to/tenant.db"
```

The command creates `CriteriaPermissions` and `NamedCriteriaVersions` and their indexes in one transaction. It checks foreign keys before committing. Repeating the command on a matching schema leaves it unchanged. Missing files, V1 demo files, partial installations and divergent definitions are rejected. Secure startup verifies the installed definitions and refuses to silently upgrade an existing file. For a legacy installation, follow the [tenant migration guide](v1-tenant-business-key-migration.md) first.

## API workflow

Use the [secure host](v1-secure-host-configuration.md) with a validated principal and an active tenant selected via `X-Approval-Tenant`. Cookie-authenticated writes also require the CSRF header. Demo mode cannot access this catalogue.

| Operation | Required permission |
| --- | --- |
| `PUT /api/criteria/permissions` | `ManageSchema` |
| `GET /api/criteria/permissions?schemaCode=PAYMENT&schemaVersion=1` | `ReadSchema` |
| `POST /api/criteria/drafts` | `EditPolicy` |
| `GET /api/criteria` and `GET /api/criteria/{id}/{version}` | `ReadPolicy` |
| `POST /api/criteria/{id}/{version}/publish` | `PublishPolicy` and an authenticated checker distinct from the maker |
| `POST /api/criteria/resolve` | `ReadPolicy` |
| `POST /api/criteria/analyze` | `ReadPolicy` and `ReadSchema`, plus `Simulate` when testing a context |

### 1. Configure the consuming schema

For a registered PAYMENT version 1 with a numeric amount field, set V2 permissions once via `PUT /api/criteria/permissions`.

```json
{
  "schemaCode": "PAYMENT",
  "schemaVersion": 1,
  "permissions": { "amount": ["GT", "LTE", "BETWEEN", "NOT_BETWEEN"] }
}
```

This freezes the existing schema version, including for edits through `PUT /api/schemas`. Register a new version for subsequent changes. Unlisted fields have no V2 operators. Each field needs its own explicit grants, including negative operators. Boolean fields support EQ, NE, IN and NOT_IN. The [OpenAPI document](../contracts/approval.openapi.yaml) lists all ten operator names. Existing V1 allowlists remain independent.

### 2. Create and publish a definition

Send this example to `POST /api/criteria/drafts`.

```json
{
  "name": "High value payment",
  "schemaCode": "PAYMENT",
  "schemaVersion": 1,
  "document": {
    "semanticsVersion": 2,
    "mode": "conditional",
    "expression": { "kind": "comparison", "fieldKey": "amount", "op": "GT", "values": [100000] }
  }
}
```

The server returns the ID, version, status and maker. To revise a definition, include its `definitionId` in a new draft request and retain the same schema code. Each draft gets a new immutable version. The name is limited to 256 characters because resolution reports it for each occurrence.

An independent checker publishes the saved version with an empty POST to `/api/criteria/{id}/{version}/publish`. Draft creation and publication both validate the full dependency graph. Each accepted write and its audit event commit atomically. The authenticated principal supplies provenance. No actor, checker, version or status can be chosen in the draft payload.

### 3. Resolve a local expression with a pinned reference

In this example for `POST /api/criteria/resolve`, replace the example ID and version with the published pair. The condition matches amounts above 100000 and up to 300000.

```json
{
  "schemaCode": "PAYMENT",
  "schemaVersion": 1,
  "usage": "entry",
  "document": {
    "semanticsVersion": 2,
    "mode": "conditional",
    "expression": {
      "kind": "and",
      "children": [
        { "kind": "reference", "definitionId": "8b2477bf-de27-4a56-872f-891cc3a98b2f", "version": 1 },
        { "kind": "comparison", "fieldKey": "amount", "op": "LTE", "values": [300000] }
      ]
    }
  }
}
```

The response contains the expanded `document` and a list of reference occurrences with paths, source schema versions, names and exact pins. The resolver checks each unique published revision once per call. Repeated occurrences count separately against traversal limits. It rejects missing versions, cycles, cross-code references and incompatible fields, types, permissions or domains. Compatible versions of the same schema code can reuse a definition. Entry coverage is checked after substitution, including under negation. Use `inFlow` for a branch condition. An unconditional root is only valid for an eligible Entry and cannot be a named fragment.

The engine exposes `ResolvedCriteria.Evaluate` for typed contexts. The resolve route itself validates and expands the expression without evaluating customer data. Documents are limited to 256 KiB. Traversal allows up to 16 levels, 1024 nodes and 4096 operands including reference expansion. A root reference consumes a level and a node.
