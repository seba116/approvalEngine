using Approval.Application;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace Approval.Infrastructure;

public static class DemoData
{
    public static async Task Initialize(Store db, JsonSerializerOptions json)
    {
        string Pack<T>(T value) => JsonSerializer.Serialize(value, json);
        await db.Database.EnsureCreatedAsync();
        await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS TestCases (Id TEXT NOT NULL PRIMARY KEY, Customer TEXT NOT NULL, Suite TEXT NOT NULL, Name TEXT NOT NULL, Json TEXT NOT NULL)""");
        await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS TestExecutions (Id TEXT NOT NULL PRIMARY KEY, Customer TEXT NOT NULL, CaseId TEXT NOT NULL, Passed INTEGER NOT NULL, Json TEXT NOT NULL, At TEXT NOT NULL)""");
        if (!await db.Schemas.AnyAsync())
        {
            Schema[] schemas =
            [
                new("PAYMENT_VALIDATION", 1,
                [
                    new("amount", "Amount EUR", FieldKind.Number, [CriterionOperator.Between], [], true, true),
                    new("currency", "Currency", FieldKind.String, [CriterionOperator.Eq, CriterionOperator.In], ["EUR"])
                ]),
                new("DOCUMENT_SIGNATURE", 1,
                [
                    new("documentType", "Document type", FieldKind.String, [CriterionOperator.Eq, CriterionOperator.In], ["CONTRACT", "REPORT"]),
                    new("contractValue", "Contract value EUR", FieldKind.Number, [CriterionOperator.Gt, CriterionOperator.Lte, CriterionOperator.Eq], []),
                    new("legalReview", "Legal review", FieldKind.Boolean, [CriterionOperator.Eq], [])
                ])
            ];
            foreach (var s in schemas)
                db.Schemas.Add(new() { Code = s.Code, Version = s.Version, Json = Pack(s) });
            foreach (var g in new Dictionary<string, string[]>
            {
                {
                    "CEO",
                    ["John", "Sarah"]
                },
                {
                    "Treasury",
                    ["John", "Alice", "Bob"]
                },
                {
                    "Directors",
                    ["John", "Sarah", "David"]
                },
                {
                    "Legal",
                    ["David", "Emma"]
                }
            })
                db.Groups.Add(new() { Customer = "demo", Id = g.Key, MembersJson = Pack(g.Value) });
            Criterion C(string k, CriterionOperator op, FieldValue v) => new(k, op, [v]);
            void Seed(string code, Policy p) => db.Rules.Add(new() { Id = Guid.NewGuid(), Version = 1, Customer = "demo", Code = code, SchemaVersion = 1, Status = "Published", Json = Pack(p), Maker = "seed", Checker = "seed" });
            Seed(schemas[0].Code, new("Standard EUR", 0,
                [
                    C("currency", CriterionOperator.Eq, new FieldValue.Text("EUR")),
                    new("amount", CriterionOperator.Between, [new FieldValue.Number(0), new FieldValue.Number(100000)])
                ],
                new(SignatureNodeType.NOf, "CEO")));
            Seed(schemas[0].Code, new("High value EUR", 20,
                [
                    C("currency", CriterionOperator.Eq, new FieldValue.Text("EUR")),
                    new("amount", CriterionOperator.Between, [new FieldValue.Number(100000.01m), new FieldValue.Number(decimal.MaxValue)])
                ],
                new(SignatureNodeType.Or, Children:
                [
                    new(SignatureNodeType.NOf, "CEO", 2),
                    new(SignatureNodeType.And, Children: [new(SignatureNodeType.NOf, "CEO"), new(SignatureNodeType.NOf, "Treasury", 2)])
                ])));
            Seed(schemas[1].Code, new("Standard document", 0, [], new(SignatureNodeType.NOf, "Directors")));
            Seed(schemas[1].Code, new("Legal review", 10,
                [C("legalReview", CriterionOperator.Eq, new FieldValue.Boolean(true))],
                new(SignatureNodeType.And, Children: [new(SignatureNodeType.NOf, "Directors"), new(SignatureNodeType.NOf, "Legal")])));
            Seed(schemas[1].Code, new("High value contract", 20,
                [C("documentType", CriterionOperator.Eq, new FieldValue.Text("CONTRACT")), C("contractValue", CriterionOperator.Gt, new FieldValue.Number(500000))],
                new(SignatureNodeType.And, Children: [new(SignatureNodeType.NOf, "Directors", 2), new(SignatureNodeType.NOf, "Legal")])));
            await db.SaveChangesAsync();
        }
    }
}
