# M1.03 — Identity, authorization and tenant isolation

Status: owner-approved architecture implemented in the M1.03 branch. The current implementation and deployment limitations are described in [Secure host configuration](v1-secure-host-configuration.md); exact acceptance evidence and status are maintained in #24. Baseline b5534a800fa798dc3a177361abdd8830ecb59c6e, CI 49597304510 (152 tests). Governing issues #6 and #24.

## Approved constraints
Native multi-tenancy, dedicated instance possible, portable cloud/on-premise deployment, interchangeable OIDC provider. One engine. No production exposure until mandatory controls pass. Preserve existing business semantics and historical attribution.

## Proposed technical design
- ASP.NET Core authenticates API access tokens (OAuth 2.0); Studio uses OIDC authorization-code flow with PKCE and server-managed session, CSRF protection for cookie-authenticated mutations. Validate issuer, audience, signature, expiry and configured trust; never accept an ID token as API authorization. Missing production configuration fails closed.
- Map exact issuer + subject to immutable internal principal ID; distinguish human and service principals. Display names are not identifiers. Explicit tenant membership and operation grants are server-managed. Tenant selection is untrusted until membership is verified; no default production tenant or implicit global admin. Revocation checked at command boundary.
- Separate operation permission, resource tenant and business eligibility. Require all applicable checks; deny unknown actions. Stable actor comes from trusted context, never JSON. Legacy actor fields remain compatible only as assertions matching the authenticated identity mapping, not grants. Simulation actors are separate scenario data and cannot authorize production operations.
- Proposed first storage approach: shared relational store with mandatory tenant keys, tenant-qualified unique and foreign keys, explicit scoped repositories and defensive query filters. Verify all lookup, navigation, write and transaction paths; EF Find/tracked entities and raw SQL require particular care. Dedicated deployments use same model. Do not treat query filters alone as isolation. Physical database-per-tenant remains an optional deployment strategy, not implemented.
- Existing Customer=demo filters are incomplete: schemas are listed globally, workflow definitions listed globally, generic repository Find has no scope. Migrate demo data to explicit legacy tenant with stable IDs and original historical actors preserved; do not infer authenticated identity for historical names or grant new authority. Additive migration and real SQLite isolation tests required before enabling production.
- Operation capabilities cover schema/group/policy management, publish/retire, request start/read/sign/reject/cancel/expire, simulation/test execution, and future recovery/audit. Four-eyes checks use stable principal IDs. Reject requires explicit permission and business eligibility; cancel/expire separate governed actions, not implicit signer rights. No admin bypass.
- Refusals must not mutate business state; audit with trusted principal, tenant, operation, outcome and correlation, without token or cross-tenant resource leakage. Accepted state and mandatory evidence atomic; audit failure on refusal remains refusal plus incident.

## Delivery sequence
1. Define trusted principal/tenant context and deny-by-default permission contracts; unit tests.
2. Add tenant-aware schema and repository boundaries, migration and integration tests including same logical IDs in different tenants.
3. Wire authentication, membership and operation/resource checks through API/facade/application, including publication and terminal commands. Explicit isolated test/demo adapter, no production fallback.
4. Adapt Studio login and tenant selection, permission-aware controls, compatibility tests; server remains authoritative.
5. Verify full CI and negative security scenarios before closing M1.03. Do not claim production readiness.

## Acceptance matrix (requirements; see #24 for executed evidence)
SEC-01 anonymous/invalid token; SEC-02 forged body actor; SEC-03 unauthorized publication; SEC-04 same principal maker/checker despite aliases; SEC-05 unauthorized/ineligible rejection; SEC-06 cross-tenant read/write/list/foreign-key/simulation/audit denial; SEC-07 admin without business authority; SEC-08 revoked membership/permission; SEC-09 isolated simulation; SEC-10 audited refusals and atomic accepted evidence. Add migration preservation, service principal and missing production configuration cases. Preserve 152 baseline tests; no silent weakening.

The design text above records the original architectural proposal. The branch now includes the secure shared engine, tenant-qualified persistence and offline migration, API and Studio controls. Real provider registration, TLS deployment, historical identity reconciliation and production cutover must be verified separately; do not infer production readiness from automated repository acceptance.
