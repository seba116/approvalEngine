using System.Collections.ObjectModel;

namespace Approval.Analysis;

public enum SolverStatus { Satisfiable, Unsatisfiable, Inconclusive, Error }

public enum SolverReason
{
    None, Timeout, Cancelled, ResourceLimit, Unsupported, Unknown,
    InvalidInput, InvalidWitness, AdapterFailure
}

/// <summary>Only a satisfiable result carries a context. Adapter diagnostics never carry native objects.</summary>
public sealed class SolverResult
{
    private SolverResult(SolverStatus status, SolverReason reason, IReadOnlyDictionary<string, FieldValue>? witness = null)
    {
        Status = status;
        Reason = reason;
        Witness = witness;
    }

    public SolverStatus Status { get; }
    public SolverReason Reason { get; }
    public IReadOnlyDictionary<string, FieldValue>? Witness { get; }

    public static SolverResult Satisfiable(IReadOnlyDictionary<string, FieldValue> witness) =>
        new(SolverStatus.Satisfiable, SolverReason.None, new ReadOnlyDictionary<string, FieldValue>(
            new Dictionary<string, FieldValue>(witness, StringComparer.Ordinal)));

    public static SolverResult Unsatisfiable() => new(SolverStatus.Unsatisfiable, SolverReason.None);
    public static SolverResult Inconclusive(SolverReason reason) => reason is SolverReason.Timeout or SolverReason.Cancelled
        or SolverReason.ResourceLimit or SolverReason.Unsupported or SolverReason.Unknown
            ? new(SolverStatus.Inconclusive, reason) : throw new ArgumentOutOfRangeException(nameof(reason));
    public static SolverResult Error(SolverReason reason) => reason is SolverReason.InvalidInput
        or SolverReason.InvalidWitness or SolverReason.AdapterFailure
            ? new(SolverStatus.Error, reason) : throw new ArgumentOutOfRangeException(nameof(reason));
}

/// <summary>Require or exclude one specific outcome of the complete expression.</summary>
public sealed record CriteriaCondition(CriteriaDefinition Definition, CriteriaUsage Usage, CriteriaTruth Expected)
{
    public bool ExcludeExpected { get; init; }

    public bool Accepts(CriteriaTruth actual) => (actual == Expected) != ExcludeExpected;
}

/// <summary>Find one shared context satisfying all conditions under the same schema version.</summary>
public sealed class ConstraintProblem
{
    internal ConstraintProblem(CriteriaSchema schema, CriteriaCondition[] conditions, ConstraintField[] fields)
    {
        Schema = schema;
        Conditions = Array.AsReadOnly(conditions);
        Fields = Array.AsReadOnly(fields);
    }

    public CriteriaSchema Schema { get; }
    public IReadOnlyList<CriteriaCondition> Conditions { get; }
    public IReadOnlyList<ConstraintField> Fields { get; }
}

/// <summary>Analysis adapters get validated trees and exact, ordered field representatives.</summary>
public interface IConstraintSolver
{
    SolverResult Solve(ConstraintProblem problem, TimeSpan timeout, CancellationToken cancellationToken = default);
}
