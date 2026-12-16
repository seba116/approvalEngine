# M1.11 – Workflow fallbacks

A fallback is a separate action on its owner. A [Decision](m1-decision-routing.md)
uses **On No Match** when every condition is False. A Sequence, Parallel or
Alternative uses **On All Children Skipped** only when every normal child has
explicitly returned `Skipped`.

| Owner | Effect of an explicit Skip |
| --- | --- |
| Sequence | Continue in order until the next pending step or the end. |
| Parallel | Require every remaining approval with distinct signers. |
| Alternative | Wait for a completed path. A skipped path cannot win. |

An inactive or unselected node, a pending signature, an unavailable signer,
an unresolved condition, a routing error and a rejected request cannot count
as Skip. A local fallback applies even if another part of the workflow has
already collected signatures.

## Example

A payment can require several financial approvals. Each Decision checks the
same initial amount. A Finance Officer signs only when all three Decisions
skip. The comparisons use strict greater-than thresholds.

| Amount | Required financial signatures |
| --- | --- |
| 25,000 or 50,000 | Finance Officer |
| 75,000 or 100,000 | Manager |
| 150,000 or 300,000 | Manager and Director |
| 350,000 | Manager, Director and CFO |

```csharp
using Approval;
using Op = Approval.BooleanComparisonOperator;

var schema = new Schema("PAYMENT", 1, [new("amount", "Amount", FieldKind.Number, [], [])]);
var binding = new CriteriaSchema(schema, new Dictionary<string, Op[]> { ["amount"] = [Op.Gt] });
WorkflowNode Step(string id, string actor) =>
    new(id, WorkflowNodeType.Approval, new(SignatureNodeType.User, actor));
WorkflowNode Above(decimal limit, WorkflowNode step)
{
    var test = new CriteriaExpression.Comparison("amount", Op.Gt, [new FieldValue.Number(limit)]);
    var tree = new CriteriaDefinition.BooleanCriteria(new CriteriaRoot.Conditional(test));
    var condition = CriteriaResolver.Resolve(tree, binding, CriteriaUsage.InFlow, (_, _) => null);
    return new("if-" + step.Id, WorkflowNodeType.Decision)
    {
        Decision = new(DecisionStrategy.FirstMatch, [new(condition, step)], new(NoMatchAction.Skip))
    };
}

var financial = new WorkflowNode("financial", WorkflowNodeType.Parallel, Children: [
    Above(50000m, Step("manager", "Max")),
    Above(100000m, Step("director", "Dana")),
    Above(300000m, Step("cfo", "Cam"))
])
{
    OnAllChildrenSkipped = new(NoMatchAction.Workflow, Step("officer", "Ola"))
};
var input = ContextProcessor.PrepareInitial(schema,
    new Dictionary<string, FieldValue> { ["amount"] = new FieldValue.Number(25000m) });
var groups = new Dictionary<string, string[]>();
var pending = Workflow.Evaluate(financial, [], groups, input);
var signed = Workflow.Evaluate(financial, [new("officer", "Ola")], groups, input);
```

Only `officer` is active in `pending`. The three Decisions and the Parallel
have four distinct fallback activations. After Ola signs, `signed.IsComplete`
is true and `signed.FallbacksSince(pending.Fallbacks)` is empty.

## Configuration and propagation

Both triggers use `WorkflowFallback`. Only the Workflow action takes a
subworkflow. Its root has its own unique ID, participates in tree depth and
size validation, and sits outside the normal child list. Use `Subworkflows()`
to enumerate all configured paths, including the fallback.

- **Workflow** runs the selected subtree with the same context and groups.
  Its signatures participate in the owner's ordered, disjoint allocation.
  If that subtree skips, the owner propagates Skip to its parent once.
- **Skip** propagates the skipped state. A root Skip must pass the
  [approval checks](m1-completion.md) before automatic approval is possible.
- **Error** stops routing with `NoMatch` or `AllChildrenSkipped`.

On No Match is mandatory. A missing collective action is a publication blocker
when a collective gap is proven. Reaching an unconfigured gap at runtime
returns `MissingCollectiveFallback`. Pass the composite and any known entry
or path conditions to [AnalyzeCollectiveGap](m1-contextual-analysis.md).
It evaluates the normal children under one shared context, including nested
selection, explicit Skip and fallback paths. An inconclusive analysis does
not establish that every context is covered.

## Replay and verification

`Workflow.Evaluate` is pure. Its `Fallbacks` collection describes the
execution so far. The identity of each activation is the qualified owner ID
within this frozen request. Its trigger, action and optional workflow root
must agree across evaluations. `Workflow.Restore` checks the complete set of
previously recorded activations against the frozen definition, initial
context, memberships and committed signature history supplied by the caller.
It rejects missing, duplicate, unexpected or conflicting activation data.

For a new accepted command, `RequestExecution` returns only the newly reached
activations. Retry, rejection and look-ahead searches issue none. The caller
must commit the transition atomically with the request. This slice covers
the in-memory engine and command path. Database storage of Decision definitions
and activation evidence is scheduled for M1.13.

T-M1-11 exercises DEC-04 and DEC-06–09 through
[workflow tests](../tests/WorkflowFallbackTests.cs),
[replay and rejection tests](../tests/WorkflowFallbackReplayTests.cs)
and [collective gap analysis](../tests/CollectiveFallbackAnalysisTests.cs).
