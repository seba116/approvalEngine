# M1.08 – Contextual criteria analysis

`ContextualCriteriaAnalyzer` produces static findings for a single schema version
and a shared context. Resolve published pins with `CriteriaResolver` before
analysis. Pass known entry and preceding branch outcomes as `scope`. Each
condition in that list must hold in the same context. Unsupported inputs,
including legacy criteria or unresolved pins, produce a potential finding with
the solver reason. The service is registered by the opt-in
`AddCriteriaAnalysis` extension from the [solver guide](m1-solver-poc.md).

| Operation | Finds |
| --- | --- |
| `AnalyzeExpression` | Impossibility of a complete expression, always-True expressions and removable children of AND/OR groups. Redundancy preserves the complete expression's three-valued result and structural Entry requirements. |
| `Compare` | Equivalence of complete expressions across True, False and Unknown within the supplied scope. |
| `AnalyzeEntry` | Policies that cannot be selected, ties at the highest matching priority, all-False gaps and Unknown results. |
| `AnalyzeDecision` | Unreachable branches, local overlaps, equivalent matching conditions, all-False gaps, Unknown during routing and missing fallback configuration. |
| `AnalyzeParallel` | Branches that can both be selected in different parallel Decisions. Equal caller-supplied requirement keys give a warning about potentially redundant approval requirements. |
| `AnalyzeCollectiveGap` | A shared context where every normal child explicitly skips. Pass a [composite workflow](m1-workflow-fallbacks.md) to derive nested Skip conditions, or supply known Skip conditions directly. |

## Publication findings

A proven contradiction in a complete expression, an unreachable Decision branch,
equivalent matching conditions within one Decision, or a proven Exclusive Match
overlap is a publication blocker. First Match overlap warns because order resolves
it. A Decision always needs a configured On No Match action. A proven collective
gap blocks when On All Children Skipped is missing. Configured Skip or Error
warn when that fallback can be reached, and a fallback workflow is informational.
The fallback workflow's own conditions and approval requirements need their own
analysis. Tautology and redundancy are warnings.

Each finding reports Proven, Potential or NoIssueDetected for the specific check.
Potential carries a timeout, resource, unsupported or error reason. It warns and
does not establish the absence of an issue. A satisfiable result carries a typed
context replayed through the runtime evaluator. For instance, an overlap includes
a shared witness and a failed equivalence check includes a counterexample.
Inconclusive reports can still contain previously proven findings.
`BlocksPublication` indicates known blockers in this report. Publication also
needs structural validation and checks outside this service.

## Context and routing

- First Match selects branch N when it is True and every earlier branch is
  False. A local overlap query evaluates both named conditions with the prefix
  before the first branch False, so the warning identifies which branch takes
  precedence. A later branch with an Unknown predecessor is unreachable under
  that scope.
- Exclusive Match requires one True branch and all peers False. Two True
  conditions prove a local conflict. An Unknown peer can also have its own
  unresolved routing finding.
- Entry selection requires determinate evaluations. A higher-priority True
  condition supersedes lower priorities. Every True condition tied at the
  highest matching priority remains eligible.
- All-False coverage gaps and Unknown routing are separate checks. An omitted
  optional field can witness Unknown. Only explicit, feasible Skip contributes
  to a collective gap. `CollectiveChild.FromDecision` describes Decisions
  with non-skipping matched branches. A workflow fallback of unknown behavior
  is treated as unknown. Use `SkipsWhen` for known nested outcomes.
- The analysis applies to one context snapshot. Supply only facts valid at the
  node being analyzed. A proven result is scoped to these facts.

The report shares the solver's configured duration across at most 512 checks.
Each query retains the existing bounds from M1.07. Remaining work after a budget
limit or cancellation is signaled by `IncompleteReason`.

[Studio](m1-criteria-editor.md) uses the service for expression checks and
comparisons. Publication rechecks named definitions, Entry expressions and
Decision paths. Runtime approvals use the frozen model independently.

## Verification

Run the semantic and solver conformance tests with the existing .NET project.

```sh
dotnet test tests/Approval.Tests.csproj -c Release --filter 'FullyQualifiedName~SemanticAnalysis|FullyQualifiedName~Conformance'
```

[SemanticAnalysisTests](../tests/SemanticAnalysisTests.cs) covers the contextual
checks for T-M1-08, CRI-08–10, CRI-13 and DEC-04. The shared conformance tests
exercise outcome exclusion with Z3 and the evaluator-backed test adapter.
