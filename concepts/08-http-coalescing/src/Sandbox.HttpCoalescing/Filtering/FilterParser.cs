using System.Text.Json;

namespace Sandbox.HttpCoalescing.Filtering
{
    /// <summary>
    /// Reads a JSON filter such as
    /// <c>{ "and": [ { "field": "category", "op": "eq", "value": "Tools" }, { "field": "price", "op": "lt", "value": 50 } ] }</c>.
    /// Anything unexpected is rejected: ignoring a misspelled property would silently return
    /// more rows than the client asked for.
    /// </summary>
    public static class FilterParser
    {
        // SQL Server accepts at most 2100 parameters per command.
        private const int MaxValues = 1000;

        public static FilterNode Parse(JsonElement json, FilterSchema schema)
        {
            var remaining = MaxValues;
            try
            {
                return ParseNode(json, schema, ref remaining);
            }
            catch (InvalidOperationException)
            {
                // Thrown by JsonElement for a string that is not valid Unicode, e.g. "\ud800".
                throw new FilterException("The filter contains an invalid string.");
            }
        }

        private static FilterNode ParseNode(JsonElement json, FilterSchema schema, ref int remaining)
        {
            if (json.ValueKind != JsonValueKind.Object)
                throw new FilterException("A filter must be a JSON object.");

            var properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var property in json.EnumerateObject())
                if (!properties.TryAdd(property.Name, property.Value))
                    throw new FilterException($"Duplicate property '{property.Name}'.");

            if (properties.Count == 1)
            {
                if (properties.TryGetValue("and", out var and))
                    return ParseGroup(isAnd: true, and, schema, ref remaining);
                if (properties.TryGetValue("or", out var or))
                    return ParseGroup(isAnd: false, or, schema, ref remaining);
                if (properties.TryGetValue("not", out var not))
                    return new NotNode(ParseNode(not, schema, ref remaining));
            }

            if (properties.Count == 3
                && properties.TryGetValue("field", out var field) && field.ValueKind == JsonValueKind.String
                && properties.TryGetValue("op", out var op) && op.ValueKind == JsonValueKind.String
                && properties.TryGetValue("value", out var value))
                return ParseCondition(field.GetString()!, op.GetString()!, value, schema, ref remaining);

            throw new FilterException(
                "Expected { \"field\", \"op\", \"value\" } or a single \"and\", \"or\" or \"not\".");
        }

        private static GroupNode ParseGroup(bool isAnd, JsonElement json, FilterSchema schema, ref int remaining)
        {
            if (json.ValueKind != JsonValueKind.Array || json.GetArrayLength() == 0)
                throw new FilterException($"\"{(isAnd ? "and" : "or")}\" expects a non-empty array.");

            var children = new List<FilterNode>();
            foreach (var item in json.EnumerateArray())
                children.Add(ParseNode(item, schema, ref remaining));
            return new GroupNode(isAnd, children);
        }

        private static FilterNode ParseCondition(
            string fieldName, string op, JsonElement json, FilterSchema schema, ref int remaining)
        {
            var (column, type) = schema.Resolve(fieldName);

            if (op == "in")
            {
                if (json.ValueKind != JsonValueKind.Array || json.GetArrayLength() == 0)
                    throw new FilterException("\"in\" expects a non-empty array.");

                var values = new List<object>();
                foreach (var item in json.EnumerateArray())
                    values.Add(ParseValue(fieldName, type, item, ref remaining));
                return new InNode(column, values);
            }

            var parsedOperator = op switch
            {
                "eq" => FilterOperator.Equal,
                "ne" => FilterOperator.NotEqual,
                "gt" => FilterOperator.GreaterThan,
                "gte" => FilterOperator.GreaterThanOrEqual,
                "lt" => FilterOperator.LessThan,
                "lte" => FilterOperator.LessThanOrEqual,
                "contains" => FilterOperator.Contains,
                "startsWith" => FilterOperator.StartsWith,
                "endsWith" => FilterOperator.EndsWith,
                _ => throw new FilterException($"Unknown operator '{op}'."),
            };

            var isEquality = parsedOperator is FilterOperator.Equal or FilterOperator.NotEqual;
            var isTextSearch = parsedOperator is FilterOperator.Contains or FilterOperator.StartsWith or FilterOperator.EndsWith;
            if (isTextSearch && type != FieldType.Text || !isEquality && type == FieldType.Boolean)
                throw new FilterException($"Operator '{op}' does not apply to '{fieldName}' ({type}).");

            if (json.ValueKind == JsonValueKind.Null)
                return isEquality
                    ? new ComparisonNode(column, parsedOperator, null)
                    : throw new FilterException($"Operator '{op}' does not accept null.");

            return new ComparisonNode(column, parsedOperator, ParseValue(fieldName, type, json, ref remaining));
        }

        private static object ParseValue(string fieldName, FieldType type, JsonElement json, ref int remaining)
        {
            if (--remaining < 0)
                throw new FilterException($"A filter may contain at most {MaxValues} values.");

            switch (type)
            {
                case FieldType.Text when json.ValueKind == JsonValueKind.String:
                    return json.GetString()!;
                case FieldType.Integer when json.ValueKind == JsonValueKind.Number && json.TryGetInt64(out var integer):
                    return integer;
                case FieldType.Number when json.ValueKind == JsonValueKind.Number && json.TryGetDecimal(out var number):
                    return number;
                case FieldType.Boolean when json.ValueKind is JsonValueKind.True or JsonValueKind.False:
                    return json.GetBoolean();
                default:
                    throw new FilterException($"'{fieldName}' expects a value of type {type}.");
            }
        }
    }
}
