using System.Globalization;
using System.Text;

namespace Sandbox.HttpCoalescing.Filtering
{
    /// <summary>
    /// Gives equivalent filters the same shape, hence the same SQL and the same coalescing key:
    /// <c>price &lt; 50 AND category = 'Tools'</c> and <c>category = 'Tools' AND price &lt; 50.0</c>
    /// become one query. Only cheap, obviously safe rewrites; missing one costs a merge, never
    /// a wrong result.
    /// </summary>
    public static class FilterNormalizer
    {
        public static FilterNode Normalize(FilterNode node) => node switch
        {
            GroupNode group => NormalizeGroup(group),
            NotNode { Child: NotNode inner } => Normalize(inner.Child),
            NotNode not => new NotNode(Normalize(not.Child)),
            ComparisonNode comparison => comparison with { Value = NormalizeValue(comparison.Value) },
            InNode list => NormalizeIn(list),
            _ => throw new NotSupportedException($"Unknown filter node: {node.GetType().Name}"),
        };

        // AND and OR are associative, commutative and idempotent: flatten, sort, remove duplicates.
        private static FilterNode NormalizeGroup(GroupNode group)
        {
            var children = group.Children
                .Select(Normalize)
                .SelectMany(child => child is GroupNode nested && nested.IsAnd == group.IsAnd
                    ? nested.Children
                    : [child])
                .Select(child => (Node: child, Key: KeyOf(child)))
                .DistinctBy(child => child.Key)
                .OrderBy(child => child.Key, StringComparer.Ordinal)
                .Select(child => child.Node)
                .ToList();

            return children.Count == 1 ? children[0] : new GroupNode(group.IsAnd, children);
        }

        private static FilterNode NormalizeIn(InNode node)
        {
            var values = node.Values
                .Select(value => NormalizeValue(value)!)
                .Distinct()
                .OrderBy(FormatValue, StringComparer.Ordinal)
                .ToList();

            return values.Count == 1
                ? new ComparisonNode(node.Column, FilterOperator.Equal, values[0])
                : new InNode(node.Column, values);
        }

        // decimal remembers its scale: 50.0 equals 50 but prints differently. Dividing by a 1
        // with the maximum scale drops the trailing zeros.
        private static object? NormalizeValue(object? value)
            => value is decimal number ? number / 1.0000000000000000000000000000m : value;

        // Length-prefixed text, so that two different nodes never get the same key.
        private static string KeyOf(FilterNode node)
        {
            var key = new StringBuilder();
            switch (node)
            {
                case GroupNode group:
                    key.Append(group.IsAnd ? "and" : "or");
                    foreach (var child in group.Children) Append(key, KeyOf(child));
                    break;
                case NotNode not:
                    Append(key.Append("not"), KeyOf(not.Child));
                    break;
                case ComparisonNode comparison:
                    Append(key.Append("cmp"), comparison.Column);
                    Append(key, comparison.Operator.ToString());
                    if (comparison.Value is not null) Append(key, FormatValue(comparison.Value));
                    break;
                case InNode list:
                    Append(key.Append("in"), list.Column);
                    foreach (var value in list.Values) Append(key, FormatValue(value));
                    break;
            }
            return key.ToString();
        }

        private static void Append(StringBuilder key, string text)
            => key.Append(text.Length).Append(':').Append(text).Append(';');

        private static string FormatValue(object value)
            => Convert.ToString(value, CultureInfo.InvariantCulture)!;
    }
}
