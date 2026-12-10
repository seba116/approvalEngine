using Approval;
using System.Text.Json;
using Xunit;
public class EngineTests {
 static Dictionary<string,string[]> Groups()=>new(){{"A",["John","Alice"]},{"B",["John","David"]},{"Empty",[]},{"Duplicate",["John","John"]}};
 static HashSet<string> Signers(params string[] users)=>users.ToHashSet();
 static Node Both()=>new("AND",Children:[new("N_OF","A"),new("N_OF","B")]);
 static Policy P(params Criterion[] c)=>new("test",0,c,new("N_OF","A"));
 static Criterion C(string key,string op,params object[] values)=>new(key,op,values.Select(v=>JsonSerializer.SerializeToElement(v)).ToArray());
 static Dictionary<string,JsonElement> Context(params (string,object)[] values)=>values.ToDictionary(x=>x.Item1,x=>JsonSerializer.SerializeToElement(x.Item2));
 static Schema S()=>new("TEST",1,[new("amount","Amount","number",["GT","BETWEEN","EQ"],[])]);
 [Fact] public void BacktracksInsteadOfGreedyAllocation(){var r=Engine.Resolve(Both(),Signers("John","Alice"),Groups()).First();Assert.True(r.SetEquals(["John","Alice"]));}
 [Fact] public void SharedMemberCannotCountTwice()=>Assert.Empty(Engine.Resolve(Both(),Signers("John"),Groups()));
 [Fact] public void OrderDoesNotChangeExistence(){var n=new Node("AND",Children:[new("N_OF","B"),new("N_OF","A")]);Assert.NotEmpty(Engine.Resolve(n,Signers("John","Alice"),Groups()));}
 [Fact] public void NestedOrBacktracksAcrossAnd(){var n=new Node("AND",Children:[new("OR",Children:[new("USER","John"),new("USER","Alice")]),new("USER","John")]);Assert.NotEmpty(Engine.Resolve(n,Signers("John","Alice"),Groups()));}
 [Fact] public void IndividualUserMustSign()=>Assert.Empty(Engine.Resolve(new("USER","John"),Signers("Alice"),Groups()));
 [Fact] public void AllOfRequiresEveryMember()=>Assert.Empty(Engine.Resolve(new("ALL_OF","A"),Signers("John"),Groups()));
 [Fact] public void AllOfSucceedsWithAllMembers()=>Assert.NotEmpty(Engine.Resolve(new("ALL_OF","A"),Signers("John","Alice"),Groups()));
 [Fact] public void EmptyAllOfDoesNotApprove()=>Assert.Empty(Engine.Resolve(new("ALL_OF","Empty"),Signers(),Groups()));
 [Fact] public void DuplicateMembershipDoesNotCountTwice()=>Assert.Empty(Engine.Resolve(new("N_OF","Duplicate",2),Signers("John"),Groups()));
 [Fact] public void AllOfConsumesEveryMember()=>Assert.Empty(Engine.Resolve(new("AND",Children:[new("ALL_OF","A"),new("USER","John")]),Signers("John","Alice"),Groups()));
 [Theory][InlineData(99999,false)][InlineData(100000,false)][InlineData(100001,true)] public void StrictPaymentThreshold(int amount,bool expected)=>Assert.Equal(expected,Engine.Match(P(C("amount","GT",100000)),Context(("amount",amount))));
 [Theory][InlineData(10,true)][InlineData(20,true)][InlineData(21,false)] public void BetweenInclusive(int amount,bool expected)=>Assert.Equal(expected,Engine.Match(P(C("amount","BETWEEN",10,20)),Context(("amount",amount))));
 [Fact] public void DocumentMetadataMatches()=>Assert.True(Engine.Match(P(C("documentType","EQ","CONTRACT"),C("legalReview","EQ",true)),Context(("documentType","CONTRACT"),("legalReview",true))));
 [Fact] public void MissingAttributeThrows()=>Assert.Throws<ArgumentException>(()=>Engine.Match(P(C("amount","GT",100)),Context()));
 [Fact] public void InvalidOperatorRejected()=>Assert.Throws<ArgumentException>(()=>Engine.Validate(P(C("amount","IN",1)),S(),Groups()));
 [Fact] public void WrongValueTypeRejected()=>Assert.Throws<ArgumentException>(()=>Engine.Validate(P(C("amount","EQ","100")),S(),Groups()));
 [Fact] public void UnsatisfiableExpressionRejected()=>Assert.Throws<ArgumentException>(()=>Engine.Validate(P() with {Expression=new("AND",Children:[new("USER","John"),new("USER","John")])},S(),Groups()));
 [Fact] public void EmptyAndRejected()=>Assert.Throws<ArgumentException>(()=>Engine.Validate(P() with {Expression=new("AND",Children:[])},S(),Groups()));
 [Fact] public void ExpressionJsonRoundTrip(){var n=Both();var copy=JsonSerializer.Deserialize<Node>(JsonSerializer.Serialize(n))!;Assert.NotEmpty(Engine.Resolve(copy,Signers("John","Alice"),Groups()));}
 [Fact] public void RequiredRuleCriterionCannotBeOmitted(){var s=new Schema("T",1,[new("amount","Amount","number",["BETWEEN"],[],true,true)]);Assert.Throws<ArgumentException>(()=>Engine.Validate(P(),s,Groups()));Engine.Validate(P(C("amount","BETWEEN",0,100)),s,Groups());}
 [Fact] public void RequiredContextIndependentOfRule(){var s=new Schema("T",1,[new("amount","Amount","number",["EQ"],[],true,false),new("note","Note","string",["EQ"],[],false,false)]);Engine.Validate(P(),s,Groups());Assert.Throws<ArgumentException>(()=>Engine.ValidateContext(s,Context()));Engine.ValidateContext(s,Context(("amount",10)));Assert.Throws<ArgumentException>(()=>Engine.ValidateContext(s,Context(("amount","10"))));}
 [Fact] public void ReversedRangeRejected()=>Assert.Throws<ArgumentException>(()=>Engine.Validate(P(C("amount","BETWEEN",100,0)),S(),Groups()));
}