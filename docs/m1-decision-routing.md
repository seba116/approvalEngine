# M1.10 – Decision routing

A Decision selects a single subworkflow when execution reaches it. The selected
workflow must then satisfy its own requirements. For example, a payment above
100,000 can require a director **instead of** a manager. To require **both**,
use two separate Decisions in a Parallel. Each Decision can select one
requirement, and the existing allocator enforces distinct signers across them.

## Selection rules

| Mode | Conditions in configured order | Result |
| --- | --- | --- |
| First Match | False, True, any | Select the second branch. Leave later conditions unevaluated. |
| First Match | Unknown, True | Stop with `UnknownCriteria`. The first branch could have priority. |
| Exclusive Match | False, True, False | Select the second branch. |
| Exclusive Match | True, True, any | Stop with `AmbiguousDecision`. Two matches already prove a conflict. |
| Exclusive Match | True, Unknown | Stop with `UnknownCriteria`. Exclusivity is unresolved. |
| Either | All False | Apply the required On No Match action. |

First Match follows the supplied array order. IDs and policy priorities do
not affect branch precedence. Exclusive Match evaluates every condition in the
local Decision. A proven conflict takes precedence over an additional Unknown,
and the trace retains all evaluated results.

On No Match must explicitly select a dedicated fallback workflow, Skip or
routing error (`NoMatch`). A fallback workflow can contain another Decision.
A selected branch that skips, fails or lacks eligible signers never triggers a
second selection. Skipping cannot approve a request or win an Alternative.

## Engine example

This example uses resolved, inline In-Flow criteria. Replace the lookup with
the scoped published-version lookup for [named criteria](m1-named-criteria.md).

```csharp
using Approval;
using Op = Approval.BooleanComparisonOperator;

var schema = new Schema("PAYMENT", 1, [new("amount", "Amount", FieldKind.Number, [], [])]);
var binding = new CriteriaSchema(schema, new Dictionary<string, Op[]> { ["amount"] = [Op.Gt] });
WorkflowNode Step(string id, string actor) =>
    new(id, WorkflowNodeType.Approval, new(SignatureNodeType.User, actor));
DecisionBranch Above(decimal limit, WorkflowNode step)
{
    var test = new CriteriaExpression.Comparison("amount", Op.Gt, [new FieldValue.Number(limit)]);
    var condition = new CriteriaDefinition.BooleanCriteria(new CriteriaRoot.Conditional(test));
    return new(CriteriaResolver.Resolve(condition, binding, CriteriaUsage.InFlow, (_, _) => null), step);
}

var root = new WorkflowNode("payment", WorkflowNodeType.Decision)
{
    Decision = new(DecisionStrategy.FirstMatch, [
        Above(100000m, Step("director", "Dana")),
        Above(50000m, Step("manager", "Max"))
    ], new(NoMatchAction.Workflow, Step("officer", "Ola")))
};
var context = ContextProcessor.PrepareInitial(schema,
    new Dictionary<string, FieldValue> { ["amount"] = new FieldValue.Number(100000m) });
var groups = new Dictionary<string, string[]>();
var pending = Workflow.Evaluate(root, [], groups, context);
var approved = Workflow.Evaluate(root, [new("manager", "Max")], groups, context);
```

At exactly 100,000 the first comparison is False. The only active step in
`pending` is `manager`, and `approved.IsComplete` is true. At 50,000 the
fallback is `officer`. Above 100,000 only `director` opens. With Exclusive Match
the same overlapping thresholds would produce an ambiguity above 100,000.

## Execution and analysis

- Each branch uses its subworkflow root ID. All IDs, including fallback IDs,
  are unique within the tree. Resolve every condition against the same schema
  version, field domains and V2 permissions. The engine validates all branches
  before routing. The workflow limits are 12 normal branches per Decision,
  depth 8 with the root at depth 0, and 100 nodes including fallback trees.
- The [initial context](m1-workflow-execution.md) is frozen for the evaluation
  and feasibility search. Invalid fields and schema mismatches fail before
  routing. Missing optional fields use the shared three-valued evaluator.
- `Workflow.Evaluate` exposes states, active steps, completion and ordered
  Decision traces. A trace contains branch IDs, explanations and pinned
  references. A null explanation means evaluation stopped earlier. An inactive
  Decision has no trace. A false condition, an unselected branch and a skipped
  node have distinct representations.
- Only completed selected paths contribute signatures. Sequence order,
  disjoint allocation, historical final expressions and bounded feasibility
  checks remain in force. An active routing error blocks signatures, including
  attempts through another tied policy. Rejection eligibility uses active steps.
- [Contextual analysis](m1-contextual-analysis.md) accepts an executable node
  through `AnalyzeDecision(node, scope)`. Supply the entry and preceding
  conditions for that node. The analyzer uses the same expanded criteria and
  order. The runtime has no solver dependency. Analysis can also diagnose
  incomplete drafts, while the executable model requires an explicit action.

## Scope and verification

M1.10 covers the typed engine and detached request commands. The existing
HTTP and storage formats still accept the original workflow types. Composite
fallbacks follow in M1.11. An all-skipped composite currently fails closed
with `MissingCollectiveFallback`. Approval minima follow in M1.12, persistence
and replay evidence in M1.13, and graphical Decision editing in M1.15.

[DecisionRoutingTests](../tests/DecisionRoutingTests.cs) covers the 54
three-condition combinations across both modes, precedence, pins, schema
binding, fallback validation and replay of solver witnesses.
[DecisionWorkflowTests](../tests/DecisionWorkflowTests.cs) covers nested
activation, fallback, distinct allocation, errors, qualified step IDs and
request commands. These tests exercise T-M1-10, DEC-01–02, DEC-04–05,
DEC-13 and CRI-05/09.
