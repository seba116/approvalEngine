using System.Runtime.InteropServices;
using Approval;
using Approval.Analysis;
using Approval.Analysis.Z3;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Op = Approval.BooleanComparisonOperator;

public sealed class ConstraintAdapterTests
{
    private static readonly CriteriaSchema Schema = new(new("TEST", 1,
        [new("ok", "OK", FieldKind.Boolean, [], [])]), new Dictionary<string, Op[]> { ["ok"] = [Op.Eq] });
    private static readonly CriteriaCondition Always = new(new CriteriaDefinition.BooleanCriteria(
        new CriteriaRoot.Unconditional()), CriteriaUsage.Entry, CriteriaTruth.True);
    private static readonly CriteriaExpression.Comparison Test = new("ok", Op.Eq, [new FieldValue.Boolean(true)]);
    private static readonly CriteriaCondition Positive = Condition(Test);

    private static CriteriaCondition Condition(CriteriaExpression expression) => new(
        new CriteriaDefinition.BooleanCriteria(new CriteriaRoot.Conditional(expression)), CriteriaUsage.InFlow, CriteriaTruth.True);

    private sealed class Stub(Func<ConstraintProblem, TimeSpan, SolverResult> solve) : IConstraintSolver
    {
        public SolverResult Solve(ConstraintProblem problem, TimeSpan timeout, CancellationToken cancellationToken) =>
            solve(problem, timeout);
    }

    private static void NoProof(SolverResult result, SolverReason reason, SolverStatus status = SolverStatus.Inconclusive)
    {
        Assert.Equal(status, result.Status);
        Assert.Equal(reason, result.Reason);
        Assert.Null(result.Witness);
    }

    [Fact]
    public void DefaultRegistrationRunsThePackagedNativeLibraryAndIncludesItsNotice()
    {
        using var provider = new ServiceCollection().AddCriteriaAnalysis(new ConfigurationBuilder().Build()).BuildServiceProvider();
        var service = provider.GetRequiredService<CriteriaAnalysisService>();
        Assert.Equal(SolverStatus.Satisfiable, service.Check(Schema, [Always, Positive]).Status);
        Assert.Equal(SolverStatus.Unsatisfiable, service.Check(Schema, [Always with { Expected = CriteriaTruth.False }]).Status);

        Assert.Equal((4u, 11u, 2u), (Microsoft.Z3.Version.Major, Microsoft.Z3.Version.Minor, Microsoft.Z3.Version.Build));
        var notice = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "LICENSE-Z3.txt"));
        Assert.Contains("Copyright (c) Microsoft Corporation", notice);
        Assert.Contains("MIT License", notice);
        if (OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture == Architecture.X64)
        {
            var library = Path.Combine(AppContext.BaseDirectory, "runtimes/linux-x64/native/libz3.so");
            Assert.True(File.Exists(library));
            Assert.Contains(File.ReadLines("/proc/self/maps"), line => line.EndsWith(library, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void RuntimeAndNeutralContractStayIndependentOfTheAdapter()
    {
        Type[] runtime = [typeof(Engine), typeof(Program), typeof(Approval.Application.ApprovalService),
            typeof(Approval.Contracts.ApprovalSchema), typeof(Store),
            typeof(Approval.Facade.ApprovalFacade)];
        foreach (var type in runtime)
            Assert.DoesNotContain(type.Assembly.GetReferencedAssemblies(),
                a => a.Name is "Approval.Analysis" or "Approval.Analysis.Z3" or "Microsoft.Z3");
        Assert.DoesNotContain(typeof(IConstraintSolver).Assembly.GetReferencedAssemblies(),
            a => a.Name is "Approval.Analysis.Z3" or "Microsoft.Z3");
    }

    [Fact]
    public void TechnicalConfigurationSelectsAnotherRegisteredProviderAndCapsItsBudget()
    {
        var config = new ConfigurationManager { ["CriteriaAnalysis:Solver"] = "test", ["CriteriaAnalysis:TimeoutMs"] = "2000" };
        TimeSpan seen = default;
        var adapter = new Stub((_, timeout) =>
        {
            seen = timeout;
            return SolverResult.Inconclusive(SolverReason.Unknown);
        });
        using var provider = new ServiceCollection().AddKeyedSingleton<IConstraintSolver>("test", adapter)
            .AddCriteriaAnalysis(config).BuildServiceProvider();
        NoProof(provider.GetRequiredService<CriteriaAnalysisService>().Check(Schema, [Always]), SolverReason.Unknown);
        Assert.InRange(seen, TimeSpan.FromTicks(1), TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void UnknownProviderAndInvalidDeadlinesFailConfiguration()
    {
        var config = new ConfigurationManager { ["CriteriaAnalysis:Solver"] = "missing" };
        using var provider = new ServiceCollection().AddCriteriaAnalysis(config).BuildServiceProvider();
        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<CriteriaAnalysisService>());
        foreach (var value in new[] { "0", "-1", "60001", "oops" })
        {
            config["CriteriaAnalysis:TimeoutMs"] = value;
            Assert.Throws<ArgumentException>(() => new ServiceCollection().AddCriteriaAnalysis(config));
        }
    }

    [Fact]
    public void InvalidOrPartiallyMatchingWitnessesAreDiscarded()
    {
        Dictionary<string, FieldValue>[] bad = [
            new(), new() { ["ok"] = new FieldValue.Boolean(false) }, new() { ["ok"] = new FieldValue.Text("True") },
            new() { ["ok"] = new FieldValue.Boolean(true), ["extra"] = new FieldValue.Boolean(true) }
        ];
        foreach (var values in bad)
        {
            var service = new CriteriaAnalysisService(new Stub((_, _) => SolverResult.Satisfiable(values)));
            NoProof(service.Check(Schema, [Always, Positive]), SolverReason.InvalidWitness, SolverStatus.Error);
        }
    }

    [Fact]
    public void OptionalAbsenceCannotBeReplayedAsFalse()
    {
        var schema = new CriteriaSchema(new("TEST", 1, [new("ok", "OK", FieldKind.Boolean, [], [], false)]),
            new Dictionary<string, Op[]> { ["ok"] = [Op.Eq] });
        var service = new CriteriaAnalysisService(new Stub((_, _) => SolverResult.Satisfiable(new Dictionary<string, FieldValue>())));
        NoProof(service.Check(schema, [Positive with { Expected = CriteriaTruth.False }]), SolverReason.InvalidWitness, SolverStatus.Error);
    }

    [Fact]
    public void ProviderFailuresAndUnknownsCannotCertifyUnsatisfiability()
    {
        SolverResult Run(Func<SolverResult> solve) => new CriteriaAnalysisService(new Stub((_, _) => solve())).Check(Schema, [Positive]);
        NoProof(Run(() => throw new TimeoutException()), SolverReason.Timeout);
        NoProof(Run(() => throw new OperationCanceledException()), SolverReason.Cancelled);
        NoProof(Run(() => throw new NotSupportedException()), SolverReason.Unsupported);
        NoProof(Run(() => throw new DllNotFoundException()), SolverReason.AdapterFailure, SolverStatus.Error);
        NoProof(Run(() => null!), SolverReason.AdapterFailure, SolverStatus.Error);
        NoProof(Run(() => SolverResult.Error(SolverReason.AdapterFailure)), SolverReason.AdapterFailure, SolverStatus.Error);
        NoProof(Run(() => SolverResult.Inconclusive(SolverReason.ResourceLimit)), SolverReason.ResourceLimit);
    }

    [Fact]
    public void ExpiredOrCancelledChecksDiscardEvenDefinitiveResults()
    {
        using var source = new CancellationTokenSource();
        var service = new CriteriaAnalysisService(new Stub((_, _) =>
        {
            source.Cancel();
            return SolverResult.Unsatisfiable();
        }));
        NoProof(service.Check(Schema, [Positive], source.Token), SolverReason.Cancelled);
        NoProof(service.Check(Schema, [Positive], source.Token), SolverReason.Cancelled);
        var slow = new CriteriaAnalysisService(new Stub((_, timeout) =>
        {
            Thread.Sleep(timeout + TimeSpan.FromMilliseconds(10));
            return SolverResult.Unsatisfiable();
        }), TimeSpan.FromMilliseconds(50));
        NoProof(slow.Check(Schema, [Positive]), SolverReason.Timeout);
        var native = new Z3ConstraintSolver();
        var expired = new CriteriaAnalysisService(new Stub((problem, _) => native.Solve(problem, TimeSpan.Zero)));
        NoProof(expired.Check(Schema, [Positive]), SolverReason.Timeout);
    }

    [Fact]
    public void PinnedCriteriaNeedResolutionBeforeAnalysis()
    {
        var id = Guid.NewGuid();
        var pin = Condition(new CriteriaExpression.Reference(id, 3));
        var service = new CriteriaAnalysisService(new Z3ConstraintSolver());
        NoProof(service.Check(Schema, [pin]), SolverReason.Unsupported);
        var expanded = CriteriaResolver.Resolve(pin.Definition, Schema, pin.Usage,
            (key, version) => new NamedCriteriaVersion(key, version, Schema.Code, Schema.Version, "Test", Test));
        var result = service.Check(Schema, [pin with { Definition = expanded.Definition }]);
        Assert.Equal(SolverStatus.Satisfiable, result.Status);
        Assert.True(expanded.Evaluate(result.Witness!).Matched);
    }

    [Theory]
    [InlineData(FieldKind.Boolean, "true")]
    [InlineData(FieldKind.Number, "bad")]
    [InlineData(FieldKind.Number, "1e90")]
    public void UnsupportedOptionsAreNeverDropped(FieldKind kind, string option)
    {
        var schema = new CriteriaSchema(new("TEST", 1, [new("x", "X", kind, [], [option])]), new Dictionary<string, Op[]>());
        NoProof(new CriteriaAnalysisService(new Z3ConstraintSolver()).Check(schema, [Always]), SolverReason.Unsupported);
    }

    [Fact]
    public void MalformedUnresolvedOrOverBudgetQueriesNeverReachTheSolver()
    {
        var service = new CriteriaAnalysisService(new Stub((_, _) => SolverResult.Unsatisfiable()));
        NoProof(service.Check(Schema, []), SolverReason.InvalidInput, SolverStatus.Error);
        NoProof(service.Check(Schema, [Always with { Usage = CriteriaUsage.InFlow }]), SolverReason.InvalidInput, SolverStatus.Error);
        NoProof(service.Check(Schema, [Positive with { Expected = (CriteriaTruth)99 }]), SolverReason.InvalidInput, SolverStatus.Error);
        NoProof(service.Check(Schema, [Always with { Definition = new CriteriaDefinition.LegacyFlatCriteria([]) }]), SolverReason.Unsupported);
        NoProof(service.Check(Schema, Enumerable.Repeat(Always, 65).ToArray()), SolverReason.ResourceLimit);
        var wide = Condition(new CriteriaExpression.And(Enumerable.Repeat(Test, 1023)));
        NoProof(service.Check(Schema, [wide, wide, wide, wide, wide]), SolverReason.ResourceLimit);
        NoProof(service.Check(Schema, [Condition(new CriteriaExpression.And(Enumerable.Repeat(Test, 1024)))]), SolverReason.ResourceLimit);
        var oversized = new CriteriaExpression.Comparison(new string('x', 1_048_577), Op.Eq, Test.Values);
        NoProof(service.Check(Schema, [Condition(oversized)]), SolverReason.ResourceLimit);
    }
}
