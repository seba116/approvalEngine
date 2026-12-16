# M1.12 – Approval and rejection

The engine makes an approval decision from one successful allocation for one
selected policy version. A structurally complete node can still leave the
request in progress. Inspect `WorkflowExecution.Completion` for the effective
rules, distinct signers, winning Alternative branches and any automatic reason.

## Minimum signatures

The policy minimum defaults to 1. The engine allows approval without signatures
only if explicitly configured to do so. The effective minimum is the larger of
the policy minimum and the engine floor.

| Engine allows approval without signatures | Policy minimum 0 | Policy minimum 1 | Policy minimum 3 |
| --- | --- | --- | --- |
| No (default) | 1 | 1 | 3 |
| Yes | 0 | 1 | 3 |

Even with an effective minimum of zero, automatic approval requires an
explicit root [Skip](m1-workflow-fallbacks.md), no signatures, no outstanding
final expression and valid routing. The start transition records the reason
`RootSkipped`, the policy identity and version, both settings and the fallback
activations. A pending approval, missing signer or routing error cannot trigger
automatic approval. All selected workflows are checked for routing errors.

## Which signatures count?

Consider a choice between CFO followed by CEO, and three Directors. The
policy requires three distinct signatures. Add Risk as an independent
mandatory step to see how the same choice can produce a different winner.

| Required work | Signatures received | Result |
| --- | --- | --- |
| Choice | CFO, CEO | Directors can still sign |
| Choice | CFO, CEO, D1 | Pending, D1 belongs to another path |
| Choice | CFO, CEO, D1, D2, D3 | Directors win with D1, D2, D3 |
| Choice and Risk | CFO, CEO, a distinct Risk signer | Officers win with Risk contributing the third signature |

```csharp
using Approval;

var groups = new Dictionary<string, string[]> { ["Directors"] = ["D1", "D2", "D3"] };
WorkflowNode Step(string id, string actor) =>
    new(id, WorkflowNodeType.Approval, new(SignatureNodeType.User, actor));
var choice = new WorkflowNode("choice", WorkflowNodeType.Alternative, Children: [
    new("officers", WorkflowNodeType.Sequence, Children: [Step("finance", "CFO"), Step("executive", "CEO")]),
    new("board", WorkflowNodeType.Approval, new(SignatureNodeType.NOf, "Directors", 3))]);
var rules = new CompletionRules(minimumDistinctSignatures: 3);
WorkflowSignature[] officers = [new("finance", "CFO"), new("executive", "CEO")];
var pending = Workflow.Evaluate(choice, officers, groups, rules: rules);

var flow = new WorkflowNode("flow", WorkflowNodeType.Parallel, Children: [choice, Step("risk", "Emma")]);
var done = Workflow.Evaluate(flow, [.. officers, new("risk", "Emma")], groups, rules: rules);
```

Here `pending.ActiveSteps` contains only `board`. In `done.Completion` the
winner for `choice` is `officers` and the signers are CEO, CFO and Emma.
A signer shared by two mandatory allocations can fill only one of them.
The allocator retains Sequence order and checks any final expression against
the same set of signers. Tied policies and OR branches qualify independently.
An N-of-1 step contributes one signer even if more members are available.

## Validation and commands

- Supply the same bound rules to validation, evaluation, feasibility and
  restoration. `PolicyValidator.Validate` checks unordered policies.
  `Workflow.Validate(root, groups, rules, ...)` checks a resolved workflow.
  Reject proven infeasibility before publication. For conditional workflows,
  validate the actual route again at request time.
- `Workflow.Assess` reports Feasible, Infeasible or Undetermined for the
  frozen input. The existing limit is 10,000 prefixes. `CanComplete` throws on
  exhaustion. Configuration and technical errors propagate separately.
  Commands require a feasible continuation without reserving future signers.
  If Alice alone can approve as Manager, and Alice or Emma can approve Risk,
  signing Risk as Alice is refused. Emma can sign Risk, leaving Alice eligible.
- A rejection requires an eligible actor on an active requirement. The secure
  host also checks permission, tenant and principal identity. Within the
  transaction the service refreshes a tracked request and its committed events,
  then checks command identity, version and terminal status. Rejection closes
  all work. A retry of the same rejection adds no event.

## Version boundary

An omitted `RuleCandidate.MinimumDistinctSignatures` preserves
[legacy local closure](m1-workflow-execution.md). An explicit minimum on a new
version binds the extended rules. The engine permission comes from the
trusted snapshot. Historical versions and active requests keep their original
semantics. The new configuration and completion evidence apply to the typed
engine and detached command path. Durable storage of Decisions, settings,
command outcomes and evidence follows in M1.13. HTTP and Studio authoring
are separate work. Dynamic authority and purpose counters belong to M2/M3.

[T-M1-12 engine and command tests](../tests/CompletionTests.cs) and
[SQLite concurrency tests](../tests/TerminalCommandTests.cs) exercise these rules.
