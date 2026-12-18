# M1.15 · Decision designer in Approval Studio

A maker can change a workflow, test its initial route and save a new draft.
A separate checker publishes the saved version. The server verifies the
workflow again at publication.

## Work through a draft

Under **Approval Policies**, open **Rule versions** to inspect a stored rule
without changing the editor. Each expanded card shows its entry criteria and
either the workflow or its combination of signatures. The expand icon opens
the diagram in a dialog. Press Escape to return to the same card.

Choose **New rule** or **Load as new version** to switch to **Policy designer**.
Select **Workflow · ordered or parallel**.
The same three steps apply to workflows with or without a Decision.

1. **Design** is the editing step. Select a heading to change the step label,
   type, signature requirements or routing. The label is optional and can
   contain up to 80 characters. Clearing it restores the generated ID on the
   canvas. Renaming a step keeps its ID and all historical versions.
2. **Validate** displays the workflow and signatures in read-only mode and
   checks the current draft automatically. To test a request, enter its
   context and choose **Preview route**. Use **Back to design** to resume
   editing the selected step. Studio keeps the sample input and clears the
   previous results when you return to editing.
3. **Save draft** shows the entry criteria, workflow and latest check result.
   Going straight to this step shows a reminder if you skipped validation.
   Only **Save workflow draft** creates a version. Publication requires a
   separate action in **Rule versions**.

**Node type** shows the possible choices together. A group that contains
steps cannot become an Approval because an Approval has no children.
For a group with one child, select the group and choose **Keep only child**
to remove the wrapper and preserve the child and its signature rules.
Review the confirmation first. Removing a Decision this way also removes
its condition and fallback.

Use the actions in **Properties** or right-click a step. With a step heading
focused, **↑** and **↓** reorder siblings, **Delete** asks for confirmation
and **Shift+F10** opens the same menu. **Escape** closes it. A branch moves
with its condition. These shortcuts leave text and numeric fields alone.

## Try a Decision in Demo

Start the [local demo](../README.md#run-locally). Keep your existing demo
database. On the seeded payment schema, try the following in a new draft.

1. In **Approval Policies**, choose **PAYMENT_VALIDATION v1** and **New rule**.
   Enter a name and priority 100 so a draft simulation takes precedence over
   the seeded rules. Set the required amount range to 0 through **∞**.
   The initial 0 to 0 range would exclude positive test amounts.
2. Select **1 OF CEO**, then **Workflow · ordered or parallel**. Click
   the approval heading, then **Decision** below **Alternative**. If the
   approval is inside a Parallel group, selecting the group instead will put
   the entire group inside the first branch.
3. Keep **First Match**. In **Branch 1 · Edit condition** set **Amount EUR**,
   **GT**, **50000**. Select the Decision heading and set **On No Match** to
   **Workflow**. Select the new approval in that section and choose **Treasury**.
4. Choose **Validate**. In **Preview route**, try `{"amount":50000,"currency":"EUR"}` and then
   `{"amount":50000.01,"currency":"EUR"}`. Only the Treasury approval is
   active at the threshold. Only CEO is active above it.
5. Choose **Review draft**, then **Save workflow draft**. Use **Load as new version** to edit it or
   **Open in simulator** to try signatures without publishing.

Demo uses flat Entry criteria and inline V2 conditions. The server supplies
EQ, NE, IN and NOT_IN for Boolean fields, plus GT, GTE, LT, LTE, BETWEEN and
NOT_BETWEEN for numeric and text fields. V1 operators stay unchanged. A
draft or published execution plan pins the schema it uses. Use **Edit as new
version** for schema changes. The secure catalogue remains unavailable in Demo.

## Create and edit a route

Use a [secure tenant](v1-secure-host-configuration.md) with ReadSchema,
ReadPolicy, ReadGroup and EditPolicy. Configure [V2 operators](m1-criteria-editor.md)
for the schema version and create at least one group of signers. In Demo,
the local setup above provides the schema and groups.

1. Open **Approval Policies**, choose the schema and create a rule or use
   **Load as new version**. Set the name, priority and Entry criteria.
2. Select **Workflow · ordered or parallel**. With an approval selected, choose
   **Decision** in the palette to make that approval the first branch.
   To route an entire group, select it and choose **Decision** under **Node type**.
   A single In-Flow guard becomes an editable First Match Decision.
3. Select the Decision heading. Choose **First Match** to take the first true
   branch, or **Exclusive Match** to require at most one true branch.
   **Add branch** creates a new approval. Select the heading of a branch's
   first step, then use **Move up** or **Move down** to move its entire
   workflow with its condition. Keyboard focus follows the step.
4. **Edit condition** opens the shared [Boolean editor](m1-criteria-editor.md).
   Use a comparison, a nested expression or, in Secure, a published reference. **Back to**
   returns to the Decision. Apply or discard pending JSON before saving.
5. Select an approval to edit its signature requirements or wrap it with a
   new parent. Select a group to add children. Select a Decision to add
   branches containing any supported step. **Wrap selected step** adds a
   parent to a group or Decision. **Keep only child** removes a single-child
   wrapper after confirmation. The root is at depth zero. The server accepts
   up to 100 nodes, depth 8 and 12 children or branches per node.
6. Set **On No Match** for every Decision. It runs only if all evaluated
   conditions are false. An unknown routing result or exclusive ambiguity
   stops execution. A Decision selects at most one branch. Use independent
   Decisions inside a Parallel group when several approvals can apply.
7. For Sequence, Parallel and Alternative, use **On All Children Skipped**
   when every normal child could explicitly skip. This action belongs to the
   group. Pending approvals, rejections and errors cannot trigger it.
   **Workflow** creates a dedicated editable subtree outside the normal
   children. **Skip** produces no signature. **Error** stops the route.
   Each fallback can activate once per owner.
8. Check the distinct signature minimum. It defaults to one. The engine can
   enforce a higher floor. A skipped root can complete automatically only
   when the effective minimum is zero. Signatures from a collective backup
   cannot be pooled with those of the children it replaces.

## Check a draft before publication

Entering **Validate** or choosing **Validate workflow** checks the unsaved tree, signature requirements,
pinned references, Entry scope and ordered branch conditions. A proven
overlap in First Match warns about order. A proven exclusive overlap,
identical conditions, unreachable branches or a proven collective gap with
no action block publication. Independent Parallel branches may overlap.
Repeated requirements can still make a route infeasible. A potential
finding or an incomplete check leaves uncertainty. Runtime checks remain
in force.

**Preview route** also requires Simulate. Enter a JSON object with the
schema's required values. The server checks this policy's Entry and evaluates
the initial state with no signatures. The result shows branch outcomes,
selection, activity, errors and fallback triggers. Click a step ID to locate
it. A verified example can be replayed as a sample. Later Sequence steps can
remain inactive until earlier signatures arrive. The preview does not select
among competing policies, execute commands or persist an approval request.

For example, configure an amount condition `amount > 50000` on a Decision
inside Parallel. Choose Skip on no match and a Finance approval as the
group fallback. Preview `{"amount":50000}` to see the Decision skip and
Finance become active. Preview `{"amount":50001}` to see the ordinary
approval instead. Removing the collective fallback exposes a publication
blocker at the lower amount.

Choose **Save workflow draft** to retain a structurally valid version.
The checker can review the definition under **Rule versions**. Loading that
version again keeps its step IDs, order, references and fallback actions.
Replacing unsaved work prompts for confirmation. Navigating between Studio
pages keeps the editor open in memory. Use **Open in simulator** on the saved
version to [test commands and compare it with published rules](m1-decision-simulation.md).

## Contract and tests

`POST /api/workflows/inspect` accepts `schemaCode`, `schemaVersion` and an
`executionDocument` string in the [versioned draft format](m1-execution-persistence.md).
Pass legacy Entry rows as `flatCriteria` only when there is no Boolean Entry.
Omit `context` for static checks. Supply an object for preview. The response
includes `blocksPublication`, `incompleteReason`, `findings`, `effectiveMinimum`
and `nodes`, plus the preview outcome and feasibility when available.
The [OpenAPI document](../contracts/approval.openapi.yaml) defines the wire format.

- [Rule versions](../ui-tests/specs/policy-versions.spec.js) covers filtering,
  read-only diagrams, switching tabs and preserving unsaved changes.
- [Step controls](../ui-tests/specs/workflow-actions.spec.js) and
  [draft stages](../ui-tests/specs/workflow-steps.spec.js) cover the inspector,
  keyboard and menu actions, read-only review, validation and label persistence.
- [Demo HTTP tests](../tests/ApiTests.cs) and a [browser test](../ui-tests/specs/demo-decision.spec.js)
  cover inline conditions, routing thresholds, saving and catalogue isolation.
- [Secure HTTP tests](../tests/SecuredDecisionDesignerTests.cs) exercise
  the resolver, solver, engine, tenant permissions and publication checks.
- [Chromium tests](../ui-tests/specs/criteria-editor.spec.js) exercise
  branch ordering, nested edits, precision, revision roundtrips, unsaved
  protection and late responses with deterministic tenant fixtures.
- [Decision routing](m1-decision-routing.md) describes the runtime semantics.
