# M1.14 – Boolean criteria in Approval Studio

A policy maker can apply one expression at policy selection (Entry), another
inside a workflow (In-Flow), and share named fragments between them. The editor
uses the same version 2 documents, resolver and evaluator in all three places.

## Prepare a secure workspace

1. Use the [secure host](v1-secure-host-configuration.md) and select the intended
   tenant. Existing databases need the [catalogue](m1-named-criteria.md) and
   [execution storage](m1-execution-persistence.md) upgrades. The isolated demo
   keeps flat Entry criteria and supports [inline Decision conditions](m1-decision-designer.md#try-a-decision-in-demo)
   without access to the secure catalogue.
2. Select **Reusable Criteria** and a schema version. With ReadSchema, ReadPolicy
   and ManageSchema, choose the permitted operators for each field. Confirm
   **Set V2 permissions** once. This freezes that schema version. An omitted
   field cannot be used. V1 permissions remain separate.
3. With ReadPolicy, ReadSchema and EditPolicy, choose **New definition**, give
   it a name and build a condition. Choose **Save criteria draft**. A different
   authenticated principal with ReadPolicy and PublishPolicy can inspect and
   publish the exact revision in **Versions**. Each edit creates a new revision.
4. Choose **Reference** and select a published name, ID and version. The server
   validates every dependency against the consuming version, including schema
   code, operator permissions and value domains. Existing consumers keep their
   pinned versions.

## Edit and test an expression

- Choose a field and an allowed operator. IN and NOT_IN use one control per
  value. Numeric ranges allow a single lower bound. Both endpoints are
  inclusive. Numbers retain their JSON spelling across views. Use a current
  browser with JSON source access and `JSON.rawJSON` support.
- Changing a comparison to AND or OR wraps it. Add siblings, switch between
  AND and OR, or wrap a condition in NOT. **Ungroup** removes a unary wrapper.
  Tab to the controls and use the keyboard to add, move or remove conditions.
  Moving a row puts focus on the moved condition. The last child stays in place.
- **Structured** shows the actual V2 document. **Apply JSON** sends the original
  text for server validation and keeps the authored references. Invalid text
  stays editable. Apply or discard it before saving. Switching Studio pages
  retains work. Replacing a modified expression or leaving the page prompts
  before losing changes.
- Editing clears previous findings. Automatic checks follow graphical edits.
  **Validate criteria** runs an immediate check. The server reports structural
  errors, contradictions, tautologies, redundancy and any incomplete analysis.
  A verified example is a context replayed through the evaluator. A potential
  finding or timeout leaves uncertainty.
- **Compare and test** can compare with another published definition. Entry
  compares two equal-priority policies. In-Flow compares two First Match
  branches in the displayed order with Skip as the fallback. This hypothetical
  comparison is independent of publication of the individual definition.
  With Simulate permission, **Run test** evaluates the first expression using
  the provided JSON context. The trace lists each expanded path and its True,
  False or Unknown outcome. Missing optional fields may yield Unknown. A final
  Unknown stops live routing. Missing mandatory fields, unknown keys and
  invalid values are input errors.

## Use the editor on a policy

Under **Approval Policies**, **Use Boolean Entry** converts existing flat rows
to an explicit AND for review. Check optional fields and operator grants before
saving. An empty flat list remains a legacy match-all until the maker opts in.
For an explicit match-all choose **unconditional** on an eligible schema.
Mandatory Entry field coverage is checked after expanding references. Existing
priorities and ties still apply. The simulator and request view show the
server's Entry trace.

A combination policy keeps its signature expression. For an autonomous workflow,
**Add In-Flow condition** places a single First Match Decision around the
workflow. The displayed On No Match action is Error. Loading a saved execution
tree exposes the conditions in nested Decisions, including fallback workflows.
Saving preserves branch order, step IDs, fallback actions and signature minima.
Use the [Decision designer](m1-decision-designer.md) to change the workflow
structure and fallback actions.

## API and verification

`POST /api/criteria/analyze` takes the same schema key, usage and document as
[resolve](m1-named-criteria.md), plus optional `compareWith` and `context`
objects. It requires ReadSchema and ReadPolicy, plus Simulate to evaluate
context. A check writes no approval requests. The following example assumes a
numeric amount with V2 NE permission.

```json
{
  "schemaCode": "payment",
  "schemaVersion": 1,
  "usage": "entry",
  "document": {
    "semanticsVersion": 2,
    "mode": "conditional",
    "expression": {"kind":"comparison","fieldKey":"amount","op":"NE","values":[0]}
  },
  "context": {"amount": 5}
}
```

On `POST /api/rules`, set `executionDocument` to a serialized version 1 object
with the above document under `entry` and send `policy.criteria` as an empty
array. Omit `entry` to retain flat matching. A branch uses the same document
under `condition`. The server binds the exact schema, permissions and transitive
pins. Publication resolves dependencies again and checks for proven blockers,
including contradictions and unreachable branches under known Entry and
ancestor Decision conditions. Approval execution uses frozen definitions
without consulting the solver.

The API packages the [analysis adapter and license](m1-solver-poc.md) for
authoring. Linux x64 is the tested native platform. Full simulation and replay
scenarios follow in M1.16.

[Tenant API tests](../tests/SecuredCriteriaEditorTests.cs) use the secure HTTP
stack with temporary databases. [Studio tests](../ui-tests/specs/criteria-editor.spec.js)
use Chromium with deterministic tenant responses for permissions, editing,
revision round trips and delayed validation. These checks cover T-M1-14.
They do not certify accessibility or production deployment.
