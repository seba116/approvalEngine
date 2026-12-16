using System.Diagnostics;

namespace Approval.Analysis;

/// <summary>Validate one joint query, budget the entire check and independently replay every witness.</summary>
public sealed class CriteriaAnalysisService
{
    private readonly IConstraintSolver solver;
    private readonly TimeSpan timeout;

    public CriteriaAnalysisService(IConstraintSolver solver, TimeSpan? timeout = null)
    {
        this.solver = solver ?? throw new ArgumentNullException(nameof(solver));
        this.timeout = timeout ?? TimeSpan.FromSeconds(5);
        if (this.timeout <= TimeSpan.Zero || this.timeout > TimeSpan.FromMinutes(1))
            throw new ArgumentOutOfRangeException(nameof(timeout));
    }

    public SolverResult Check(CriteriaSchema schema, IReadOnlyList<CriteriaCondition> conditions,
        CancellationToken cancellationToken = default) => Check(schema, conditions, timeout, cancellationToken);

    internal TimeSpan Timeout => timeout;

    internal SolverResult Check(CriteriaSchema schema, IReadOnlyList<CriteriaCondition> conditions,
        TimeSpan budget, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        SolverResult? Stopped() => cancellationToken.IsCancellationRequested
            ? SolverResult.Inconclusive(SolverReason.Cancelled)
            : clock.Elapsed >= budget ? SolverResult.Inconclusive(SolverReason.Timeout) : null;

        if (Stopped() is { } stopped) return stopped;
        if (schema is null || conditions is null || conditions.Count == 0)
            return SolverResult.Error(SolverReason.InvalidInput);
        if (conditions.Count > 64) return SolverResult.Inconclusive(SolverReason.ResourceLimit);

        var query = conditions.ToArray();
        var preparation = Prepare(schema, query, Stopped, out var fields);
        if (preparation != null) return preparation;
        if (Stopped() is { } beforeSolve) return beforeSolve;

        SolverResult result;
        try
        {
            result = solver.Solve(new ConstraintProblem(schema, query, fields), budget - clock.Elapsed, cancellationToken);
        }
        catch (TimeoutException)
        {
            return Stopped() ?? SolverResult.Inconclusive(SolverReason.Timeout);
        }
        catch (OperationCanceledException)
        {
            return Stopped() ?? SolverResult.Inconclusive(SolverReason.Cancelled);
        }
        catch (NotSupportedException)
        {
            return Stopped() ?? SolverResult.Inconclusive(SolverReason.Unsupported);
        }
        catch (Exception)
        {
            // No provider exception, native diagnostics or partial proof crosses this boundary.
            return Stopped() ?? SolverResult.Error(SolverReason.AdapterFailure);
        }
        if (Stopped() is { } afterSolve) return afterSolve;
        if (result is null) return SolverResult.Error(SolverReason.AdapterFailure);
        if (result.Status != SolverStatus.Satisfiable) return result;

        foreach (var condition in query)
        {
            if (Stopped() is { } duringReplay) return duringReplay;
            if (result.Witness is null || !Matches(schema, condition, result.Witness))
                return SolverResult.Error(SolverReason.InvalidWitness);
        }
        return Stopped() ?? result;
    }

    private static bool Matches(CriteriaSchema schema, CriteriaCondition condition,
        IReadOnlyDictionary<string, FieldValue> witness)
    {
        try
        {
            var evaluation = CriteriaEvaluator.Evaluate(condition.Definition, schema, condition.Usage, witness);
            return condition.Accepts(evaluation.Explanation.Result);
        }
        catch (IndeterminateCriteriaException error) when (error.Explanation?.Result == CriteriaTruth.Unknown)
        {
            return condition.Accepts(CriteriaTruth.Unknown);
        }
        catch (ArgumentException)
        {
            return false; // The evaluator also checks required fields, options, types and unknown keys.
        }
    }

    private static SolverResult? Prepare(CriteriaSchema schema, CriteriaCondition[] query,
        Func<SolverResult?> stopped, out ConstraintField[] fields)
    {
        fields = [];
        var domains = schema.Domains.Take(257).ToArray();
        var constants = new Dictionary<string, List<FieldValue>>(StringComparer.Ordinal);
        // Aggregate bounds are in addition to the validator's per-document limits.
        int nodes = 4096, values = 16384, characters = 1_048_576;
        if (domains.Length > 256) return SolverResult.Inconclusive(SolverReason.ResourceLimit);
        foreach (var field in domains)
        {
            if (field.Key is null || !constants.TryAdd(field.Key, []))
                return SolverResult.Error(SolverReason.InvalidInput);
            if ((characters -= field.Key.Length) < 0 || (values -= field.Options.Count) < 0)
                return SolverResult.Inconclusive(SolverReason.ResourceLimit);
            foreach (var option in field.Options)
            {
                if (option is null) return SolverResult.Inconclusive(SolverReason.Unsupported);
                if ((characters -= option.Length) < 0) return SolverResult.Inconclusive(SolverReason.ResourceLimit);
            }
        }

        foreach (var condition in query)
        {
            if (stopped() is { } early) return early;
            if (condition?.Definition is null || !Enum.IsDefined(condition.Expected))
                return SolverResult.Error(SolverReason.InvalidInput);
            if (condition.Definition is not CriteriaDefinition.BooleanCriteria tree)
                return SolverResult.Inconclusive(SolverReason.Unsupported);
            // Charge even unknown keys before the validator can copy them into diagnostics.
            if (tree.Root is CriteriaRoot.Conditional root && !Collect(root.Expression, 1))
                return SolverResult.Inconclusive(SolverReason.ResourceLimit);
            var validation = CriteriaStructureValidator.ValidateV2(tree, schema, condition.Usage);
            if (validation.Status == CriteriaValidationStatus.RequiresReferenceResolution)
                return SolverResult.Inconclusive(SolverReason.Unsupported);
            if (validation.Diagnostics.Any(d => d.Code is CriteriaDiagnosticCode.DepthLimitExceeded
                    or CriteriaDiagnosticCode.NodeLimitExceeded or CriteriaDiagnosticCode.OperandLimitExceeded))
                return SolverResult.Inconclusive(SolverReason.ResourceLimit);
            if (validation.Status != CriteriaValidationStatus.Valid)
                return SolverResult.Error(SolverReason.InvalidInput);
        }

        fields = new ConstraintField[domains.Length];
        for (int i = 0; i < fields.Length; i++)
        {
            if (stopped() is { } early) return early;
            var domain = domains[i];
            var field = ConstraintField.Create(domain, constants[domain.Key]);
            if (field is null) return SolverResult.Inconclusive(SolverReason.Unsupported);
            fields[i] = field;
        }
        return null;

        bool Collect(CriteriaExpression node, int depth)
        {
            if (--nodes < 0 || depth > CriteriaTraversalLimits.DefaultDepth) return false;
            switch (node)
            {
                case CriteriaExpression.And conjunction: return conjunction.Children.All(c => Collect(c, depth + 1));
                case CriteriaExpression.Or disjunction: return disjunction.Children.All(c => Collect(c, depth + 1));
                case CriteriaExpression.Not negation: return Collect(negation.Child, depth + 1);
                case CriteriaExpression.Reference: return true;
                case CriteriaExpression.Comparison leaf:
                    if ((values -= leaf.Values.Count) < 0 || (characters -= leaf.FieldKey.Length) < 0) return false;
                    constants.TryGetValue(leaf.FieldKey, out var boundaries);
                    foreach (var value in leaf.Values)
                    {
                        if ((characters -= value.OptionText?.Length ?? 0) < 0) return false;
                        boundaries?.Add(value);
                    }
                    return true;
                default: return false;
            }
        }
    }
}
