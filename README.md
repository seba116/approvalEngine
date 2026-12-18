# Generic Approval Engine

The Generic Approval Engine is a standalone .NET 10 prototype for configuring and simulating approval rules. Given a business context and a set of proposed signers, it shows **which rules apply and whether the signers satisfy them**.

## Project context

The **Analyser Finologee BKO** discussion began with a corporate banking project in which customers would aggregate accounts held at other banks. It raised two separate design questions. The first was how to scope a user's permissions to a resource such as an account or card. The second was how to determine whether a group of signers collectively meets an approval rule for a particular operation. This repository implements the collective approval prototype. The host application remains responsible for resource permissions, individual signer eligibility, and execution of the operation.

The configuration model reflects the two levels discussed. **Platform configuration** defines what each approval type can evaluate, such as a payment amount or a document's metadata. **Corporate configuration** defines signatory groups and versioned rules for those types. The seeded payment and document scenarios use demo thresholds, actor names, and groups.

## What you can do

- **Define a use case** by registering a versioned schema with typed context fields, allowed operators, and required fields.
- **Compose [Boolean criteria in Approval Studio](docs/m1-criteria-editor.md)** for policy selection and workflow conditions, with versioned references and server validation on secure tenants.
- **[Design Decision routes](docs/m1-decision-designer.md)** with ordered branches, dedicated fallback workflows and a read-only preview of the initial route.
- **[Simulate a Decision workflow](docs/m1-decision-simulation.md)** to compare a draft with published rules, inspect signature allocation or verify a saved request.
- **Maintain approval groups** and refer to named groups or individual users in a signature expression.
- **Version and publish rules** through a maker/checker workflow, with a record of each publication.
- **Simulate an approval** and inspect the winning rules, the signer allocation that satisfied each rule, and the configuration used.
- **Save and replay business scenarios** against the published configuration or a draft, with recorded outcomes and execution history.

## Run locally

See [PostgreSQL and saved requests](docs/m1-postgresql.md) to test a payment across a restart, run a separate secure sandbox or configure PostgreSQL integration tests.

Install the **.NET 10 SDK**. The repository requests SDK `10.0.100` and allows newer feature bands within .NET 10. The web application serves its own HTML, CSS, and JavaScript. Node.js is needed only for the browser test suite.

Start the explicitly isolated demo application from the repository root. Secure mode is the default and fails closed without production database and OIDC configuration; see [secure host configuration](docs/v1-secure-host-configuration.md).

```sh
dotnet run --project Approval.Api/Approval.Api.csproj --no-launch-profile -- --Approval:Mode Demo --urls http://127.0.0.1:5080
```

Open [Approval Studio](http://127.0.0.1:5080). Existing `/index.html` bookmarks redirect to Studio. See the [Classic migration guide and test mapping](docs/m1-classic-retirement.md) for the corresponding pages and workflow attachment steps.

To try a [Decision in Demo](docs/m1-decision-designer.md#try-a-decision-in-demo), go to **Approval Policies** → **New rule** → **Workflow · ordered or parallel**, select the approval to route and click **Decision** under **Add step**. Inline conditions, route preview and draft simulation work with the local demo groups. Reusable criteria and Boolean Entry require a secure tenant.

With this direct launch, the app creates `approval-demo.db` in the working directory. When the database contains no schemas, it seeds the demo schemas, groups, and published rules. Later runs reuse the stored configuration.

To start with a separate SQLite file, set the `DemoApproval` connection string in PowerShell before running the app.

```powershell
$env:ConnectionStrings__DemoApproval = 'Data Source=approval-demo.db'
```

Use an unused filename when you want a fresh set of fixtures. To return to the default file, clear that environment variable before restarting.

### Run with Podman

With the Podman machine running, deploy the PostgreSQL demo from the repository root using PowerShell.

```powershell
.\scripts\redeploy-podman.ps1 -DatabaseProvider PostgreSQL
```

Add `-WithPgAdmin` to [browse the PostgreSQL tables in pgAdmin](docs/m1-postgresql.md#browse-tables-with-pgadmin) at <http://127.0.0.1:5050>. The script registers **Approval Engine**, automatically forwards its port to Windows, and prints the commands to retrieve both passwords locally.

The script builds `localhost/generic-approval-engine:local`, replaces the `approval-engine` container and keeps PostgreSQL data in `approval-engine-postgres-data`. With no provider argument, new installations use PostgreSQL. Existing SQLite installations keep their original volume unless explicitly switched. The PostgreSQL demo starts with a separate dataset. Use `-DatabaseProvider SQLite` to return to SQLite. The optional `-DataVolume` parameter selects a SQLite volume. Both providers accept `-Image`, `-ContainerName` and `-Port`.

Choose **Simulator → Saved requests → Start approval request** to persist a request against published policies. Copy the generated **Request ID** for reload and historical replay. **Start simulation** stays temporary.

Open the UI at <http://127.0.0.1:5080> and the contract at <http://127.0.0.1:5080/openapi.yaml>. The container serves the UI and API together.

On Windows, the Podman machine may keep published ports inside its VM. The redeploy script starts hidden, localhost-only SSH forwards for the application port and, when `-WithPgAdmin` is used, the pgAdmin port. It reuses matching existing forwards, so no separate SSH command is needed. The forwards remain available while the Podman machine is running.

## Try the seeded scenarios

1. Open **Approval Policies** and select **PAYMENT_VALIDATION v1** in **Approval flow**. **Rule versions** lists payment rules across their schema versions and shows each rule's status.
2. Open **Simulator**, enter amount `100000`, select currency `EUR`, and click **Start simulation**. Search for **John** in **Signers**, select him, and click **Evaluate**. The simulator shows **Approved (true)**. Open **Result details** to see that **Standard EUR** approved the payment.
3. Change the amount to `150000`, click **Start simulation** again, and evaluate with John alone. **High value EUR** is selected and the decision is denied.
4. Add **Sarah** and evaluate again. John and Sarah satisfy the two-person CEO requirement.
5. To try the alternative path at `150000`, remove **Sarah** and select **John**, **Alice**, and **Bob**. John fills the CEO requirement, and Alice and Bob fill the two Treasury slots.

To try the document rule, select **DOCUMENT_SIGNATURE v1**, enter type `CONTRACT`, value `750000`, and legal review `true`. Click **Start simulation**. Choose **John** and **David** to see a denial, then add **Emma** to see an approval. David belongs to both Directors and Legal. The rule requires two distinct Directors and a third signer from Legal.

### Seeded policies

| Use case | Policy | Priority | Context criteria | Signatures |
| --- | --- | ---: | --- | --- |
| `PAYMENT_VALIDATION` v1 | Standard EUR | 0 | EUR and amount from 0 through 100,000, inclusive | 1 CEO |
| `PAYMENT_VALIDATION` v1 | High value EUR | 20 | EUR and amount from 100,000.01 through the supported decimal maximum, inclusive | 2 CEOs, or 1 CEO and 2 Treasury members |
| `DOCUMENT_SIGNATURE` v1 | Standard document | 0 | Any valid document context | 1 Director |
| `DOCUMENT_SIGNATURE` v1 | Legal review | 10 | `legalReview` is true | 1 Director and 1 Legal member |
| `DOCUMENT_SIGNATURE` v1 | High value contract | 20 | Type `CONTRACT` and value greater than 500,000 | 2 Directors and 1 Legal member |

| Group ID | Demo members |
| --- | --- |
| `CEO` | John, Sarah |
| `Treasury` | John, Alice, Bob |
| `Directors` | John, Sarah, David |
| `Legal` | David, Emma |

The seeded payment schema requires `amount` and `currency` in the context. As requested in the design discussion, every payment rule under that schema must include an amount criterion and `BETWEEN` is the only allowed amount operator. The seeded document schema instead requires `documentType`, `contractValue`, and `legalReview` in the context. These requirements belong to their respective schema versions.

## Configure a use case

### Schema and groups

A schema is identified by its `code` and positive integer `version`. Each field has a unique key within that schema, a display label, a kind, an operator allowlist, and an options array. Open **Schemas**, click **New schema**, expand **Advanced JSON** and paste the following schema. Click **Register schema version**.

```json
{
  "code": "INTERNAL_REVIEW",
  "version": 1,
  "fields": [
    {
      "key": "category",
      "label": "Category",
      "kind": "string",
      "operators": ["EQ", "IN"],
      "options": ["STANDARD", "SENSITIVE"],
      "requiredInContext": true,
      "requiredInRule": false
    }
  ]
}
```

- Use `string`, `number`, or `boolean` for field kinds. Supply values as the corresponding JSON types.
- `requiredInContext` defaults to `true`. `requiredInRule` defaults to `false`. A field required in every rule must also be required in the context.
- The browser uses the `options` list for choices on string and number fields. Boolean fields offer true and false. A nonempty options list constrains criterion values at draft and publish time. The simulation API checks context presence and type. If a rule evaluates a criterion whose field is missing, evaluation returns an error even when the schema marks that field optional.
- In **Groups & signers**, create `Reviewers` with members `Alex, Sam`. Saving an existing group ID replaces its membership. Evaluations use the current membership.

### Rule configuration and publication

**Approval Policies** opens on **Rule versions**. Each card identifies a rule version, status, priority, and schema version. Search by rule name or version and filter by status. **View details** shows the entry criteria and a read-only diagram. Use the expand icon for a larger diagram or **More options** → **View definition** for JSON.

**New rule** and **Load as new version** open the **Policy designer** tab. Switching tabs keeps unsaved edits in memory. The version card continues to show the stored rule. Saving a draft and publishing it are separate operations.

Try a combination rule in Demo.

1. In **Approval Policies**, select **INTERNAL_REVIEW v1**, click **New rule**, and enter a name such as **Sensitive review**.
2. Add the criterion `category EQ SENSITIVE`. Set the signature expression to `N_OF`, group `Reviewers`, count `2`. Open **Definition preview** to review the generated policy JSON.
3. Enter a simulated maker name and click **Save draft**. A new rule begins at version 1. **Load as new version** loads an existing rule into the builder. Saving creates the next version under the same ID.
4. Return to **Rule versions**. In Demo, open **Checker settings** beside the status filter and enter a nonblank checker name different from the maker. Expand the draft and click **Publish**. The app revalidates the draft, marks an earlier published version of the same rule as `Superseded`, and records the publication in the audit table. Those updates commit together.
5. In **Simulator**, set the category to **SENSITIVE**, click **Start simulation**, select Alex and Sam, and click **Evaluate**. The result should be approved. Try one signer or switch the category to **STANDARD** to see a denial when this is the only rule for the use case.

Choose **All statuses** to include superseded and retired versions in the rule list. A database constraint allows one published version per rule ID. Different rule IDs can be published for the same use case.

## How decisions work

The engine validates the request against the specified schema, then evaluates the published rules for that use case. Each rule combines its criteria with logical AND. A rule with an empty criteria array matches any valid context. The engine considers only the highest-priority matching rules. If several rules tie, satisfying any one of their signature expressions approves the input. If none of the top-priority expressions is satisfied, the decision is denied. A valid context with zero matching rules also produces a denial.

Priority addresses the overlap raised in the design discussion. If a general payment rule and a stricter high-value rule both match, assigning the high-value rule a higher priority prevents the general rule from approving that payment. Two matching rules at the same priority are alternatives, so the weaker rule can still approve. Checking that ranges cover the intended inputs and that overlaps reflect the intended policy remains a configuration task.

Field kinds, criterion operators, and signature node types are enums in C#. The API uses the existing JSON names, including `number`, `BETWEEN`, and `N_OF`.

| Field kind | Operators allowed when registering a schema |
| --- | --- |
| `number` | `EQ`, `IN`, `GT`, `GTE`, `LT`, `LTE`, `BETWEEN` |
| `string` | `EQ`, `IN`, `GT`, `GTE`, `LT`, `LTE`. Ordering uses case-sensitive ordinal comparison. |
| `boolean` | `EQ`, `IN` |

Each field controls the subset available to its rules. `BETWEEN` takes two inclusive bounds, `IN` takes one or more values, and the remaining operators take one value. Previously registered schemas retain their saved operator lists and comparison behavior.

| Signature node | Requirement |
| --- | --- |
| `USER` | The named user signed. |
| `N_OF` | At least `n` distinct members of the named group signed. |
| `ALL_OF` | Every member of the named, nonempty group signed. |
| `AND` | Every child can be satisfied with disjoint signer allocations. |
| `OR` | At least one child can be satisfied. |

`USER`, `N_OF`, and `ALL_OF` use `target` for a user name or group ID. `AND` and `OR` use `children` and can be nested. Validation permits 1–12 children per composite node and a maximum depth of 8 with the root at depth 0. Validation also checks that the current group memberships make the overall expression satisfiable. During evaluation the resolver backtracks through signer choices so a shared group member can be allocated where needed. Duplicate signer entries and group memberships count once per user.

All rules in an evaluation must use the requested schema version. If published rules for the same use case reference different versions, simulation returns `Mixed schema versions`. Keep active rules for a use case aligned when changing its schema.

## Business regression tests

1. Open **Test Cases** and set the use case, context values and signer checkboxes.
2. Enter a **Suite** and **Case name**, choose the **Expected decision**, then click **Save test case**. The saved case captures the current simulator inputs.
3. In **Regression Tests**, choose **Published** or a draft under **Configuration**. Use **Run case** for one saved case or **Run suite** for the named suite. Use **Refresh cases and history** if a newly saved draft is missing from the selector.
4. Open **Test Results** to review execution results or select **Details** on a history entry. **Load inputs** restores a case to the simulator.

A draft run first evaluates the published baseline. It then evaluates again with the selected draft replacing the published version of the same rule ID, while retaining the other published rules. A new draft with no published version is added for that comparison. The draft must belong to the case’s use case and its version must be compatible with the case and the other active rules. For draft runs, use a suite whose cases share that use case and schema version.

The test passes when the evaluated `approved` value equals the expected decision. Execution history stores the input, outcome, and evaluated configurations, or an error when evaluation fails. The selected draft stays in draft status throughout the run.

## HTTP API

Secure hosts support [named, versioned Boolean criteria](docs/m1-named-criteria.md). Existing secure SQLite databases require the explicit named criteria migration before startup.

All routes below are served by the same application as the browser UI. Send JSON bodies with `Content-Type: application/json`. Rule, test-case, and execution row responses contain a `json` field that is a serialized JSON string.

The [OpenAPI 3.0.3 YAML contract](contracts/approval.openapi.yaml) is the source of truth. The API serves it at `/openapi.yaml` and derives the JSON representation at `/openapi.json`. Simulation context is an object keyed by field name. Each value is a JSON number, string, or boolean. The registered schema identified by `code` and `schemaVersion` supplies the expected type and requiredness of each named field. Inside the engine, context values and criterion operands use typed C# values. Numeric values use `decimal`.

### Regenerate the controller contract

Edit `contracts/approval.openapi.yaml` first, then run these commands from the repository root.

```sh
dotnet tool restore
dotnet tool run nswag run nswag.json
dotnet build Approval.slnx
```

NSwag generates the server controller, interface and DTOs into Approval.Contracts/obj/Generated/Approval.g.cs during build. The facade implements the generated interface and the API registers it through dependency injection. Generated output is not checked in; the pinned tool and OpenAPI specification are the source of truth.

| Method and path | Request or result |
| --- | --- |
| `GET /api/schemas` | Lists registered schemas. |
| `POST /api/schemas` | Registers a schema with `code`, `version`, and `fields`. |
| `GET /api/groups` | Returns a map from group ID to member names. |
| `PUT /api/groups/{id}` | Creates or replaces a group's membership. The body is a JSON array of names. |
| `GET /api/rules` | Lists rule rows and their versions and statuses. |
| `POST /api/rules` | Saves a draft. Send `code`, `schemaVersion`, `policy`, and `actor`. Omit `id` or send `null` to create a rule. Supply its existing ID to create a new version. |
| `POST /api/rules/{id}/{version}/publish` | Publishes a draft. Send `{"name":"checker"}` with a checker name distinct from the maker. |
| `POST /api/simulate` | Evaluates the published rules for a request with `code`, `schemaVersion`, `context`, and `signers`. |
| `GET /api/test-cases` | Lists saved business test cases. |
| `POST /api/test-cases` | Saves `name`, `suite`, `input` in the simulation request format, and boolean `expectedApproved`. |
| `GET /api/test-executions` | Lists stored business test executions. |
| `POST /api/test-executions` | Runs cases filtered by optional `caseId` and `suite`. An empty body object selects all cases. Provide both `draftId` and `draftVersion` for a draft comparison. |

A policy contains `name`, integer `priority`, a `criteria` array of objects with `key`, `op`, and `values`, and an `expression` tree.

### Example simulation request

With the app running locally on port 5080, run this request from PowerShell.

```powershell
$inputJson = @'
{
  "code": "PAYMENT_VALIDATION",
  "schemaVersion": 1,
  "context": { "amount": 150000, "currency": "EUR" },
  "signers": ["John", "Alice", "Bob"]
}
'@

$result = Invoke-RestMethod -Method Post `
  -Uri 'http://127.0.0.1:5080/api/simulate' `
  -ContentType 'application/json' `
  -Body $inputJson

$result | ConvertTo-Json -Depth 10
```

The seeded configuration returns `approved: true` and selects **High value EUR**. Each entry in `selected` includes the rule ID, version, name, priority, and `used`. A null `used` means the signers could not satisfy that selected rule. The response also includes the considered rule versions under `configuration` and the current group membership under `groups`.

## Architecture and storage

```mermaid
flowchart LR
    Browser["Approval Studio"] --> API["ASP.NET Core API"]
    Client["HTTP client"] --> API
    API --> Engine["Approval.Engine class library"]
    API --> Store["EF Core store"]
    Store --> DB[("PostgreSQL or SQLite")]
```

| Path | Responsibility |
| --- | --- |
| [Approval.slnx](Approval.slnx) | Solution containing the API, engine, and test projects. |
| [Approval.Api/](Approval.Api/) | ASP.NET Core MVC host, generated controller contract, controller actions, JSON adapters, demo data and storage configuration. |
| [Approval.Engine/](Approval.Engine/) | Standalone .NET 10 library with schema and policy models, context preparation, validation, rule selection, and signature resolution. |
| [Store.cs](Approval.Infrastructure/Store.cs) | EF Core model, row types, keys, and indexes. |
| [studio.html](Approval.Api/wwwroot/studio.html) | Approval Studio for schemas, groups, policies, simulation, requests and regression tests. |
| [tests/](tests/) | xUnit engine, HTTP API, PostgreSQL and SQLite persistence tests. |
| [ui-tests/](ui-tests/) | Playwright Chromium tests of the browser UI and live API. |
| [.github/workflows/generic-approval-ci.yml](.github/workflows/generic-approval-ci.yml) | GitHub Actions build and test workflow. |

PostgreSQL and SQLite use relational tables for schema fields, allowed operators and options, rule criteria and typed operands, group memberships, audit entries, and business test cases and executions. Signature nodes store parent and sibling positions to reconstruct the expression tree. Numeric operands retain their exact decimal text so SQLite floating-point conversion cannot change a threshold.

Schemas use `(Code, Version)`, rules use `(Id, Version)`, and groups use `(Customer, Id)` as their keys. The isolated demo uses the fixed customer identifier `demo`. Test executions reference the saved case and retain the rule versions, outcomes, signer allocations, and group membership used for each evaluation. The API builds its existing `json` response fields from these records.

On startup, the app detects the previous JSON-based SQLite schema and converts it in one transaction. If a record cannot be migrated, startup fails and SQLite rolls back the database changes. Keep a backup of an existing database or Podman volume before upgrading.

### Engine project

The [engine project](Approval.Engine/Approval.Engine.csproj) builds independently with `dotnet build Approval.Engine/Approval.Engine.csproj`. It takes typed inputs and has no ASP.NET Core, EF Core, or JSON dependencies.

| Component | Responsibility |
| --- | --- |
| [Schema.cs](Approval.Engine/Schema.cs) | Defines approval types, schema versions, field kinds, and allowed operators. |
| [SchemaValidator.cs](Approval.Engine/SchemaValidator.cs) | Checks schema definitions before registration. |
| [Policy.cs](Approval.Engine/Policy.cs) and [PolicyValidator.cs](Approval.Engine/PolicyValidator.cs) | Define rules and signature expressions, and validate them against the schema and group memberships. |
| [ContextProcessor.cs](Approval.Engine/ContextProcessor.cs) | Prepares a typed context and checks required fields and their types. |
| [Engine.cs](Approval.Engine/Engine.cs) | Finds matching rules, applies priority, and searches for valid signer allocations. |

A .NET caller can pass a dictionary of typed values to `ContextProcessor.Prepare`, then pass the prepared context, rule versions, signers, and groups to `Engine.Evaluate`. The host supplies configuration from its own storage. The web app supplies it from its configured database and handles maker/checker publication.

## Payment API integration discussed

The discussion explored two ways to embed approval in a payment workflow. These are design options. The current HTTP API exposes configuration, simulation, and business test execution.

| Option | Proposed boundary |
| --- | --- |
| Dedicated approval service | The payment service owns the payment order and its execution. A separate service owns the approval request, collected signatures, and decision. The payment service stores the approval request ID and correlates it with the payment ID and exact payment version. HTTP registration and polling can reconcile state while message infrastructure is unavailable. |
| Embedded .NET SDK | The payment service evaluates synchronously in-process using versioned configuration. It owns the transaction boundary and can persist approval state alongside the payment. The SDK and approval request persistence would need to be implemented. |

Both options require a durable approval request tied to a specific payment version, with a record of the rules, memberships, and inputs used for the decision. The prototype's business test history supports inspecting a simulation and its configuration. A production workflow would also need to track signatures and approval state throughout the payment lifecycle.

## Run the engineering tests

Run the xUnit suite from the repository root.

```sh
dotnet test tests/Approval.Tests.csproj
```

The suite includes the [M1.07 criteria solver proof of concept](docs/m1-solver-poc.md).
Its native Z3 tests target Linux x64. The API packages the adapter for Studio authoring. Approval execution remains independent of Z3.

Run the browser suite with Node.js and npm installed. CI uses Node.js 22.

```sh
dotnet build Approval.Api/Approval.Api.csproj --configuration Release
cd ui-tests
npm install
npx playwright install chromium
npm test
```

Playwright starts the Release build on an available loopback port with a temporary database. Set [APPROVAL_TEST_POSTGRES](docs/m1-postgresql.md#automated-checks) to test against PostgreSQL locally. GitHub Actions runs the .NET and browser suites in separate jobs with disposable PostgreSQL 17 services. It uploads the .NET TRX results and the Playwright HTML report and failure artifacts when available.

## Prototype scope

- The demo uses a single customer, caller-supplied maker and checker names, and simulated signers. Production use would require authenticated identities, authorization, tenant isolation, and integration with the live approval process.
- The engine evaluates an approval decision. Payment execution and legal electronic signatures are outside the prototype scope.
- Saved execution details help inspect an individual test run. Versioned membership, immutable production policy snapshots, and a complete audit trail remain open.
- Database migrations, rule-overlap analysis, and concurrency hardening remain open.

## Architecture boundaries

- Approval.Engine is the pure domain (existing project name retained).
- Approval.Application owns use cases, persistence ports and application records.
- Approval.Infrastructure implements persistence using EF Core with PostgreSQL or SQLite.
- Approval.Contracts owns the NSwag-generated server controller, interface and transport DTOs.
- Approval.Facade adapts transport models to application models and maps responses back.
- Approval.Api hosts thin controllers and composes dependencies.

The facade uses JSON converters to preserve polymorphic field values and decimal representations. It exposes the existing response shapes through the generated server stub. The application stores approval data in relational records.


## Durable approval requests and ordered workflows

A combination policy can collect signatures in any order or use an attached workflow. For an attachment, the combination expression remains the final requirement. Approval leaves reference a subtree of the expression using a zero-based slash-separated path. An empty path references the root. A workflow policy instead defines a requirement on each approval step. Sequence, Parallel and Alternative compose these leaves. Existing policies without a workflow retain unordered signature collection. Equal highest-priority policies remain independent alternatives.

For new ordered policies use **Workflow · ordered or parallel**. For a saved combination draft, [**Configure order**](docs/m1-classic-retirement.md) attaches signature paths before publication by a separate checker. In **Simulator**, use the isolated draft or published simulation to try a command sequence. **Start approval request** creates a durable request for a resource ID and version. Reload it by ID to collect signatures and inspect the audit history. The server checks actor eligibility and feasibility on every signature.

The [execution state and initial context guide](docs/m1-workflow-execution.md) describes the node states, field provenance and context revision returned by the request API.

The [Decision routing guide](docs/m1-decision-routing.md) covers First Match, Exclusive Match and nested branches. See [persistent Decisions](docs/m1-execution-persistence.md) for the versioned draft API, SQLite migration and command retries. Use the [Studio designer](docs/m1-decision-designer.md) to edit the route.

The [workflow fallback guide](docs/m1-workflow-fallbacks.md) explains how to handle an all-skipped Sequence, Parallel or Alternative and resume a fallback without repeating its actions.

The [completion guide](docs/m1-completion.md) explains which signatures count, when an Alternative wins and how concurrent approval and rejection commands are handled.

| Operation | Endpoint |
| --- | --- |
| Attach draft workflow | POST /api/approval-requests/workflows/{ruleId}/{version} |
| Start request | POST /api/approval-requests |
| Retrieve request | GET /api/approval-requests/{id} |
| Apply command | POST /api/approval-requests/{id}/commands |

The OpenAPI contract defines the request and response models. NSwag generates the controller and DTOs; the existing facade maps them to application types. Commands include a unique command ID and expected request version. A replay with the same command payload returns the current request; a stale version or conflicting payload is rejected.

Persistence uses normalized request, context, rule reference, workflow node, group membership and event tables. Requests retain exact policy versions and copied memberships and workflow definitions. Request events have an explicit ordering. No JSON snapshot or event storage is required.

Studio supports both unordered evaluations and ordered request simulations. Workflow attachment is currently once per draft version; create a new draft version to revise a definition. Feasibility search is bounded and may reject unusually complex configurations. This remains a demo: production requires authenticated actors, resource authorization, tenant isolation, start idempotency, automatic expiry and operational concurrency testing. Do not treat demo cancellation or rejection commands as production authorization.
