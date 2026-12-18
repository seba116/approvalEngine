# Backend regression baseline

Source: main 8ad2218c42300af364454f90fcbd59ecd0434181, CI #414, TRX artifact 16804685930: 91 passed, zero failed/skipped. Source declarations and parameter rows below preserve individual scenario identities. Counts: Engine 38, API 19, Autonomous 8, Exclusive 7, Workflow 6, Admission 4, Persistence 3, Request persistence 3, Architecture 3.

## tests/EngineTests.cs

```csharp
    [Theory]
    [InlineData(99999, false)]
    [InlineData(100000, true)]
    [InlineData(2147483647, true)]
    public void UnboundedNumericBetween(int amount, bool expected)
    [Fact]
    public void BacktracksInsteadOfGreedyAllocation()
    [Fact]
    public void SharedMemberCannotCountTwice() => Assert.Empty(Engine.Resolve(Both(), Signers("John"), Groups()));
    [Fact]
    public void OrderDoesNotChangeExistence()
    [Fact]
    public void NestedOrBacktracksAcrossAnd()
    [Fact]
    public void IndividualUserMustSign() => Assert.Empty(Engine.Resolve(new(SignatureNodeType.User, "John"), Signers("Alice"), Groups()));
    [Fact]
    public void AllOfRequiresEveryMember() => Assert.Empty(Engine.Resolve(new(SignatureNodeType.AllOf, "A"), Signers("John"), Groups()));
    [Fact]
    public void AllOfSucceedsWithAllMembers() => Assert.NotEmpty(Engine.Resolve(new(SignatureNodeType.AllOf, "A"), Signers("John", "Alice"), Groups()));
    [Fact]
    public void EmptyAllOfDoesNotApprove() => Assert.Empty(Engine.Resolve(new(SignatureNodeType.AllOf, "Empty"), Signers(), Groups()));
    [Fact]
    public void DuplicateMembershipDoesNotCountTwice() => Assert.Empty(Engine.Resolve(new(SignatureNodeType.NOf, "Duplicate", 2), Signers("John"), Groups()));
    [Fact]
    public void AllOfConsumesEveryMember() => Assert.Empty(Engine.Resolve(new(SignatureNodeType.And, Children: [new(SignatureNodeType.AllOf, "A"), new(SignatureNodeType.User, "John")]), Signers("John", "Alice"), Groups()));
    [Theory]
    [InlineData(99999, false)]
    [InlineData(100000, false)]
    [InlineData(100001, true)]
    public void StrictPaymentThreshold(int amount, bool expected) =>
    [Theory]
    [InlineData(10, true)]
    [InlineData(20, true)]
    [InlineData(21, false)]
    public void BetweenInclusive(int amount, bool expected) =>
    [Fact]
    public void DocumentMetadataMatches() => Assert.True(Engine.Match(
    [Fact]
    public void MissingAttributeThrows() => Assert.Throws<ArgumentException>(() => Engine.Match(P(C("amount", CriterionOperator.Gt, new FieldValue.Number(100))), Context()));
    [Fact]
    public void InvalidOperatorRejected() => Assert.Throws<ArgumentException>(() => PolicyValidator.Validate(P(C("amount", CriterionOperator.In, new FieldValue.Number(1))), S(), Groups()));
    [Fact]
    public void WrongValueTypeRejected() => Assert.Throws<ArgumentException>(() => PolicyValidator.Validate(P(C("amount", CriterionOperator.Eq, new FieldValue.Text("100"))), S(), Groups()));
    [Fact]
    public void UnsatisfiableExpressionRejected() => Assert.Throws<ArgumentException>(() => PolicyValidator.Validate(P()with { Expression = new(SignatureNodeType.And, Children: [new(SignatureNodeType.User, "John"), new(SignatureNodeType.User, "John")]) }, S(), Groups()));
    [Fact]
    public void EmptyAndRejected() => Assert.Throws<ArgumentException>(() => PolicyValidator.Validate(P()with { Expression = new(SignatureNodeType.And, Children: []) }, S(), Groups()));
    [Fact]
    public void ExpressionJsonRoundTrip()
    [Theory]
    [InlineData("""{"type":"N-OF","target":"A"}""")]
    [InlineData("""{"type":1,"target":"A"}""")]
    [InlineData("""{"type":"USER, N_OF","target":"A"}""")]
    [InlineData("""{"target":"A"}""")]
    public void InvalidNodeTypeIsRejected(string json)
    [Fact]
    public void CriterionJsonRoundTripsScalarValues()
    [Fact]
    public void RequiredRuleCriterionCannotBeOmitted()
    [Fact]
    public void RequiredContextIndependentOfRule()
    [Fact]
    public void PrepareContextKeepsOnlySchemaFields()
    [Fact]
    public void EvaluateConsidersTiedRulesIndependentlyAtTheHighestPriority()
    [Fact]
    public void EvaluateRejectsRulesForADifferentSchemaVersion()
    [Fact]
    public void ReversedRangeRejected() => Assert.Throws<ArgumentException>(() =>
    [Fact]
    public void SelectionExplainsPriorityCriteriaAndTiedAlternatives()
```

## tests/ApiTests.cs

```csharp
    [Fact]
    public async Task HighValuePaymentCannotFallBack()
    [Fact]
    public async Task HighValueAlternativeWorks()
    [Fact]
    public async Task BoundaryUsesStandardRule()
    [Fact]
    public async Task UnsupportedCurrencyHasNoRule()
    [Fact]
    public async Task DocumentRequiresDistinctLegalSigner()
    [Fact]
    public async Task MissingContextRejected()
    [Fact]
    public async Task NumericContextRejectsQuotedNumbers()
    [Fact]
    public async Task OpenApiExposesTheSimulationContextValueSchema()
    [Fact]
    public async Task OpenApiServesTheContractAsYaml()
    [Fact]
    public async Task DraftPublicationRequiresSeparateCheckerAndSupersedes()
    [Fact]
    public async Task PaymentAmountRequiresBetween()
    [Theory]
    [InlineData("\"numbr\"", "\"EQ\"")]
    [InlineData("1", "\"EQ\"")]
    [InlineData("\"number\"", "\"BETWEN\"")]
    [InlineData("\"number\"", "0")]
    [InlineData("\"string\"", "\"BETWEEN\"")]
    [InlineData("\"boolean\"", "\"GT\"")]
    public async Task SchemaRegistrationRejectsInvalidKindsAndOperators(string kind, string op)
    [Fact]
    public async Task LegacyStringRangeStillEvaluates()
    [Fact]
    public async Task ReplacingGroupMembershipKeepsTheRequestedOrderAndUniqueMembers()
```

## tests/AutonomousWorkflowBatchTests.cs

```csharp
    [Fact]
    public void AUT01_NestedWorkflowCompletesWithoutGlobalExpression()
    [Fact]
    public void AUT02_AlternativeBranchCompletesIndependently()
    [Fact]
    public void AUT03_FinalStepCannotPrecedeParallelClosure()
    [Fact]
    public void AUT04_ActiveStepsReflectNestedClosure()
    [Fact]
    public void AUT05_ParallelBranchesCannotReuseSigner()
    [Fact]
    public void AUT06_LocalCombinationRuleRequiresDistinctUsers()
    [Fact]
    public void AUT07_UnknownStepAndUnauthorizedSignerDoNotComplete()
    [Fact]
    public void AUT08_InvalidWorkflowStructureRejected()
```

## tests/ExclusivePolicyModeTests.cs

```csharp
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    public async Task InvalidModeCannotSave(bool combination, bool workflow, bool validSteps)
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExclusiveModeSurvivesPublicationReloadAndExecution(bool combination)
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DraftReplayUsesSameTransitionsWithoutPersistingRequests(bool combination)
```

## tests/WorkflowTests.cs

```csharp
    [Fact]
    public void AcceptsOrderedDistinctSigners() => Assert.True(Workflow.IsComplete(Root,
    [Fact]
    public void RejectsEarlyCeo() => Assert.False(Workflow.IsComplete(Root,
    [Fact]
    public void RejectsReuseAcrossSteps() => Assert.False(Workflow.IsComplete(Root,
    [Fact]
    public void BacktracksAcrossSteps() => Assert.True(Workflow.IsComplete(Root,
    [Fact]
    public void ParallelDoesNotRequireOrdering()
    [Fact]
    public void AlternativeAcceptsOneBranch()
```

## tests/WorkflowAdmissionTests.cs

```csharp
    [Fact]
    public void FeasibilityRejectsAllocationThatWouldBlockLaterStep()
    [Fact]
    public void TreasuryUnlocksCeoOnlyAfterTwoSignatures()
    [Theory]
    [InlineData(WorkflowNodeType.Sequence)]
    [InlineData(WorkflowNodeType.Parallel)]
    public void FeasibilityCannotSkipIntermediateStepClosure(WorkflowNodeType kind)
```

## tests/PersistenceTests.cs

```csharp
    [Fact]
    public async Task LegacyDatabaseMigratesRulesCasesAndHistoricalMemberships()
    [Fact]
    public async Task FailedMigrationRollsBackLegacyTables()
    [Fact]
    public async Task PublishedVersionUniqueAndDraftCanCoexist()
```

## tests/ApprovalRequestPersistenceTests.cs

```csharp
    [Fact]
    public async Task TiedWorkflowAndLegacyPolicyRemainIndependentAlternatives()
    [Fact]
    public async Task RequestSurvivesReloadAndUsesFrozenMembership()
    [Fact]
    public async Task ExistingRelationalDatabaseGainsRequestTablesWithoutLosingPolicies()
```

## tests/ArchitectureTests.cs

```csharp
    [Fact]
    public void DomainAndContractsHaveNoApprovalDependencies()
    [Fact]
    public void FacadeImplementsGeneratedServerInterface()
    [Fact]
    public void ApplicationDoesNotDependOnTransportOrInfrastructure()
```

## Business scenario coverage
Payment: standard boundary, high-value no fallback, alternative distinct allocation, unsupported currency, numeric context. Document: typed metadata, legal distinct signer. Autonomous: nested workflow, alternative closure, ordered final step, active steps, parallel uniqueness, local distinct users, invalid actor/step, invalid structure. Both modes: publish/reload/execute and isolated draft replay. Historical: frozen membership, tied legacy/workflow alternatives, migration and rollback. Browser catalogue: REG-01, REG-WF-01, autonomous batch, typed business replay, graphical workflow case and server history; see companion browser inventory. DemoData seeds five policies but no saved cases. Actual deployed user-authored cases require database export; not available in repository.
