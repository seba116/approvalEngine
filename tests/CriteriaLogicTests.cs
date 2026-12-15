using Approval;
using Xunit;
using static Approval.CriteriaTruth;

public sealed class CriteriaLogicTests
{
    // Independent truth table. Each row specifies both expected binary results.
    [Theory]
    [InlineData(False, False, False, False)]
    [InlineData(False, Unknown, False, Unknown)]
    [InlineData(False, True, False, True)]
    [InlineData(Unknown, False, False, Unknown)]
    [InlineData(Unknown, Unknown, Unknown, Unknown)]
    [InlineData(Unknown, True, Unknown, True)]
    [InlineData(True, False, False, True)]
    [InlineData(True, Unknown, Unknown, True)]
    [InlineData(True, True, True, True)]
    public void BinaryTruthTables(CriteriaTruth left, CriteriaTruth right,
        CriteriaTruth expectedAnd, CriteriaTruth expectedOr)
    {
        Assert.Equal(expectedAnd, CriteriaLogic.And(left, right));
        Assert.Equal(expectedOr, CriteriaLogic.Or(left, right));
    }

    [Theory]
    [InlineData(True, False)]
    [InlineData(False, True)]
    [InlineData(Unknown, Unknown)]
    public void NegationPreservesMissingInformation(CriteriaTruth input, CriteriaTruth expected)
    {
        Assert.Equal(expected, CriteriaLogic.Not(input));
        Assert.Equal(input, CriteriaLogic.Not(CriteriaLogic.Not(input)));
    }

    [Fact]
    public void OnlyDeterminateRootsCanBecomeMatchResults()
    {
        Assert.True(CriteriaLogic.RequireMatchResult(True));
        Assert.False(CriteriaLogic.RequireMatchResult(False));
        Assert.Equal(Unknown, default(CriteriaTruth));
        Assert.Throws<IndeterminateCriteriaException>(() => CriteriaLogic.RequireMatchResult(Unknown));
    }

    [Fact]
    public void NestedUnknownMayBeResolvedByAnOuterSibling()
    {
        var missing = CriteriaLogic.Not(CriteriaLogic.Or(False, Unknown));
        Assert.Equal(Unknown, missing);
        Assert.True(CriteriaLogic.RequireMatchResult(CriteriaLogic.Or(True, missing)));
        Assert.False(CriteriaLogic.RequireMatchResult(CriteriaLogic.And(missing, False)));
        Assert.Throws<IndeterminateCriteriaException>(() =>
            CriteriaLogic.RequireMatchResult(CriteriaLogic.And(True, missing)));
    }

    [Fact]
    public void InvalidInputsCannotBeMaskedByDominance()
    {
        var invalid = (CriteriaTruth)99;
        Assert.Throws<ArgumentOutOfRangeException>(() => CriteriaLogic.Not(invalid));
        Assert.Throws<ArgumentOutOfRangeException>(() => CriteriaLogic.And(invalid, False));
        Assert.Throws<ArgumentOutOfRangeException>(() => CriteriaLogic.And(False, invalid));
        Assert.Throws<ArgumentOutOfRangeException>(() => CriteriaLogic.Or(invalid, True));
        Assert.Throws<ArgumentOutOfRangeException>(() => CriteriaLogic.Or(True, invalid));
        Assert.Throws<ArgumentOutOfRangeException>(() => CriteriaLogic.RequireMatchResult(invalid));
    }
}
