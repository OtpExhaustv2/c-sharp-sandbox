using Sandbox.Specifications;
using Sandbox.WebApi.Models;

namespace Sandbox.WebApi.Specifications
{
    public sealed class AvailableProductSpec : Specification<Product>
    {
        public AvailableProductSpec() : base(p => p.IsAvailable && p.StockQuantity > 0) { }
    }

    public sealed class PriceBelowSpec : Specification<Product>
    {
        public PriceBelowSpec(decimal max) : base(p => p.Price < max) { }
    }

    public sealed class InCategorySpec : Specification<Product>
    {
        public InCategorySpec(string category) : base(p => p.Category == category) { }
    }
}
