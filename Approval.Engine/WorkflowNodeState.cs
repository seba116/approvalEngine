namespace Approval;

public enum WorkflowSelection { NotApplicable, AwaitingSelection, Selected, NotSelected }
public enum WorkflowPhase { Inactive, Active, StructurallyComplete, Skipped, Error, Closed }

/// <summary>One immutable execution state. Only an activated node can finish or skip.</summary>
public sealed record WorkflowNodeState
{
    private WorkflowNodeState(string id, WorkflowNodeType type, WorkflowSelection selection,
        WorkflowPhase phase, string? errorCode = null)
    {
        Id = id;
        Type = type;
        Selection = selection;
        Phase = phase;
        ErrorCode = errorCode;
    }

    public string Id { get; }
    public WorkflowNodeType Type { get; }
    public WorkflowSelection Selection { get; }
    public WorkflowPhase Phase { get; }
    public string? ErrorCode { get; }

    public static WorkflowNodeState Initial(WorkflowNode node, bool requiresSelection = false)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentException.ThrowIfNullOrWhiteSpace(node.Id);
        if (!Enum.IsDefined(node.Type)) throw new ArgumentException("Invalid workflow node type.", nameof(node));
        return new(node.Id, node.Type,
            requiresSelection ? WorkflowSelection.AwaitingSelection : WorkflowSelection.NotApplicable,
            WorkflowPhase.Inactive);
    }

    public WorkflowNodeState Select(bool selected)
    {
        if (Selection != WorkflowSelection.AwaitingSelection)
            throw new InvalidOperationException("The branch is not awaiting selection.");
        return new(Id, Type, selected ? WorkflowSelection.Selected : WorkflowSelection.NotSelected, Phase);
    }

    public WorkflowNodeState Activate()
    {
        if (Phase != WorkflowPhase.Inactive || Selection is WorkflowSelection.AwaitingSelection or WorkflowSelection.NotSelected)
            throw new InvalidOperationException("The node cannot be activated.");
        return new(Id, Type, Selection, WorkflowPhase.Active);
    }

    public WorkflowNodeState CompleteStructure() => Finish(WorkflowPhase.StructurallyComplete);
    public WorkflowNodeState Skip() => Finish(WorkflowPhase.Skipped);
    public WorkflowNodeState Close() => Finish(WorkflowPhase.Closed);

    public WorkflowNodeState Fail(string errorCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);
        return Finish(WorkflowPhase.Error, errorCode);
    }

    private WorkflowNodeState Finish(WorkflowPhase phase, string? errorCode = null)
    {
        if (Phase != WorkflowPhase.Active)
            throw new InvalidOperationException("Only an active node can finish.");
        return new(Id, Type, Selection, phase, errorCode);
    }
}
