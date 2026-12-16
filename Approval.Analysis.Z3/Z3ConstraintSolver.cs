using Microsoft.Z3;
using System.Diagnostics;
using Op = Approval.BooleanComparisonOperator;

namespace Approval.Analysis.Z3;

/// <summary>One isolated native context per analysis. No native object escapes Solve.</summary>
public sealed class Z3ConstraintSolver : IConstraintSolver
{
    public SolverResult Solve(ConstraintProblem problem, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var clock = Stopwatch.StartNew();
        SolverResult? Stopped() => cancellationToken.IsCancellationRequested
            ? SolverResult.Inconclusive(SolverReason.Cancelled)
            : clock.Elapsed >= timeout ? SolverResult.Inconclusive(SolverReason.Timeout) : null;

        if (Stopped() is { } stopped) return stopped;
        try
        {
            using var context = new Context();
            using var solver = context.MkSolver();
            var encoding = new Encoding(context);
            foreach (var field in problem.Fields)
                solver.Assert(encoding.Declare(field));
            foreach (var condition in problem.Conditions)
            {
                if (Stopped() is { } beforeEncoding) return beforeEncoding;
                solver.Assert(encoding.Require(condition));
            }

            // Z3 interprets a zero timeout as unlimited. Spend only the remaining budget.
            var remaining = (timeout - clock.Elapsed).TotalMilliseconds;
            if (remaining < 1) return SolverResult.Inconclusive(SolverReason.Timeout);
            solver.Set("timeout", (uint)Math.Min(remaining, uint.MaxValue));
            solver.Set("rlimit", 1_000_000u);
            Status status;
            using (cancellationToken.Register(context.Interrupt))
            {
                if (Stopped() is { } beforeCheck) return beforeCheck;
                status = solver.Check();
            }
            if (Stopped() is { } afterCheck) return afterCheck;
            if (status == Status.UNSATISFIABLE) return SolverResult.Unsatisfiable();
            if (status != Status.SATISFIABLE)
            {
                var reason = solver.ReasonUnknown;
                if (reason.Contains("timeout", StringComparison.OrdinalIgnoreCase))
                    return SolverResult.Inconclusive(SolverReason.Timeout);
                if (reason.Contains("resource", StringComparison.OrdinalIgnoreCase))
                    return SolverResult.Inconclusive(SolverReason.ResourceLimit);
                return SolverResult.Inconclusive(SolverReason.Unknown);
            }

            using var model = solver.Model;
            var witness = encoding.Read(model);
            return Stopped() ?? SolverResult.Satisfiable(witness);
        }
        catch (NotSupportedException)
        {
            return Stopped() ?? SolverResult.Inconclusive(SolverReason.Unsupported);
        }
        catch (Exception)
        {
            return Stopped() ?? SolverResult.Error(SolverReason.AdapterFailure);
        }
    }

    private readonly record struct Truth(BoolExpr True, BoolExpr False)
    {
        public Truth Negate() => new(False, True);
    }

    private sealed class Encoding(Context context)
    {
        private readonly Dictionary<string, (ConstraintField Domain, IntExpr Rank)> variables = new(StringComparer.Ordinal);

        public BoolExpr Declare(ConstraintField field)
        {
            // Reserve -1 for absence. Symbols use internal indices only.
            var rank = context.MkIntConst($"v{variables.Count}");
            variables.Add(field.Key, (field, rank));
            return context.MkAnd(context.MkGe(rank, context.MkInt(field.Required ? 0 : -1)),
                context.MkLt(rank, context.MkInt(field.Values.Count)));
        }

        public Dictionary<string, FieldValue> Read(Model model)
        {
            var witness = new Dictionary<string, FieldValue>(StringComparer.Ordinal);
            foreach (var (domain, rank) in variables.Values)
            {
                int index = ((IntNum)model.Evaluate(rank, true)).Int;
                if (index != -1) witness.Add(domain.Key, domain.Values[index]);
            }
            return witness;
        }

        public BoolExpr Require(CriteriaCondition condition)
        {
            var root = ((CriteriaDefinition.BooleanCriteria)condition.Definition).Root;
            var truth = root switch
            {
                CriteriaRoot.Unconditional => new Truth(context.MkTrue(), context.MkFalse()),
                CriteriaRoot.Conditional conditional => Visit(conditional.Expression),
                _ => throw new NotSupportedException()
            };
            var expected = condition.Expected switch
            {
                CriteriaTruth.True => truth.True,
                CriteriaTruth.False => truth.False,
                CriteriaTruth.Unknown => context.MkNot(context.MkOr(truth.True, truth.False)),
                _ => throw new NotSupportedException()
            };
            return condition.ExcludeExpected ? context.MkNot(expected) : expected;
        }

        private Truth Visit(CriteriaExpression expression) => expression switch
        {
            CriteriaExpression.And conjunction => Group(conjunction.Children, true),
            CriteriaExpression.Or disjunction => Group(disjunction.Children, false),
            CriteriaExpression.Not negation => Visit(negation.Child).Negate(),
            CriteriaExpression.Comparison comparison => Compare(comparison),
            _ => throw new NotSupportedException()
        };

        private Truth Group(IReadOnlyList<CriteriaExpression> children, bool conjunction)
        {
            var pairs = children.Select(Visit).ToArray();
            var positives = pairs.Select(t => t.True);
            var negatives = pairs.Select(t => t.False);
            return conjunction
                ? new Truth(context.MkAnd(positives), context.MkOr(negatives))
                : new Truth(context.MkOr(positives), context.MkAnd(negatives));
        }

        private Truth Compare(CriteriaExpression.Comparison leaf)
        {
            var (field, rank) = variables[leaf.FieldKey];
            IntNum Bound(FieldValue value) => context.MkInt(field.RankOf(value));
            var first = Bound(leaf.Values[0]);
            var predicate = leaf.Operator switch
            {
                Op.Eq or Op.Ne => context.MkEq(rank, first),
                Op.In or Op.NotIn => context.MkOr(leaf.Values.Select(v => context.MkEq(rank, Bound(v)))),
                Op.Gt => context.MkGt(rank, first),
                Op.Gte => context.MkGe(rank, first),
                Op.Lt => context.MkLt(rank, first),
                Op.Lte => context.MkLe(rank, first),
                Op.Between or Op.NotBetween when leaf.Values.Count == 1 => context.MkGe(rank, first),
                Op.Between or Op.NotBetween => context.MkAnd(context.MkGe(rank, first), context.MkLe(rank, Bound(leaf.Values[1]))),
                _ => throw new NotSupportedException()
            };
            // Both predicates are false for absent fields, including under negation.
            var present = context.MkGe(rank, context.MkInt(0));
            var pair = new Truth(context.MkAnd(present, predicate), context.MkAnd(present, context.MkNot(predicate)));
            return leaf.Operator is Op.Ne or Op.NotIn or Op.NotBetween ? pair.Negate() : pair;
        }
    }
}
