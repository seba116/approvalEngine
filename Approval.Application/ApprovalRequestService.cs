namespace Approval.Application;

public enum RequestStatus { Pending, InProgress, Approved, Rejected, Cancelled, Expired }
public sealed record StartApprovalRequest(string Code, int SchemaVersion,
    Dictionary<string, FieldValue> Context, string ResourceId, string ResourceVersion, string Actor);
public sealed record RequestEvent(Guid CommandId, string Action, string Actor, DateTimeOffset At, string? StepId = null);
public sealed record RequestSnapshot(string Code, int SchemaVersion,
    Dictionary<string, FieldValue> Context, RuleCandidate[] Rules, Dictionary<string, string[]> Groups);
public sealed record RequestCommand(Guid CommandId, int ExpectedVersion, string Action, string Actor, string? StepId = null);
public sealed record RequestView(Guid Id, string ResourceId, string ResourceVersion,
    int Version, RequestStatus Status, RequestSnapshot Snapshot, RequestEvent[] Events, WorkflowNode[]? Workflows = null);

public sealed class ApprovalRequestRow
{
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

public sealed class ApprovalRequestService(IApprovalRepository repository)
{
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
                workflows.Add(BuildWorkflow(reference.WorkflowNodes, policy.Expression));
        }
        return new(row.Id, row.ResourceId, row.ResourceVersion, row.Version, row.Status,
            new RequestSnapshot(row.Code, row.SchemaVersion,
                row.Context.ToDictionary(x => x.Key, x => x.ToValue()), rules.ToArray(),
                row.Groups.ToDictionary(x => x.Name, x => x.Members.Select(m => m.Name).ToArray())),
            row.Events.OrderBy(x => x.Position).Select(x =>
                new RequestEvent(x.CommandId, x.Action, x.Actor, x.At, x.StepId)).ToArray(), workflows.ToArray());
    }

    public async Task<RequestView> Start(StartApprovalRequest input)
    {
        if (string.IsNullOrWhiteSpace(input.ResourceId) ||
            string.IsNullOrWhiteSpace(input.ResourceVersion) || string.IsNullOrWhiteSpace(input.Actor))
            throw new ArgumentException("Resource identity, version and actor are required");
        await using var tx = await repository.BeginTransactionAsync();
        var schema = await repository.Find<SchemaRow>(input.Code, input.SchemaVersion)
            ?? throw new ArgumentException("Unknown schema");
        var context = ContextProcessor.Prepare(schema.ToSchema(), input.Context);
        var rules = (await repository.List<RuleRow>(r => r.Customer == "demo" &&
            r.Code == input.Code && r.Status == "Published"))
            .Select(r => new RuleCandidate(r.Id, r.Version, r.Code, r.SchemaVersion, r.ToPolicy())).ToArray();
        var selected = Engine.SelectPolicies(context, rules).ToArray();
        if (selected.Length == 0) throw new ArgumentException("No matching policy");
        var groups = (await repository.List<GroupRow>(g => g.Customer == "demo"))
            .ToDictionary(g => g.Id, g => g.GetMembers());
        var definitions = await repository.List<PublishedWorkflowRow>();
        if (selected.Length > 1 && selected.Any(x => definitions.Any(d => d.RuleId == x.Id && d.RuleVersion == x.Version)))
            throw new ArgumentException("Workflow requests currently require one selected policy");
        var row = new ApprovalRequestRow
        {
            Id = Guid.NewGuid(), ResourceId = input.ResourceId, ResourceVersion = input.ResourceVersion,
            Version = 1, Status = RequestStatus.Pending,
            Code = context.Code, SchemaVersion = context.SchemaVersion,
            Context = context.Values.Select(x => RequestContextRow.From(x.Key, x.Value)).ToList(),
            Rules = selected.Select(x => new RequestRuleRow { RuleId = x.Id, RuleVersion = x.Version,
                WorkflowNodes = definitions.Where(d => d.RuleId == x.Id && d.RuleVersion == x.Version)
                    .SelectMany(d => d.Nodes).Select(n => new RequestWorkflowNodeRow {
                        Id = n.Id, ParentId = n.ParentId, Position = n.Position,
                        Type = n.Type, ExpressionPath = n.ExpressionPath }).ToList() }).ToList(),
            Groups = groups.Select(x => new RequestGroupRow { Name = x.Key,
                Members = x.Value.Distinct().Select(m => new RequestMemberRow { Name = m }).ToList() }).ToList(),
            Events = [new RequestEventRow { Position = 0, CommandId = Guid.NewGuid(),
                Action = "start", Actor = input.Actor, At = DateTimeOffset.UtcNow }]
        };
        repository.Add(row);
        await repository.SaveChangesAsync();
        await tx.CommitAsync();
        return await View(row);
    }

    private async Task<ApprovalRequestRow> Find(Guid id)
    {
        var row = await repository.Find<ApprovalRequestRow>(id);
        return row is not null && row.Customer == "demo" ? row :
            throw new KeyNotFoundException("Unknown approval request");
    }

    public async Task<RequestView> Get(Guid id) => await View(await Find(id));

    public async Task<RequestView> Apply(Guid id, RequestCommand command)
    {
        if (command.CommandId == Guid.Empty || string.IsNullOrWhiteSpace(command.Actor))
            throw new ArgumentException("Command ID and actor required");
        await using var tx = await repository.BeginTransactionAsync();
        var row = await Find(id);
        var view = await View(row);
        var previous = view.Events.FirstOrDefault(e => e.CommandId == command.CommandId);
        if (previous is not null)
        {
            if (previous.Actor != command.Actor || previous.Action != command.Action || previous.StepId != command.StepId)
                throw new InvalidOperationException("Command ID reused with different payload");
            return view;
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
            if (view.Workflows is { Length: > 0 })
            {
                if (command.StepId is null) throw new ArgumentException("Workflow step required");
                var history = view.Events.Where(e => e.Action == "sign" && e.StepId != null)
                    .Select(e => new WorkflowSignature(e.StepId!, e.Actor)).ToArray();
                var active = view.Workflows.SelectMany(w => Workflow.ActiveSteps(w, history, snapshot.Groups)).ToArray();
                if (!active.Any(n => n.Id == command.StepId && Eligible(n.Requirement!, command.Actor, snapshot.Groups)))
                    throw new ArgumentException("Step is not active or actor is ineligible");
                if (history.Any(e => e.StepId == command.StepId && e.Signer == command.Actor))
                    throw new InvalidOperationException("Actor already signed this step");
                var next = history.Append(new WorkflowSignature(command.StepId, command.Actor)).ToArray();
                row.Status = view.Workflows.Any(w => Workflow.IsComplete(w, next, snapshot.Groups, snapshot.Rules.Single().Policy.Expression))
                    ? RequestStatus.Approved : RequestStatus.InProgress;
            }
            else
            {
            if (command.StepId is not null) throw new ArgumentException("Unexpected workflow step");
            var eligible = snapshot.Rules.Any(r => Eligible(r.Policy.Expression, command.Actor, snapshot.Groups));
            if (!eligible) throw new ArgumentException("Actor is not a candidate signer");
            if (view.Events.Any(e => e.Action == "sign" && e.Actor == command.Actor))
                throw new InvalidOperationException("Actor already signed");
            var signers = events.Where(e => e.Action == "sign").Select(e => e.Actor).ToHashSet();
            row.Status = snapshot.Rules.Any(r => Engine.Resolve(r.Policy.Expression, signers, snapshot.Groups).Any())
                ? RequestStatus.Approved : RequestStatus.InProgress;
            }
        }
        else row.Status = command.Action switch
        {
            "reject" => RequestStatus.Rejected,
            "cancel" => RequestStatus.Cancelled,
            "expire" => RequestStatus.Expired,
            _ => throw new ArgumentException("Unknown command")
        };
        row.Events.Add(new RequestEventRow { Position = row.Version, CommandId = command.CommandId,
            Action = command.Action, Actor = command.Actor, At = events[^1].At, StepId = command.StepId });
        row.Version++;
        await repository.SaveChangesAsync();
        await tx.CommitAsync();
        return await View(row);
    }

    internal static WorkflowNode BuildWorkflow(List<RequestWorkflowNodeRow> rows, Node expression)
    {
        Node At(string path)
        {
            var node = expression;
            foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
                node = node.Children![int.Parse(part)];
            return node;
        }
        WorkflowNode Build(RequestWorkflowNodeRow row) => new(row.Id, row.Type,
            row.Type == WorkflowNodeType.Approval ? At(row.ExpressionPath ?? "") : null,
            row.Type == WorkflowNodeType.Approval ? null : rows.Where(n => n.ParentId == row.Id)
                .OrderBy(n => n.Position).Select(Build).ToArray());
        return Build(rows.Single(n => n.ParentId == null));
    }

    private static bool Eligible(Node node, string actor, Dictionary<string, string[]> groups) =>
        node.Type switch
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
