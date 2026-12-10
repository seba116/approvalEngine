using System.Text.Json;
namespace Approval;
public record Field(string Key,string Label,string Kind,string[] Operators,string[] Options,bool RequiredInContext=true,bool RequiredInRule=false);
public record Schema(string Code,int Version,Field[] Fields);
public record Criterion(string Key,string Op,JsonElement[] Values);
public record Node(string Type,string? Target=null,int N=1,Node[]? Children=null);
public record Policy(string Name,int Priority,Criterion[] Criteria,Node Expression);
public static class Engine {
 public static void ValidateContext(Schema s,Dictionary<string,JsonElement> ctx){foreach(var f in s.Fields){if(!ctx.TryGetValue(f.Key,out var v)){if(f.RequiredInContext)throw new ArgumentException("Missing "+f.Key);continue;}if(f.Kind=="number"?v.ValueKind!=JsonValueKind.Number:f.Kind=="boolean"?v.ValueKind is not (JsonValueKind.True or JsonValueKind.False):v.ValueKind!=JsonValueKind.String)throw new ArgumentException("Invalid context type: "+f.Key);}}
 public static bool Match(Policy p,Dictionary<string,JsonElement> ctx)=>p.Criteria.All(c=>{
 if(!ctx.TryGetValue(c.Key,out var a)) throw new ArgumentException("Missing "+c.Key);
 int Compare(JsonElement b)=>a.ValueKind==JsonValueKind.Number?a.GetDecimal().CompareTo(b.GetDecimal()):StringComparer.Ordinal.Compare(a.ToString(),b.ToString());
 return c.Op switch {"EQ"=>Compare(c.Values.Single())==0,"IN"=>c.Values.Any(b=>Compare(b)==0),"GT"=>Compare(c.Values.Single())>0,"GTE"=>Compare(c.Values.Single())>=0,"LT"=>Compare(c.Values.Single())<0,"LTE"=>Compare(c.Values.Single())<=0,"BETWEEN"=>Compare(c.Values[0])>=0&&Compare(c.Values[1])<=0,_=>throw new ArgumentException("Operator")};});
 public static IEnumerable<HashSet<string>> Resolve(Node n,HashSet<string> available,Dictionary<string,string[]> groups){
 if(n.Type=="USER"){if(n.Target!=null&&available.Contains(n.Target))yield return new(){n.Target};yield break;}
 if(n.Type=="OR"){foreach(var child in n.Children??[])foreach(var result in Resolve(child,available,groups))yield return result;yield break;}
 if(n.Type=="AND"){if(n.Children is not {Length:>0})yield break;foreach(var result in Walk(n.Children,0,available,groups))yield return result;yield break;}
 if(n.Target==null||!groups.TryGetValue(n.Target,out var members))yield break;
 var unique=members.Distinct().ToArray();
 if(n.Type=="ALL_OF"){if(unique.Length>0&&unique.All(available.Contains))yield return unique.ToHashSet();yield break;}
 if(n.Type!="N_OF"||n.N<1)yield break;
 foreach(var result in Choose(unique.Where(available.Contains).ToArray(),n.N,0))yield return result;
 }
 static IEnumerable<HashSet<string>> Walk(Node[] nodes,int i,HashSet<string> remaining,Dictionary<string,string[]> groups){
 if(i==nodes.Length){yield return new();yield break;}
 foreach(var used in Resolve(nodes[i],remaining,groups))foreach(var tail in Walk(nodes,i+1,remaining.Except(used).ToHashSet(),groups))yield return used.Union(tail).ToHashSet();
 }
 static IEnumerable<HashSet<string>> Choose(string[] a,int n,int start){
 if(n==0){yield return new();yield break;}
 for(int i=start;i<=a.Length-n;i++)foreach(var tail in Choose(a,n-1,i+1)){tail.Add(a[i]);yield return tail;}
 }
 public static void Validate(Policy p,Schema s,Dictionary<string,string[]> groups){
 if(string.IsNullOrWhiteSpace(p.Name))throw new ArgumentException("Name required");
 foreach(var f in s.Fields.Where(f=>f.RequiredInRule))if(!p.Criteria.Any(c=>c.Key==f.Key))throw new ArgumentException("Required criterion: "+f.Key);
 foreach(var c in p.Criteria){var f=s.Fields.Single(x=>x.Key==c.Key);if(!f.Operators.Contains(c.Op)||c.Values.Length==0||(c.Op=="BETWEEN"?c.Values.Length!=2:c.Op!="IN"&&c.Values.Length!=1))throw new ArgumentException("Invalid criterion");foreach(var v in c.Values){if(f.Kind=="number"?v.ValueKind!=JsonValueKind.Number:f.Kind=="boolean"?v.ValueKind is not (JsonValueKind.True or JsonValueKind.False):v.ValueKind!=JsonValueKind.String)throw new ArgumentException("Invalid value type");if(f.Options.Length>0&&!f.Options.Contains(v.ToString()))throw new ArgumentException("Unknown option");}}
 foreach(var c in p.Criteria.Where(c=>c.Op=="BETWEEN"))if(s.Fields.Single(f=>f.Key==c.Key).Kind=="number"&&c.Values[0].GetDecimal()>c.Values[1].GetDecimal())throw new ArgumentException("Invalid range: "+c.Key);
 void Check(Node n,int depth){if(depth>8)throw new ArgumentException("Expression too deep");if(n.Type is "AND" or "OR"){if(n.Children is not {Length:>0 and <=12})throw new ArgumentException("Invalid children");foreach(var c in n.Children)Check(c,depth+1);}else if(n.Type=="USER"){if(!groups.Values.SelectMany(x=>x).Contains(n.Target))throw new ArgumentException("Unknown user");}else if(n.Type is "N_OF" or "ALL_OF"){if(n.Target==null||!groups.TryGetValue(n.Target,out var m)||m.Length==0||n.Type=="N_OF"&&(n.N<1||n.N>m.Distinct().Count()))throw new ArgumentException("Invalid group requirement");}else throw new ArgumentException("Unknown node");}
 Check(p.Expression,0);if(!Resolve(p.Expression,groups.Values.SelectMany(x=>x).ToHashSet(),groups).Any())throw new ArgumentException("Unsatisfiable expression");
 }
}
