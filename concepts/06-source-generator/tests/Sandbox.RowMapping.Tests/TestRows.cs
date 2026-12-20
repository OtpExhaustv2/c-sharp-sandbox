namespace Sandbox.RowMapping.Tests
{
    public enum Status
    {
        Draft = 0,
        Published = 1,
    }

    /// <summary>Positional record: mapped through its primary constructor.</summary>
    [GenerateRowMapper]
    public partial record ProductRow(int Id, string Name, decimal? Price);

    /// <summary>Plain class: mapped through its public setters.</summary>
    [GenerateRowMapper]
    public partial class CustomerRow
    {
        public long Id { get; set; }
        public string Name { get; set; } = "";
        public string? Email { get; set; }
        public bool IsActive { get; set; }
        public DateTime CreatedAt { get; set; }
        public Guid ExternalId { get; set; }
        public Status Status { get; set; }
        public Status? PreviousStatus { get; set; }

        [IgnoreColumn]
        public string? NotAColumn { get; set; }

        public string DisplayName => $"{Name} <{Email}>";
    }

    /// <summary>Renamed columns, on a constructor parameter's property and on a setter.</summary>
    [GenerateRowMapper]
    public partial record OrderRow([property: Column("order_id")] int Id)
    {
        [Column("total_amount")]
        public decimal Total { get; init; }
    }

    /// <summary>Ordinary constructor whose parameter names differ in case from the properties.</summary>
    [GenerateRowMapper]
    public partial class TagRow
    {
        public TagRow(int id, string label)
        {
            Id = id;
            Label = label;
        }

        public int Id { get; }
        public string Label { get; }
    }

    [GenerateRowMapper]
    public readonly partial record struct PointRow(double X, double Y);

    public static partial class Outer
    {
        [GenerateRowMapper]
        public partial class NestedRow
        {
            public int Id { get; set; }
        }
    }
}
