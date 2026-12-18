# M1.16 · Simulating and verifying Decisions

Use **Simulator** in Approval Studio to try an approval path before publishing
a policy. To verify a past decision, use the saved request ID and its frozen
inputs. The [designer preview](m1-decision-designer.md) covers the initial
route of a single definition. The simulator selects policies and processes a
sequence of commands.

## Choose a run

| Studio action | Configuration | Effect |
| --- | --- | --- |
| Start simulation with Published | Current published policies for the schema | Isolated run |
| Start simulation with a draft | Replace one policy with the chosen draft revision, keep other published policies | Isolated run |
| Compare with published | Replay the same input and attempts on a fresh published baseline | Read-only comparison |
| Saved requests → Start approval request | Current published policies | Saves the request. Subsequent submitted commands affect it. |
| Reload request | Saved request and its original inputs | Reconstructs the saved view. Authorized users can continue an open request. |
| Verify historical replay | Saved request and its original inputs | Re-executes accepted events and checks the recorded evidence. Read only. |

1. From **Approval Policies**, use **Open in simulator** on a published rule or a
   saved draft. Or choose **Approval flow** above **Input data** in
   **Simulator**, then select a configuration.
   Policy priority and Entry still apply. Opening a policy never forces it to win.
2. Fill in the schema fields. Enter decimal amounts as written. Studio uses
   lossless JSON in supported browsers to preserve adjacent decimal values.
   If the matching policies require steps,
   **Approval request simulator** also asks for the resource ID and version.
   For a payment, enter the payment ID and the revision being approved.
   Click **Start simulation**. The request, audit history and command timeline
   are temporary. Reloading the page clears them.
3. For a combination rule, use **Signers** to search and select multiple names,
   then click **Evaluate**. For a workflow, select one **Signer**. Check the
   suggested **Step** or choose an open step when several are available.
   Choose an action and click **Simulate command**. **Workflow progress**
   highlights the target and **Audit history** lists the accepted events.
   **Frozen input and versions** shows the selected policies, context, field
   origins and group memberships. Changing the context starts a new setup.
4. Inspect the command timeline after each attempt. A refusal leaves the
   version, active steps and recorded signatures unchanged. Choose another
   actor or step to try again. A routing or configuration error can prevent a
   run from starting.
5. On a draft, **Compare with published** shows both policy selections,
   the initial state, each attempt, branch results and the final allocation.
   The comparison preserves command order and expected versions. It translates
   step IDs only across revisions of the same policy. A removed step may be
   refused. Later commands may then encounter a stale version.

### Saved requests and identifiers

To exercise the full storage path, [start PostgreSQL and reload a payment across a restart](m1-postgresql.md#test-a-payment-across-a-restart).

**Resource version** identifies the revision supplied by the calling system.
For example, payment `PAY1235` might be at revision `1` before an edit and
revision `2` after it. The engine includes this value in the frozen inputs.
It does not query the payment system for changes. The request version advances
with each accepted command while the resource version stays fixed.

Choose **Saved requests** to create a persistent request with published
policies. **Start approval request** creates a new request each time. The
database stores the request, its accepted events and the command journal.
This mode exposes the server-assigned **Request ID**. Use it with **Reload request** to continue
working or **Verify historical replay** to inspect the original decision.
A repeated command with the same command ID and payload on the same request
does not apply twice. Studio generates a new command ID for each submission.
In a secure session, commands on a saved request use the authenticated
identity and its permissions. Only isolated runs allow a hypothetical signer.

### Read the evidence

Each reached Decision shows its mode, ordered conditions, reference versions
and selected workflow or fallback. A condition can be true, false or unknown.
`NotEvaluated` means the evaluator did not need that condition, for example
after a successful First Match. A false branch and an unvisited branch have
different explanations. Exclusive Match rejects ambiguous routing.

A **No Match** activation belongs to one Decision. **All Children Skipped**
belongs to its enclosing composite and fires only when every normal child
skips. Pending work still counts as work. The timeline shows newly activated
fallbacks at the command that reached them. The routing panel also retains
earlier activations. On approval, check the winning policy version, effective
minimum, allocated signers, Alternative winners and any automatic approval
reason. Eligible users and collected signatures alone do not prove completion.

## Example · overlapping payment thresholds

Create a Parallel with three single-branch First Match Decisions. Use the same
numeric `amount` field and select **Skip** for each **On No Match**. Configure
**On All Children Skipped** on the Parallel to run a Finance Officer approval.

| Condition | Approval |
| --- | --- |
| amount > 50,000 | Manager |
| amount > 100,000 | Director |
| amount > 300,000 | CFO |

Each active role requires its own distinct signer in this example. The strict
comparisons give the following expected approvals. The neighbors use the
nearest representable .NET decimal on each side, with a 96-bit coefficient.

| Amount | Distance to neighbor | Just below | Exact | Just above |
| ---: | ---: | --- | --- | --- |
| 25,000 | 10⁻²⁴ | Officer | Officer | Officer |
| 50,000 | 10⁻²⁴ | Officer | Officer | Manager |
| 75,000 | 10⁻²⁴ | Manager | Manager | Manager |
| 100,000 | 10⁻²³ | Manager | Manager | Manager + Director |
| 150,000 | 10⁻²³ | Manager + Director | Manager + Director | Manager + Director |
| 300,000 | 10⁻²³ | Manager + Director | Manager + Director | Manager + Director + CFO |
| 350,000 | 10⁻²³ | Manager + Director + CFO | Manager + Director + CFO | Manager + Director + CFO |

Place that Parallel between Risk and Operations in a Sequence. At 50,000,
signing Risk opens the Finance Officer step, even if Risk already meets the
global minimum. At 75,000 the same signature opens Manager. Only after the
financial step completes can Operations sign. A Skip contributes no signatures.
Zero-signature approval needs explicit permission from both engine and policy.

### Why there is no multiple-match Decision

First Match expresses precedence. Exclusive Match requires disjoint branches.
Independent conditions can overlap intentionally, as the payment example
shows. Assign each requirement its own single-branch Decision with an explicit
no-match action. For any fixed input with definite Boolean results, each true
condition activates exactly its workflow and each false condition skips.
A Parallel therefore requires the entire active set. This composition keeps
ordering, completion, signer allocation and collective fallback visible in the
existing workflow nodes. The same construction extends one condition at a time
within the engine's workflow limits.

Use Sequence when all applicable checks must happen in order, for example
optional Compliance, Legal and Procurement reviews. Use Alternative when one
complete path suffices, for example two Directors or a CFO, followed by CEO
outside the Alternative. A skipped path cannot win. Unknown values and routing
errors follow the [Decision rules](m1-decision-routing.md).

## Turn a run into a regression case

After simulating actions with explicit approval steps, choose **Review as test
case**. Studio transfers the input and ordered actions. Supply the expected
acceptance or refusal and status for every action, the final expected decision,
suite and case name. Review the expectations independently against the policy
before saving. A wrong intermediate expectation fails the case even when the
final approval matches. Unordered signatures without step IDs use the existing
combination test editor.

Choose the draft or published configuration when running cases. Saving cases
and running suites writes test records and result history. It creates no live
approval requests. A test rerun uses the configuration selected for that run.
Only historical verification uses the original saved request bindings.

## HTTP behavior and limits

- `POST /api/approval-simulations` requires `Simulate`. Supply `input` in the
  request start format and `commands` as an ordered array of up to 100 attempts.
  For a draft, supply both `draftId` and `draftVersion`. The server uses the
  shared request preparation, routing, eligibility and completion logic.
  A simulation ID cannot be used to retrieve a saved request.
- Start with an empty command array. Resend the full list and the returned
  `replay.basis` as `expectedBasis` on subsequent calls. A change to the
  bound input, policy plans or memberships can invalidate the run. Restart
  after a conflict. Each call creates a fresh temporary start ID and time.
- Set `captureRefusals` to true to retain refused attempts in `replay.frames`.
  By default a refusal ends the call with an error. Repeating an identical
  command ID and payload returns the original frame marked duplicate without
  another activation. Changing its payload causes a conflict. Security checks
  for the endpoint apply regardless of this option.
- `GET /api/approval-requests/{id}` requires `ReadRequest`.
  `POST /api/approval-requests/{id}/replay` also requires `Simulate` and
  takes no body. It checks the stored journal and compares status, version
  and evidence at every accepted transition using the frozen manifest,
  context, policy definitions and groups. It excludes refused attempts.
  A missing frozen start, inconsistent evidence or more than 100 accepted
  commands prevents verification. No current policy is substituted.
- Test case creation, reading history and running tests use `ManageTests`,
  `ReadTests` and `RunTests` respectively. The [HTTP contract](../contracts/approval.openapi.yaml)
  defines the payloads and response types.

## Verification

[Secure HTTP tests](../tests/SecuredSimulationTests.cs) exercise 21 amounts in
both configurations, compare nested runs with live commands, reloads and
historical verification, and check isolation, permission boundaries and
incorrect expectations. [Composition tests](../tests/DecisionCompositionTests.cs)
enumerate 680 combinations of one to four conditions and offered signer sets,
including a collective fallback. These bounded examples cannot establish
correctness for all workflows. [Chromium tests](../ui-tests/specs/decision-simulation.spec.js)
cover precision, refusals, comparison, review, historical verification and
late responses.
