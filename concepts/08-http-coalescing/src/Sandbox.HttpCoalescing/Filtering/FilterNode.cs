namespace Sandbox.HttpCoalescing.Filtering
{
    public enum FilterOperator
    {
        Equal, NotEqual, GreaterThan, GreaterThanOrEqual, LessThan, LessThanOrEqual,
        Contains, StartsWith, EndsWith,
    }

    /// <summary>A parsed row filter. Field names and values are already checked against a schema.</summary>
    public abstract record FilterNode;

    /// <summary>All the conditions (AND) or at least one of them (OR).</summary>
    public sealed record GroupNode(bool IsAnd, IReadOnlyList<FilterNode> Children) : FilterNode;

    public sealed record NotNode(FilterNode Child) : FilterNode;

    public sealed record ComparisonNode(string Column, FilterOperator Operator, object? Value) : FilterNode;

    public sealed record InNode(string Column, IReadOnlyList<object> Values) : FilterNode;
}
