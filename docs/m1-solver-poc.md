# M1.07 – Criteria solver proof of concept

This experiment covers T-M1-07 in [#24](https://github.com/seba116/approvalEngine/issues/24)
and CRI-10 through CRI-14 in [#9](https://github.com/seba116/approvalEngine/issues/9).
It asks whether a **single context** can give each supplied Entry or InFlow condition
its requested result. Priority, overlap severity, publication decisions and other
contextual checks belong to M1.08. Runtime approval and HTTP endpoints are unchanged.

## Run locally

Use the .NET 10 SDK on Linux x64. The official
[Microsoft.Z3 4.11.2](https://www.nuget.org/packages/Microsoft.Z3/4.11.2) package
specifies `libgomp.so.1` on Linux (`libgomp1` on Ubuntu). It includes matching
.NET Standard 2.0 bindings and `runtimes/linux-x64/native/libz3.so`. Version
4.12.2 omits that Linux library. The adapter pins 4.11.2 and excludes its Windows
build target. No system Z3 installation or network solver service is required.
The [MIT notice](../Approval.Analysis.Z3/LICENSE-Z3.txt) from the
[package source revision](https://github.com/Z3Prover/z3/blob/8e6f17ebd011a352b3e67fcec03dcd4378a1472c/LICENSE.txt)
is copied with the adapter and must accompany redistributed copies.

```sh
dotnet restore Approval.slnx
dotnet tool restore
dotnet test tests/Approval.Tests.csproj -c Release --no-restore --filter 'FullyQualifiedName~Constraint|FullyQualifiedName~Conformance'
```

The regular GitHub Actions backend job runs these tests as part of the full suite.
On Linux x64 the native smoke test checks the loaded library path in
`/proc/self/maps`, the reported version, the license and both satisfiable and
unsatisfiable queries. Other operating systems and architectures need separate
qualification. Since M1.14 the API packages the adapter through `Approval.Authoring` for
[Studio checks and publication](m1-criteria-editor.md). Ship `LICENSE-Z3.txt`
with the native library. Approval execution never invokes the solver.

## Use from an analysis host

`Approval.Analysis` depends only on `Approval.Engine`. It owns the neutral
`IConstraintSolver` contract, query preparation and runtime replay.
`Approval.Analysis.Z3` provides the optional adapter and DI registration.
Use `services.AddCriteriaAnalysis(configuration)` and resolve
`CriteriaAnalysisService`. The configuration keys are `CriteriaAnalysis:Solver`
(default `Z3`) and `CriteriaAnalysis:TimeoutMs` (1–60000, default 5000).
Another provider can register a keyed singleton implementing `IConstraintSolver`.
An unknown key fails resolution. Direct constructor injection works independently
of this registration.

```csharp
var result = analysis.Check(schema, [
    new CriteriaCondition(entry, CriteriaUsage.Entry, CriteriaTruth.True),
    new CriteriaCondition(branch, CriteriaUsage.InFlow, CriteriaTruth.Unknown)
], cancellationToken);
```

Pass validated BooleanTreeV2 definitions for the same consuming schema. Resolve
published pins with `CriteriaResolver.Resolve` in the caller's scope and pass
the resulting `Definition`. The service revalidates every root and its usage.
Set `ExcludeExpected` to accept either of the other two root outcomes.
See [M1.08 contextual analysis](m1-contextual-analysis.md) for publication findings.

| Result | Meaning |
| --- | --- |
| Satisfiable | Every requested outcome was reproduced with the same typed witness by `CriteriaEvaluator`. Only an explicit indeterminate root can satisfy an Unknown target. |
| Unsatisfiable | No context in the supported schema domain satisfies all requested outcomes together. |
| Inconclusive | Timeout, cancellation, budget exhaustion, unsupported input (including legacy or unresolved criteria), or an unknown solver result. |
| Error | Invalid structure, adapter failure, or rejected witness. |

Only Satisfiable carries a witness. Inconclusive and Error cannot establish safety.
Omission means optional absence. A required field must have a valid value even if
the conditions never mention it. An all-False query and a query requesting
Unknown express distinct situations.

## Why integer ranks preserve comparisons

Every supported leaf compares one scalar to constants. Each field therefore needs
one representative for each distinct endpoint and each nonempty interval between
endpoints, including the two tails. Replacing a value by its representative
preserves the ordering and equality of **every** comparison in the query.
The converse holds because every representative is a legal value. This argument
depends on the current operators. Field-to-field comparisons or arithmetic would
require another encoding.

- Numbers use the exact `System.Decimal` minimum, endpoints and their immediate
  successors. For each of the 29 scales the successor calculation finds the
  least strictly larger coefficient fitting 96 bits, using integer arithmetic
  and signed floor division. The smallest candidate across all scales wins.
  There is no candidate above `decimal.MaxValue`.
- Strings use ordinal UTF-16 order. The minimum is the empty string and the
  immediate successor of a string is that string followed by U+0000.
- Booleans have two values. An explicit options list restricts any domain to its
  allowed values. Numerically equal spellings share a rank while the witness
  retains an accepted spelling. Unrepresentable options yield Inconclusive.

Each field gets one shared integer variable ranging over those ranks. Only
optional fields admit rank −1. A comparison encodes two predicates, present
and matching, and present and failing. If both are false the outcome is Unknown.
Negation swaps predicates. AND requires all true predicates for True and any
false predicate for False. OR uses any true predicate and all false predicates.
This preserves Strong Kleene semantics without rewriting conditions into DNF.

## Limits and evidence

The existing per-document bounds apply (depth 16, 1024 nodes, 4096 operands).
The proof of concept additionally caps a query at 64 conditions, 256 fields,
4096 expression occurrences, 16384 options and operands combined and 1048576
UTF-16 code units for keys, options and operand spellings. Z3 has an independent
resource limit of 1000000 units per check and a fresh native context per call.
The elapsed budget includes preparation and replay. Cancellation interrupts
native search. Late proofs are discarded. Managed work and third-party adapters
must cooperate with time limits, so the deadline is not a process kill switch.

| Criteria | Automated evidence |
| --- | --- |
| CRI-10, CRI-14 | [Shared conformance suite](../tests/ConstraintConformanceTests.cs) runs the same outcomes against Z3 and a bounded test-only enumerator using the runtime evaluator. Covers the payment overlap, truth tables, all ten operators, optional absence, one-sided bounds and finite options. |
| CRI-12 | [Exact domain tests](../tests/ConstraintDomainTests.cs) cover adjacent positive and negative decimals, scale transitions, extrema, equivalent spellings and ordinal strings. |
| CRI-10–13 | [Adapter tests](../tests/ConstraintAdapterTests.cs) cover dependency isolation, native loading, keyed selection, pinned criteria, bad witnesses, invalid inputs, timeouts, cancellation, unsupported domains and technical failures. |

Future adapters should derive a test class from `ConstraintConformanceTests`
and supply their implementation through its `Solver` property. The enumerator
is limited to 512 search nodes and exists only in the test assembly.
