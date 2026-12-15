using Approval.Application.Security;

namespace Approval.Application;

public enum RequestStatus { Pending, InProgress, Approved, Rejected, Cancelled, Expired }
public sealed record StartApprovalRequest(string Code, int SchemaVersion,
    Dictionary<string, FieldValue> Context, string ResourceId, string ResourceVersion, string Actor);
public sealed record RequestEvent(Guid CommandId, string Action, string Actor, DateTimeOffset At, string? StepId = null);
public sealed record RequestSnapshot(string Code, int SchemaVersion,
    Dictionary<string, FieldValue> Context, RuleCandidate[] Rules, Dictionary<string, string[]> Groups, PolicySelectionExplanation[]? Selection = null);
public sealed record RequestCommand(Guid CommandId, int ExpectedVersion, string Action, string Actor, string? StepId = null);
public sealed record RequestView(Guid Id, string ResourceId, string ResourceVersion,
    int Version, RequestStatus Status, RequestSnapshot Snapshot, RequestEvent[] Events, WorkflowNode[]? Workflows = null);

public sealed class ApprovalRequestRow
{
    public string? SelectionJson { get; set; }
    public Guid Id { get; set; }
    public string Customer { get; set; } = "demo";
    public string ResourceId { get; set; } = "";
    public string ResourceVersion { get; set; } = "";
    public int Version { get; set; }
    public RequestStatus Status { get; set; }
    public string Code { get; set; } = "";
    public int SchemaVersion { get; set; }
    public List<RequestContextRow> Context { get; set; } = [];
    public List<RequestRuleRow> Rules { get; set; } = [];
    public List<RequestGroupRow> Groups { get; set; } = [];
    public List<RequestEventRow> Events { get; set; } = [];
}

public sealed class RequestContextRow
{
    public string Key { get; set; } = "";
    public FieldKind Kind { get; set; }
    public string Value { get; set; } = "";
    public static RequestContextRow From(string key, FieldValue value) => new()
    {
        Key = key, Kind = value.Kind, Value = value switch
        {
            FieldValue.Number n => n.SourceText ?? n.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
            FieldValue.Text t => t.Value,
            FieldValue.Boolean b => b.Value ? "true" : "false",
            _ => throw new ArgumentException("Unknown field type")
        }
    };
    public FieldValue ToValue() => Kind switch
    {
        FieldKind.Number => FieldValue.Number.Parse(Value),
        FieldKind.String => new FieldValue.Text(Value),
        FieldKind.Boolean => new FieldValue.Boolean(bool.Parse(Value)),
        _ => throw new InvalidOperationException("Unknown field type")
    };
}

public sealed class RequestRuleRow
{
    public Guid RuleId { get; set; }
    public int RuleVersion { get; set; }
    public List<RequestWorkflowNodeRow> WorkflowNodes { get; set; } = [];
}

public sealed class RequestWorkflowNodeRow
{
    public string Id { get; set; } = "";
    public string? ParentId { get; set; }
    public int Position { get; set; }
    public WorkflowNodeType Type { get; set; }
    public string? ExpressionPath { get; set; }
    public List<WorkflowRequirementRow> Requirements { get; set; } = [];
}

public sealed class WorkflowRequirementRow
{
    public int Position { get; set; }
    public int? ParentPosition { get; set; }
    public SignatureNodeType Type { get; set; }
    public string? Target { get; set; }
    public int Count { get; set; }
    public bool HasChildren { get; set; }
    public static List<WorkflowRequirementRow> Flatten(Node node)
    {
        var rows = new List<WorkflowRequirementRow>();
        void Add(Node n, int? parent)
        {
            var position = rows.Count;
            rows.Add(new() { Position = position, ParentPosition = parent, Type = n.Type, Target = n.Target, Count = n.N, HasChildren = n.Children != null });
            foreach (var child in n.Children ?? []) Add(child, position);
        }
        Add(node, null);
        return rows;
    }
    public static Node Build(List<WorkflowRequirementRow> rows)
    {
        Node Read(WorkflowRequirementRow n) => new(n.Type, n.Target, n.Count,
            n.HasChildren ? rows.Where(c => c.ParentPosition == n.Position).OrderBy(c => c.Position).Select(Read).ToArray() : null);
        return Read(rows.Single(n => n.ParentPosition == null));
    }
}

public sealed class RequestGroupRow
{
    public string Name { get; set; } = "";
    public List<RequestMemberRow> Members { get; set; } = [];
}
public sealed class RequestMemberRow
{
    public string Name { get; set; } = "";
}
public sealed class RequestEventRow
{
    public int Position { get; set; }
    public Guid CommandId { get; set; }
    public string Action { get; set; } = "";
    public string Actor { get; set; } = "";
    public DateTimeOffset At { get; set; }
    public string? StepId { get; set; }

}

public sealed class ApprovalRequestService(IApprovalRepository repository, ApprovalExecutionScope? execution = null)
{
    private ApprovalExecutionScope Scope => execution ?? ApprovalExecutionScope.Demo;
    private async Task<RequestView> View(ApprovalRequestRow row)
    {
        var rules = new List<RuleCandidate>();
        var workflows = new List<WorkflowNode>();
        foreach (var reference in row.Rules)
        {
            var rule = await repository.Find<RuleRow>(reference.RuleId, reference.RuleVersion)
                ?? throw new InvalidOperationException("Missing referenced policy version");
            var policy = rule.ToPolicy();
            rules.Add(new RuleCandidate(rule.Id, rule.Version, rule.Code, rule.SchemaVersion, policy));
            if (reference.WorkflowNodes.Count > 0)
                workflows.Add(Qualify(BuildWorkflow(reference.WorkflowNodes, policy.Expression), rule.Id, rule.Version));
        }
        return new(row.Id, row.ResourceId, row.ResourceVersion, row.Version, row.Status,
            new RequestSnapshot(row.Code, row.SchemaVersion,
                row.Context.ToDictionary(x => x.Key, x => x.ToValue()), rules.ToArray(),
                row.Groups.ToDictionary(x => x.Name, x => x.Members.Select(m => m.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray()),
                row.SelectionJson is null ? null : System.Text.Json.JsonSerializer.Deserialize<PolicySelectionExplanation[]>(row.SelectionJson, ApprovalJson.CreateOptions())),
            row.Events.OrderBy(x => x.Position).Select(x =>
                new RequestEvent(x.CommandId, x.Action, x.Actor, x.At, x.StepId)).ToArray(), workflows.ToArray());
    }

    // Configuration is attached once to an unpublished policy version, then frozen by publication.
    public async Task ConfigureWorkflow(Guid ruleId, int version, RequestWorkflowNodeRow[] nodes)
    {
        Scope.Demand(ApprovalPermission.EditPolicy);
        await using var tx = await repository.BeginTransactionAsync();
        var rule = await repository.Find<RuleRow>(ruleId, version);
        if (rule is null || rule.Customer != Scope.Customer || rule.Status != "Draft")
            throw new ArgumentException("Workflow configuration requires a draft policy");
        if (await repository.Find<PublishedWorkflowRow>(ruleId, version) is not null)
            throw new InvalidOperationException("Workflow already configured for this version");
        ValidateWorkflow(nodes, rule.ToPolicy().Expression, (await repository.List<GroupRow>(g => g.Customer == Scope.Customer)).ToDictionary(g => g.Id, g => g.GetMembers()));
        repository.Add(new PublishedWorkflowRow { RuleId = ruleId, RuleVersion = version, Nodes = nodes.ToList() });
        await repository.SaveChangesAsync();
        await tx.CommitAsync();
    }

    public static void ValidateWorkflow(RequestWorkflowNodeRow[] nodes, Node? expression, IReadOnlyDictionary<string, string[]> groups)
    {
        if (nodes.Length is < 1 or > 100 || nodes.Select(n => n.Id).Distinct().Count() != nodes.Length)
            throw new ArgumentException("Invalid workflow nodes");
        var visited = new HashSet<string>();
        void Visit(RequestWorkflowNodeRow node, int depth)
        {
            if (depth > 8 || !visited.Add(node.Id)) throw new ArgumentException("Invalid workflow tree");
            foreach (var child in nodes.Where(n => n.ParentId == node.Id)) Visit(child, depth + 1);
        }
        var roots = nodes.Where(n => n.ParentId == null).ToArray();
        if (roots.Length != 1) throw new ArgumentException("One workflow root required");
        Visit(roots[0], 0);
        if (visited.Count != nodes.Length) throw new ArgumentException("Disconnected workflow nodes");
        foreach (var n in nodes)
        {
            if (n.Type == WorkflowNodeType.Approval && nodes.Any(c => c.ParentId == n.Id))
                throw new ArgumentException("Approval cannot contain workflow children");
            if (n.Type != WorkflowNodeType.Approval && n.ExpressionPath != null)
                throw new ArgumentException("Composite cannot reference signature expression");
        }
        if (nodes.Any(n => n.Position < 0) || nodes.GroupBy(n => (n.ParentId, n.Position)).Any(g => g.Count() > 1))
            throw new ArgumentException("Workflow sibling positions must be unique and nonnegative");
        try
        {
            var workflow = BuildWorkflow(nodes.ToList(), expression);
            foreach (var n in nodes)
            {
                if (expression is null && n.Type == WorkflowNodeType.Approval && (n.Requirements.Count == 0 || n.ExpressionPath != null))
                    throw new ArgumentException("Direct step requirement required");
                if (n.Type != WorkflowNodeType.Approval && n.Requirements.Count != 0)
                    throw new ArgumentException("Composite cannot have a signature requirement");
                if (n.Requirements.Count > 0) PolicyValidator.ValidateExpression(WorkflowRequirementRow.Build(n.Requirements), groups);
            }
            if (!Workflow.CanComplete(workflow, [], groups, expression))
                throw new ArgumentException("Workflow cannot satisfy the policy");
        }
        catch (Exception e) when (e is IndexOutOfRangeException or NullReferenceException or FormatException or OverflowException)
        { throw new ArgumentException("Invalid signature expression path", e); }
    }

    public async Task<RequestView> Start(StartApprovalRequest input)
    {
        Scope.Demand(ApprovalPermission.StartRequest);
        input = input with { Actor = Scope.AssertActor(input.Actor) };
        await using var tx = await repository.BeginTransactionAsync();
        var row = await Prepare(input, requireAuthenticatedPolicy: Scope.Secured);
        repository.Add(row);
        await repository.SaveChangesAsync();
        await tx.CommitAsync();
        return await View(row);
    }

    public async Task<RequestView> Simulate(StartApprovalRequest input, Guid? draftId, int? draftVersion, RequestCommand[] commands)
    {
        Scope.Demand(ApprovalPermission.Simulate);
        if (draftId.HasValue != draftVersion.HasValue || draftVersion is <= 0)
            throw new ArgumentException("Draft identity and positive version must be supplied together");
        if (commands.Length > 100) throw new ArgumentException("At most 100 simulation commands");
        var row = await Prepare(input, draftId, draftVersion);
        foreach (var command in commands)
            await Transition(row, command);
        return await View(row);
    }

    private async Task<ApprovalRequestRow> Prepare(StartApprovalRequest input, Guid? draftId = null, int? draftVersion = null,
        bool requireAuthenticatedPolicy = false)
    {
        if (string.IsNullOrWhiteSpace(input.ResourceId) ||
            string.IsNullOrWhiteSpace(input.ResourceVersion) || string.IsNullOrWhiteSpace(input.Actor))
            throw new ArgumentException("Resource identity, version and actor are required");
        var schema = await repository.Find<SchemaRow>(input.Code, input.SchemaVersion)
            ?? throw new ArgumentException("Unknown schema");
        var context = ContextProcessor.Prepare(schema.ToSchema(), input.Context);
        var rows = await repository.List<RuleRow>(r => r.Customer == Scope.Customer &&
            r.Code == input.Code && r.SchemaVersion == input.SchemaVersion && r.Status == "Published");
        if (requireAuthenticatedPolicy && rows.Any(r => !repository.HasAuthenticatedPublication(r)))
            throw new InvalidOperationException("Published configuration requires authenticated identity reconciliation.");
        if (draftId.HasValue)
        {
            var draft = await repository.Find<RuleRow>(draftId.Value, draftVersion!.Value);
            if (draft is null || draft.Customer != Scope.Customer || draft.Code != input.Code ||
                draft.SchemaVersion != input.SchemaVersion || draft.Status != "Draft")
                throw new ArgumentException("Invalid draft");
            rows.RemoveAll(r => r.Id == draft.Id);
            rows.Add(draft);
        }
        var rules = rows.Select(r => new RuleCandidate(r.Id, r.Version, r.Code, r.SchemaVersion, r.ToPolicy())).ToArray();
        var selected = Engine.SelectPolicies(context, rules).ToArray();
        var selection = Engine.ExplainSelection(context, rules);
        if (selected.Length == 0) throw new ArgumentException("No matching policy");
        var groups = (await repository.List<GroupRow>(g => g.Customer == Scope.Customer))
            .ToDictionary(g => g.Id, g => g.GetMembers());
        var definitions = await repository.List<PublishedWorkflowRow>();
        if (!selected.Any(rule => {
            var definition = definitions.SingleOrDefault(d => d.RuleId == rule.Id && d.RuleVersion == rule.Version);
            return definition is null
                ? Engine.Resolve(rule.Policy.Expression, groups.Values.SelectMany(x => x).ToHashSet(), groups).Any()
                : Workflow.CanComplete(BuildWorkflow(definition.Nodes, rule.Policy.Expression), [], groups, rule.Policy.Expression);
        })) throw new InvalidOperationException("No selected policy has a feasible approval path");
        var row = new ApprovalRequestRow
        {
            Id = Guid.NewGuid(), Customer = Scope.Customer, ResourceId = input.ResourceId, ResourceVersion = input.ResourceVersion,
            Version = 1, Status = RequestStatus.Pending,
            Code = context.Code, SchemaVersion = context.SchemaVersion,
            SelectionJson = System.Text.Json.JsonSerializer.Serialize(selection, ApprovalJson.CreateOptions()),
            Context = context.Values.Select(x => RequestContextRow.From(x.Key, x.Value)).ToList(),
            Rules = selected.Select(x => new RequestRuleRow { RuleId = x.Id, RuleVersion = x.Version,
                WorkflowNodes = definitions.Where(d => d.RuleId == x.Id && d.RuleVersion == x.Version)
                    .SelectMany(d => d.Nodes).Select(n => new RequestWorkflowNodeRow {
                        Id = n.Id, ParentId = n.ParentId, Position = n.Position,
                        Type = n.Type, ExpressionPath = n.ExpressionPath, Requirements = n.Requirements.Count == 0 ? [] : WorkflowRequirementRow.Flatten(WorkflowRequirementRow.Build(n.Requirements)) }).ToList() }).ToList(),
            Groups = groups.Select(x => new RequestGroupRow { Name = x.Key,
                Members = x.Value.Distinct().Select(m => new RequestMemberRow { Name = m }).ToList() }).ToList(),
            Events = [new RequestEventRow { Position = 0, CommandId = Guid.NewGuid(),
                Action = "start", Actor = input.Actor, At = DateTimeOffset.UtcNow }]
        };
        return row;
    }

    private async Task<ApprovalRequestRow> Find(Guid id)
    {
        var row = await repository.Find<ApprovalRequestRow>(id);
        return row is not null && row.Customer == Scope.Customer ? row :
            throw new KeyNotFoundException("Unknown approval request");
    }

    public async Task<RequestView> Get(Guid id)
    {
        Scope.Demand(ApprovalPermission.ReadRequest);
        return await View(await Find(id));
    }

    public async Task<RequestView> Apply(Guid id, RequestCommand command)
    {
        Scope.DemandCommand(command.Action);
        command = command with { Actor = Scope.AssertActor(command.Actor) };
        await using var tx = await repository.BeginTransactionAsync();
        var row = await Find(id);
        if (Scope.Secured && !repository.HasTrustedRequestIdentity(row))
            throw new UnauthorizedAccessException("Historical request requires explicit identity reconciliation.");
        await Transition(row, command);
        await repository.SaveChangesAsync();
        await tx.CommitAsync();
        return await View(row);
    }

    public async Task<WorkflowTestResult> RunScenario(StartApprovalRequest input, Guid? draftId, int? draftVersion, WorkflowTestAction[] actions)
    {
        Scope.Demand(ApprovalPermission.RunTests);
        if (actions.Length > 100) throw new ArgumentException("Maximum 100 scenario actions");
        var row = await Prepare(input, draftId, draftVersion);
        var checks = new List<WorkflowTestCheck>();
        foreach (var action in actions)
        {
            var before = await View(row);
            string? step = action.StepId;
            if (step is not null && !step.Contains('/'))
            {
                IEnumerable<WorkflowNode> Flatten(WorkflowNode n) =>
                    new[] { n }.Concat((n.Children ?? []).SelectMany(Flatten));
                var matches = (before.Workflows ?? []).SelectMany(Flatten)
                    .Where(n => n.Id.EndsWith("/" + step, StringComparison.Ordinal)).ToArray();
                if (matches.Length != 1) throw new ArgumentException("Scenario step is missing or ambiguous: " + step);
                step = matches[0].Id;
            }
            string? error = null;
            try { await Transition(row, new RequestCommand(Guid.NewGuid(), row.Version, action.Action, action.Actor, step)); }
            catch (ArgumentException e) { error = e.Message; }
            catch (InvalidOperationException e) { error = e.Message; }
            catch (UnauthorizedAccessException e) { error = e.Message; }
            var accepted = error is null;
            var passed = accepted == action.ExpectedAccepted && row.Status.ToString() == action.ExpectedStatus
                && (accepted || row.Version == before.Version);
            checks.Add(new(action, accepted, row.Status.ToString(), row.Version, error, passed));
        }
        return new(await View(row), checks.ToArray());
    }

    private async Task Transition(ApprovalRequestRow row, RequestCommand command)
    {
        if (command.CommandId == Guid.Empty || string.IsNullOrWhiteSpace(command.Actor))
            throw new ArgumentException("Command ID and actor required");
        var view = await View(row);
        var previous = view.Events.FirstOrDefault(e => e.CommandId == command.CommandId);
        if (previous is not null)
        {
            if (previous.Actor != command.Actor || previous.Action != command.Action || previous.StepId != command.StepId)
                throw new InvalidOperationException("Command ID reused with different payload");
            return;
        }
        if (row.Version != command.ExpectedVersion)
            throw new InvalidOperationException("Stale request version");
        if (row.Status is not (RequestStatus.Pending or RequestStatus.InProgress))
            throw new InvalidOperationException("Request is terminal");
        var snapshot = view.Snapshot;
        var events = view.Events.Append(new RequestEvent(command.CommandId, command.Action,
            command.Actor, DateTimeOffset.UtcNow, command.StepId)).ToArray();
        if (command.Action == "sign")
        {
            var explicitRules = row.Rules.Where(r => r.WorkflowNodes.Count > 0)
                .Select(r => (r.RuleId, r.RuleVersion)).ToHashSet();
            var legacy = snapshot.Rules.Where(r => !explicitRules.Contains((r.Id, r.Version))).ToArray();
            var workflows = view.Workflows ?? [];
            Node? Final(WorkflowNode w) => snapshot.Rules.Single(r =>
                w.Id.StartsWith(Prefix(r.Id, r.Version), StringComparison.Ordinal)).Policy.Expression;
            var history = view.Events.Where(e => e.Action == "sign" && e.StepId != null)
                .Select(e => new WorkflowSignature(e.StepId!, e.Actor)).ToArray();
            var signers = view.Events.Where(e => e.Action == "sign" && e.StepId == null)
                .Select(e => e.Actor).ToHashSet();
            if (command.StepId is null)
            {
                if (!legacy.Any(r => Eligible(r.Policy.Expression, command.Actor, snapshot.Groups)))
                    throw new ArgumentException("Actor is not eligible for an unordered policy");
                if (!signers.Add(command.Actor)) throw new InvalidOperationException("Actor already signed");
            }
            else
            {
                var branch = workflows.SingleOrDefault(w => Workflow.ActiveSteps(w, history, snapshot.Groups)
                    .Any(n => n.Id == command.StepId && Eligible(n.Requirement!, command.Actor, snapshot.Groups)));
                if (branch is null) throw new ArgumentException("Step is not active or actor is ineligible");
                if (history.Any(e => e.StepId == command.StepId && e.Signer == command.Actor))
                    throw new InvalidOperationException("Actor already signed this step");
                history = history.Append(new WorkflowSignature(command.StepId, command.Actor)).ToArray();
                if (!Workflow.CanComplete(branch, history, snapshot.Groups, Final(branch)))
                    throw new InvalidOperationException("Signature would leave no feasible completion in this policy");
            }
            row.Status = legacy.Any(r => Engine.Resolve(r.Policy.Expression, signers, snapshot.Groups).Any()) ||
                workflows.Any(w => Workflow.IsComplete(w, history, snapshot.Groups, Final(w)))
                ? RequestStatus.Approved : RequestStatus.InProgress;
        }
        else
        {
            if (Scope.Secured && command.Action == "reject")
            {
                var explicitRules = row.Rules.Where(r => r.WorkflowNodes.Count > 0)
                    .Select(r => (r.RuleId, r.RuleVersion)).ToHashSet();
                var legacyEligible = command.StepId is null && snapshot.Rules
                    .Where(r => !explicitRules.Contains((r.Id, r.Version)))
                    .Any(r => Eligible(r.Policy.Expression!, command.Actor, snapshot.Groups));
                var history = view.Events.Where(e => e.Action == "sign" && e.StepId != null)
                    .Select(e => new WorkflowSignature(e.StepId!, e.Actor)).ToArray();
                var workflowEligible = (view.Workflows ?? []).Any(w => Workflow.ActiveSteps(w, history, snapshot.Groups)
                    .Any(n => (command.StepId is null || n.Id == command.StepId) && Eligible(n.Requirement!, command.Actor, snapshot.Groups)));
                if (!legacyEligible && !workflowEligible)
                    throw new UnauthorizedAccessException("Actor is not eligible to reject this request.");
            }
            row.Status = command.Action switch
        {
            "reject" => RequestStatus.Rejected,
            "cancel" => RequestStatus.Cancelled,
            "expire" => RequestStatus.Expired,
            _ => throw new ArgumentException("Unknown command")
        };
        }
        row.Events.Add(new RequestEventRow { Position = row.Version, CommandId = command.CommandId,
            Action = command.Action, Actor = command.Actor, At = events[^1].At, StepId = command.StepId });
        row.Version++;
    }

    private static string Prefix(Guid id, int version) => $"{id:N}/{version}/";
    private static WorkflowNode Qualify(WorkflowNode node, Guid id, int version) => node with
    {
        Id = Prefix(id, version) + node.Id,
        Children = node.Children?.Select(child => Qualify(child, id, version)).ToArray()
    };

    internal static WorkflowNode BuildWorkflow(List<RequestWorkflowNodeRow> rows, Node? expression)
    {
        Node At(string path)
        {
            var node = expression ?? throw new ArgumentException("Missing step requirement");
            foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
                node = node.Children![int.Parse(part)];
            return node;
        }
        WorkflowNode Build(RequestWorkflowNodeRow row) => new(row.Id, row.Type,
            row.Type == WorkflowNodeType.Approval ? (row.Requirements.Count > 0 ? WorkflowRequirementRow.Build(row.Requirements) : At(row.ExpressionPath ?? "")) : null,
            row.Type == WorkflowNodeType.Approval ? null : rows.Where(n => n.ParentId == row.Id)
                .OrderBy(n => n.Position).Select(Build).ToArray());
        return Build(rows.Single(n => n.ParentId == null));
    }

    private static bool Eligible(Node? node, string actor, Dictionary<string, string[]> groups) =>
        node?.Type switch
        {
            SignatureNodeType.User => node.Target == actor,
            SignatureNodeType.NOf or SignatureNodeType.AllOf =>
                node.Target is not null && groups.TryGetValue(node.Target, out var members) && members.Contains(actor),
            _ => (node.Children ?? []).Any(child => Eligible(child, actor, groups))
        };
}

public sealed class PublishedWorkflowRow
{
    public Guid RuleId { get; set; }
    public int RuleVersion { get; set; }
    public List<RequestWorkflowNodeRow> Nodes { get; set; } = [];
}

public record WorkflowTestCheck(WorkflowTestAction Expected, bool Accepted, string Status, int Version, string? Error, bool Passed);
public record WorkflowTestResult(RequestView View, WorkflowTestCheck[] Checks);
