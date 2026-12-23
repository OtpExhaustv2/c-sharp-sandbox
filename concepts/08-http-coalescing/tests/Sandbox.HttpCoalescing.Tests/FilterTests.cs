using System.Text.Json;
using Microsoft.Data.Sqlite;
using Sandbox.HttpCoalescing.Filtering;
using Sandbox.LinqToSql;

namespace Sandbox.HttpCoalescing.Tests
{
    [TestClass]
    public class FilterTests
    {
        private static readonly FilterSchema Schema = new FilterSchema("Products", keyColumn: "Id")
            .Field("name", "Name", FieldType.Text)
            .Field("category", "Category", FieldType.Text)
            .Field("price", "Price", FieldType.Number)
            .Field("stock", "Stock", FieldType.Integer)
            .Field("active", "IsActive", FieldType.Boolean);

        [TestMethod]
        public void ValuesBecomeParameters()
        {
            var sql = Translate("""{ "field": "name", "op": "eq", "value": "x'; DROP TABLE Products; --" }""");

            Assert.AreEqual("SELECT * FROM [Products] WHERE [Name] = @p0 ORDER BY [Id]", sql.Sql);
            Assert.AreEqual("x'; DROP TABLE Products; --", sql.Parameters["@p0"]);
        }

        [TestMethod]
        // Conditions in another order, and another spelling of the same number.
        [DataRow("""{"and":[{"field":"price","op":"lt","value":50},{"field":"name","op":"eq","value":"a"}]}""",
                 """{"and":[{"field":"name","op":"eq","value":"a"},{"field":"price","op":"lt","value":50.00}]}""")]
        // Nested groups of the same kind, and a repeated condition.
        [DataRow("""{"or":[{"field":"stock","op":"eq","value":1},{"or":[{"field":"name","op":"eq","value":"a"},{"field":"stock","op":"eq","value":1}]}]}""",
                 """{"or":[{"field":"name","op":"eq","value":"a"},{"field":"stock","op":"eq","value":1}]}""")]
        [DataRow("""{"field":"stock","op":"in","value":[3,1,2,1]}""", """{"field":"stock","op":"in","value":[1,2,3]}""")]
        [DataRow("""{"field":"stock","op":"in","value":[1]}""", """{"field":"STOCK","op":"eq","value":1}""")]
        [DataRow("""{"not":{"not":{"field":"stock","op":"eq","value":1}}}""", """{"field":"stock","op":"eq","value":1}""")]
        public void EquivalentFilters_GiveTheSameQuery(string first, string second)
            => Assert.AreEqual(Describe(Translate(first)), Describe(Translate(second)));

        [TestMethod]
        [DataRow("""{"field":"stock","op":"gt","value":1}""", """{"field":"stock","op":"gte","value":1}""")]
        [DataRow("""{"and":[{"field":"stock","op":"eq","value":1},{"field":"name","op":"eq","value":"a"}]}""",
                 """{"or":[{"field":"stock","op":"eq","value":1},{"field":"name","op":"eq","value":"a"}]}""")]
        [DataRow("""{"field":"name","op":"eq","value":null}""", """{"field":"name","op":"eq","value":""}""")]
        public void DifferentFilters_GiveDifferentQueries(string first, string second)
            => Assert.AreNotEqual(Describe(Translate(first)), Describe(Translate(second)));

        [TestMethod]
        [DataRow("""{"field":"password","op":"eq","value":"x"}""")]
        [DataRow("""{"field":"Name] = '' OR 1=1 --","op":"eq","value":"x"}""")]
        [DataRow("""{"field":"name","op":"like","value":"x"}""")]
        [DataRow("""{"field":"price","op":"eq","value":"50"}""")]
        [DataRow("""{"field":"stock","op":"eq","value":1.5}""")]
        [DataRow("""{"field":"price","op":"contains","value":5}""")]
        [DataRow("""{"field":"price","op":"lt","value":null}""")]
        [DataRow("""{"field":"active","op":"gt","value":true}""")]
        [DataRow("""{"field":"name","op":"eq","value":"\ud800"}""")]
        [DataRow("""{"field":"name","op":"eq","vlaue":"x"}""")]
        [DataRow("""{"field":"name","op":"eq","value":"x","extra":1}""")]
        [DataRow("""{"and":[],"or":[]}""")]
        [DataRow("""{"and":[]}""")]
        [DataRow("""{"field":"stock","op":"in","value":[]}""")]
        [DataRow("""{}""")]
        [DataRow("""[]""")]
        public void InvalidFilter_IsRejected(string json)
            => Assert.ThrowsExactly<FilterException>(() => Translate(json));

        [TestMethod]
        public void TooManyValues_AreRejected()
            => Assert.ThrowsExactly<FilterException>(() => Translate(
                $$"""{"field":"stock","op":"in","value":[{{string.Join(",", Enumerable.Range(0, 1001))}}]}"""));

        [TestMethod]
        [DataRow("""{"field":"price","op":"lt","value":50}""", "1,3,4")]
        [DataRow("""{"field":"price","op":"in","value":[25.5,60]}""", "1,2")]
        [DataRow("""{"and":[{"field":"category","op":"eq","value":"Tools"},{"field":"price","op":"gte","value":25.5}]}""", "1,2")]
        [DataRow("""{"or":[{"field":"price","op":"gt","value":50},{"field":"stock","op":"lte","value":0}]}""", "2,3")]
        [DataRow("""{"and":[{"field":"category","op":"eq","value":"Tools"},{"or":[{"field":"stock","op":"eq","value":10},{"field":"price","op":"eq","value":60}]}]}""", "1,2")]
        [DataRow("""{"not":{"field":"stock","op":"in","value":[10,5]}}""", "3,4")]
        [DataRow("""{"field":"active","op":"eq","value":true}""", "1,2,4")]
        [DataRow("""{"field":"category","op":"eq","value":null}""", "4")]
        [DataRow("""{"field":"category","op":"ne","value":null}""", "1,2,3")]
        [DataRow("""{"field":"name","op":"startsWith","value":"Ham"}""", "1")]
        [DataRow("""{"field":"name","op":"endsWith","value":"w"}""", "2,3")]
        // LIKE wildcards in the search text are matched literally.
        [DataRow("""{"field":"name","op":"contains","value":"%"}""", "4")]
        [DataRow("""{"field":"name","op":"contains","value":"_"}""", "")]
        [DataRow("""{"field":"name","op":"contains","value":"[x]\\"}""", "4")]
        public async Task GeneratedSql_ReturnsTheRightRows(string json, string expectedIds)
        {
            var connectionString = $"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared";
            await using var keepAlive = new SqliteConnection(connectionString);
            await keepAlive.OpenAsync();
            await using var command = keepAlive.CreateCommand();
            command.CommandText = """
                CREATE TABLE Products (Id INTEGER PRIMARY KEY, Name TEXT, Category TEXT, Price REAL, Stock INTEGER, IsActive INTEGER);
                INSERT INTO Products VALUES
                    (1, 'Hammer', 'Tools', 25.5, 10, 1),
                    (2, 'Saw', 'Tools', 60, 5, 1),
                    (3, 'Screw', 'Hardware', 0.2, 0, 0),
                    (4, '100% [x]\', NULL, 1, 7, 1);
                """;
            await command.ExecuteNonQueryAsync();

            var rows = await new AdoNetExecutor(() => new SqliteConnection(connectionString))
                .ExecuteAsync(Translate(json));

            Assert.AreEqual(expectedIds, string.Join(",", rows.Select(row => row["Id"])));
        }

        private static CompiledSql Translate(string json)
        {
            using var document = JsonDocument.Parse(json);
            return FilterSqlTranslator.ToSql(document.RootElement, Schema);
        }

        private static string Describe(CompiledSql query)
            => query.Sql + string.Concat(query.Parameters.Select(p => FormattableString.Invariant($" {p.Key}={p.Value ?? "NULL"}")));
    }
}
