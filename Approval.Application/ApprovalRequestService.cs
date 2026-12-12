using System.Text.Json;

namespace Approval.Application;

public enum RequestStatus { Pending, InProgress, Approved, Rejected, Cancelled, Expired }
public sealed record StartApprovalRequest(string Code, int SchemaVersion,
    Dictionary<string, FieldValue> Context, string ResourceId, string ResourceVersion, string Actor);
public sealed record RequestEvent(Guid CommandId, string Action, string Actor, DateTimeOffset At);
public sealed record RequestSnapshot(string Code, int SchemaVersion,
    Dictionary<string, FieldValue> Context, RuleCandidate[] Rules, Dictionary<string, string[]> Groups);
public sealed record RequestCommand(Guid CommandId, int ExpectedVersion, string Action, string Actor);
public sealed record RequestView(Guid Id, string ResourceId, string ResourceVersion,
    int Version, RequestStatus Status, RequestSnapshot Snapshot, RequestEvent[] Events);

public sealed class ApprovalRequestRow
{
    public Guid Id { get; set; }
    public string Customer { get; set; } = "demo";
    public string ResourceId { get; set; } = "";
    public string ResourceVersion { get; set; } = "";
    public int Version { get; set; }
    public RequestStatus Status { get; set; }
    public string SnapshotJson { get; set; } = "";
    public string EventsJson { get; set; } = "[]";
}

public sealed class ApprovalRequestService(IApprovalRepository repository)
{
    private readonly JsonSerializerOptions json = ApprovalJson.CreateOptions();
    private T Read<T>(string value) => JsonSerializer.Deserialize<T>(value, json)!;
    private RequestView View(ApprovalRequestRow row) => new(row.Id, row.ResourceId,
        row.ResourceVersion, row.Version, row.Status, Read<RequestSnapshot>(row.SnapshotJson),
        Read<RequestEvent[]>(row.EventsJson));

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
        var snapshot = new RequestSnapshot(context.Code, context.SchemaVersion,
            context.Values.ToDictionary(x => x.Key, x => x.Value), selected, groups);
        var row = new ApprovalRequestRow
        {
            Id = Guid.NewGuid(), ResourceId = input.ResourceId, ResourceVersion = input.ResourceVersion,
            Version = 1, Status = RequestStatus.Pending,
            SnapshotJson = JsonSerializer.Serialize(snapshot, json),
            EventsJson = JsonSerializer.Serialize(new[] {
                new RequestEvent(Guid.NewGuid(), "start", input.Actor, DateTimeOffset.UtcNow) }, json)
        };
        repository.Add(row);
        await repository.SaveChangesAsync();
        await tx.CommitAsync();
        return View(row);
    }

    private async Task<ApprovalRequestRow> Find(Guid id)
    {
        var row = await repository.Find<ApprovalRequestRow>(id);
        return row is not null && row.Customer == "demo" ? row :
            throw new KeyNotFoundException("Unknown approval request");
    }

    public async Task<RequestView> Get(Guid id) => View(await Find(id));

    public async Task<RequestView> Apply(Guid id, RequestCommand command)
    {
        if (command.CommandId == Guid.Empty || string.IsNullOrWhiteSpace(command.Actor))
            throw new ArgumentException("Command ID and actor required");
        await using var tx = await repository.BeginTransactionAsync();
        var row = await Find(id);
        var view = View(row);
        var previous = view.Events.FirstOrDefault(e => e.CommandId == command.CommandId);
        if (previous is not null)
        {
            if (previous.Actor != command.Actor || previous.Action != command.Action)
                throw new InvalidOperationException("Command ID reused with different payload");
            return view;
        }
        if (row.Version != command.ExpectedVersion)
            throw new InvalidOperationException("Stale request version");
        if (row.Status is not (RequestStatus.Pending or RequestStatus.InProgress))
            throw new InvalidOperationException("Request is terminal");
        var snapshot = view.Snapshot;
        var events = view.Events.Append(new RequestEvent(command.CommandId, command.Action,
            command.Actor, DateTimeOffset.UtcNow)).ToArray();
        if (command.Action == "sign")
        {
            var eligible = snapshot.Rules.Any(r => Eligible(r.Policy.Expression, command.Actor, snapshot.Groups));
            if (!eligible) throw new ArgumentException("Actor is not a candidate signer");
            if (view.Events.Any(e => e.Action == "sign" && e.Actor == command.Actor))
                throw new InvalidOperationException("Actor already signed");
            var signers = events.Where(e => e.Action == "sign").Select(e => e.Actor).ToHashSet();
            row.Status = snapshot.Rules.Any(r => Engine.Resolve(r.Policy.Expression, signers, snapshot.Groups).Any())
                ? RequestStatus.Approved : RequestStatus.InProgress;
        }
        else row.Status = command.Action switch
        {
            "reject" => RequestStatus.Rejected,
            "cancel" => RequestStatus.Cancelled,
            "expire" => RequestStatus.Expired,
            _ => throw new ArgumentException("Unknown command")
        };
        row.EventsJson = JsonSerializer.Serialize(events, json);
        row.Version++;
        await repository.SaveChangesAsync();
        await tx.CommitAsync();
        return View(row);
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
