using System.Text.Json;
using Sandbox.LinqToSql;

namespace Sandbox.HttpCoalescing.Filtering
{
    /// <summary>
    /// Turns a filter into a parameterized SELECT. The generated SQL runs on both SQL Server and
    /// SQLite.
    /// </summary>
    public static class FilterSqlTranslator
    {
        /// <summary>Request body to query: parse, normalize, translate.</summary>
        public static CompiledSql ToSql(JsonElement body, FilterSchema schema)
            => ToSql(FilterNormalizer.Normalize(FilterParser.Parse(body, schema)), schema);

        public static CompiledSql ToSql(FilterNode filter, FilterSchema schema)
        {
            var parameters = new Dictionary<string, object?>();
            var where = Render(filter, parameters);
            return new CompiledSql(
                $"SELECT * FROM [{schema.Table}] WHERE {where} ORDER BY [{schema.KeyColumn}]", parameters);
        }

        private static string Render(FilterNode node, Dictionary<string, object?> parameters) => node switch
        {
            GroupNode group => "(" + string.Join(
                group.IsAnd ? " AND " : " OR ", group.Children.Select(child => Render(child, parameters))) + ")",
            NotNode not => $"NOT ({Render(not.Child, parameters)})",
            InNode list => $"[{list.Column}] IN ({string.Join(", ", list.Values.Select(v => Add(parameters, v)))})",
            ComparisonNode comparison => RenderComparison(comparison, parameters),
            _ => throw new NotSupportedException($"Unknown filter node: {node.GetType().Name}"),
        };

        private static string RenderComparison(ComparisonNode node, Dictionary<string, object?> parameters)
        {
            var column = $"[{node.Column}]";
            return (node.Operator, node.Value) switch
            {
                (FilterOperator.Equal, null) => $"{column} IS NULL",
                (FilterOperator.NotEqual, null) => $"{column} IS NOT NULL",
                (FilterOperator.Equal, var value) => $"{column} = {Add(parameters, value)}",
                (FilterOperator.NotEqual, var value) => $"{column} <> {Add(parameters, value)}",
                (FilterOperator.GreaterThan, var value) => $"{column} > {Add(parameters, value)}",
                (FilterOperator.GreaterThanOrEqual, var value) => $"{column} >= {Add(parameters, value)}",
                (FilterOperator.LessThan, var value) => $"{column} < {Add(parameters, value)}",
                (FilterOperator.LessThanOrEqual, var value) => $"{column} <= {Add(parameters, value)}",
                (FilterOperator.Contains, string text) => Like(column, $"%{EscapeLike(text)}%", parameters),
                (FilterOperator.StartsWith, string text) => Like(column, $"{EscapeLike(text)}%", parameters),
                (FilterOperator.EndsWith, string text) => Like(column, $"%{EscapeLike(text)}", parameters),
                _ => throw new NotSupportedException($"Unsupported comparison: {node}"),
            };
        }

        private static string Like(string column, string pattern, Dictionary<string, object?> parameters)
            => $@"{column} LIKE {Add(parameters, pattern)} ESCAPE '\'";

        // A parameter does not stop % and _ from being wildcards, nor [ on SQL Server.
        private static string EscapeLike(string text)
            => text.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_").Replace("[", @"\[");

        private static string Add(Dictionary<string, object?> parameters, object? value)
        {
            var name = $"@p{parameters.Count}";
            parameters.Add(name, value);
            return name;
        }
    }
}
