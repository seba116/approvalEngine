# M1.17 · Moving from Classic to Approval Studio

Approval Studio is the sole browser interface. Open `/` or `/studio.html`.
Existing `/index.html` bookmarks redirect to Studio on the same host.
The former page and its business logic are no longer part of the application.
No database conversion, policy republishing or API change is required.

## Where to go

| Task | Studio navigation |
| --- | --- |
| Register a schema | **Schemas** → **New schema**. Use the field editor or **Advanced JSON**. |
| Maintain group membership | **Groups & signers** → **Edit group** or enter a new name. |
| Author an unordered policy | **Approval Policies** → **New rule** → **Combination rule · unordered**. Open **Definition preview** for JSON. |
| Design a workflow with a requirement on each step | **Approval Policies** → **New rule** → **Workflow · ordered or parallel**. See the [designer guide](m1-decision-designer.md). |
| Attach an order to a combination draft | **Rule versions** → **View details** → **Configure order** on that draft. See below. |
| Inspect or revise an old rule | **Rule versions** → **All statuses** → **View details**. To revise it, choose **Load as new version**. |
| Evaluate signers or collect signatures | **Simulator**. Use **Evaluate** for a combination. [Request simulation](m1-decision-simulation.md) explains isolated runs, durable requests and history. |
| Save, replay or inspect a business case | **Test Cases**, **Regression Tests** and **Test Results** share the case catalogue and server history. |

### Combination policies with an attached workflow

An attachment orders the collection of signatures against paths in the
combination expression. It leaves the global signature requirement in place.
On a saved combination draft, **Configure order** opens the attachment
editor and selects that revision. Choose the node type, add approval steps,
select a signature expression for each step, then **Attach workflow to draft**.
Review the result before the checker publishes. The compatibility editor
also remains available at `/studio.html?legacy=1` under **Approval Policies**.

Each revision accepts one attachment. **Load as new version** copies the
combination rule. The designer warns when the source has an attachment.
Attach the desired order to the new draft before publishing. Changing the
expression can change which signer a path such as `0` or `1/0` identifies.
An existing request continues to use its original workflow and signers.

## T-M1-17 · Scenario mapping

[Owner decision and roadmap](https://github.com/seba116/approvalEngine/issues/24)
and [Studio scope](https://github.com/seba116/approvalEngine/issues/23).
The pre-removal branch was [1a00cca](https://github.com/seba116/approvalEngine/commit/1a00ccaed0361ee1021db946b5434c138269dfc2).
Its [PR run](https://github.com/seba116/approvalEngine/actions/runs/49842686274)
passed 587 .NET tests and 74 Chromium scenarios. Exactly ten scenarios
opened Classic, including the final ordered workflow in the
[original 57-case catalogue](v1-browser-regression-baseline.md).
All ten retain their names and run in Studio. They passed together on a fresh
demo database before removal. No scenario was classified as obsolete.

| Original number | Preserved scenario | Studio journey and checked result |
| --- | --- | --- |
| 1 | approval flow controls the rule list and simulator fields | Switch payment to document in Approval Policies. Check filtered rules, typed fields, payment approval and cleared result. |
| 2 | payment boundary and high priority cannot fall back | At 100,000 John succeeds. At 150,000 High value EUR denies John alone and accepts John with Sarah. |
| 3 | alternative payment path requires distinct signers | John and Alice fail at 150,000. Adding Bob supplies the second Treasury signer. |
| 4 | document schema renders typed controls and distinct legal approval | Contract at 750,000 with legal review denies John and David. Adding Emma succeeds. |
| 5 | business test replay preserves numeric, text, and boolean inputs | Save a case, reload, restore the typed context and three signers, run it and inspect the server history for the original contract and actual approval. |
| 6 | criteria editor changes operators and removes criteria | Check locked required amount, BETWEEN bounds, optional currency IN and removal in the definition preview. |
| 7 | recursive expression supports AND OR USER N_OF ALL_OF | Compose nested AND and OR with John, all Legal and two Treasury signers. Inspect the preview and remove a child. |
| 8 | invalid rule shows validation feedback | A blank policy name produces the name-required error. |
| 9 | platform schema and corporate group persist and drive new rule lifecycle | Register a schema and group. Deny self-publication, publish with a separate checker, reload, check one versus two signatures and a mismatched category, then publish v2 and inspect superseded v1. |
| 57 | persistent ordered workflow rejects early signatures and survives reload | Attach a Sequence to the Alice and Bob expression. Verify the selected revision, disabled Bob step and HTTP 400 without state change. Sign as Alice, reload, finish as Bob and check both events. |

Cases 1–9 run in [approval.spec.js](../ui-tests/specs/approval.spec.js).
Case 57 runs in [workflow.spec.js](../ui-tests/specs/workflow.spec.js).
It registers an isolated copy of the payment schema so a higher-priority
policy left by another test cannot win. The other Studio tests continue to
exercise autonomous workflows, versioned requests, Decisions and permissions.

Run the [browser suite](../ui-tests/README.md) with a fresh test database.
For a release, publish to a clean output directory and replace the old
static files so stale copies of Classic and its compressed assets disappear.
