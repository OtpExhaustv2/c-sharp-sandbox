using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sandbox.WebApi.Data;
using Sandbox.WebApi.Repositories;
using Sandbox.WebApi.Specifications;

namespace Sandbox.WebApi.Tests
{
    [TestClass]
    public class ProductRepositorySpecificationTests
    {
        [TestMethod]
        public async Task GetBySpecificationAsync_AppliesSpec_AgainstSimulatedDatabase()
        {
            var repo = new ProductRepository(new SimulatedDatabase());

            var result = await repo.GetBySpecificationAsync(new AvailableProductSpec());

            Assert.IsTrue(result.IsSuccess);
            Assert.IsNotEmpty(result.Value);
            Assert.IsTrue(result.Value.All(p => p.IsAvailable && p.StockQuantity > 0));
        }
    }
}
