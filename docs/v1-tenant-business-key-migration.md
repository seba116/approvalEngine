# M1.03 — Tenant-qualified relational migration checkpoint

This increment introduces an explicit target model, `TenantBusinessStore`, sharing the same business record mappings and engine as `Store`. The current application is deliberately still registered with `Store`. The migration is not a production deployment procedure yet.

## Physical keys

- Schemas: (TenantId, Code, Version); policies: (TenantId, Id, Version). TenantId references SecurityTenants. One published policy version is enforced per tenant and logical policy ID.
- Schema fields/operators/options, policy criteria/values, signature nodes (including their parent relationship), published workflows and request snapshots use tenant-qualified owner keys.
- Requests, test cases and executions use tenant-qualified IDs; their schema, policy, case and owned-row references use the same TenantId. Audit preserves its historical numeric ID and uses a tenant-qualified policy reference.
- Groups retain their existing Customer/Id and member keys. The explicit legacy demo adapter and canonical customer mapping are unchanged.

## Offline migration boundary

`TenantBusinessKeyMigration.CreateAsync(sourceConnectionString, destinationConnectionString)` opens the source read-only and writes to a separate empty destination in a single transaction. It expects a complete relational legacy Store (normalize earlier JSON/missing-table databases with the existing application first), not an arbitrary SQLite schema. It validates foreign keys, copies the existing security catalogue if present, preserves existing records and audit sequence, assigns unequivocal demo business data to the reserved legacy tenant, validates any transitional ownership catalogue, and omits the now-redundant global ownership tables from the destination. It rejects non-demo business ownership, unexpected tables/columns, custom views/triggers/indexes, incomplete catalogues and a nonempty destination. A failed migration rolls back destination creation; the source is unchanged.

This is an offline copy, not a live synchronization mechanism. Do not point the current API at the new database or switch production databases using this checkpoint alone. TenantId is a required EF shadow property in the target; secured repositories must explicitly scope every read/write and establish that property from trusted tenant context, not a client payload. Integration of identity, OIDC, API/Studio, authorization, maker/checker identities, active request execution and data migration from a real deployment remains gated. The tests exercise physical constraints and migration only, not a claim that the HTTP surface is tenant-isolated.

## Configuration repository increment

`ITenantConfigurationRepository` and `TenantConfigurationRepository` provide typed, permission-checked schema registration/read, group save/read, policy draft creation/read (combination and autonomous workflow), and audit reads on the target store. The repository resolves active membership for every call, verifies the principal's exact issuer/subject/kind against the target catalogue, fails closed if foreign keys are disabled, uses a dedicated context/transaction per operation, and restricts every query to the selected tenant (group Customer uses the already defined explicit legacy adapter). There is no generic unscoped Find/List or caller-supplied maker/status/version. Draft admission reuses the existing policy and workflow validators with tenant-local schema and group data. Draft version allocation is tenant-local. New writes and their accepted audit trail are atomic.

New nullable provenance columns (MakerPrincipalId, CheckerPrincipalId, ActorPrincipalId) reference SecurityPrincipals. New draft maker and audit actors are set by the server from the stable principal ID. Migrated historical display names remain intact and their new provenance columns remain NULL: no invented identity or maker/checker grant. An earlier experimental migration target should be regenerated from the original legacy database rather than treated as an upgraded production database.

Schema update, publication, retirement, tied workflow configuration, request/test repositories and simulation, denial audit, API authentication/DI/Studio and final production cutover are still pending. No legacy application registration was changed. The new port is not a complete replacement for IApprovalRepository yet.
