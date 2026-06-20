using Sandbox.Core.Sql;

namespace Sandbox.Tests.Sql
{
    [TestClass]
    public class CoalescingExecutorTests
    {
        [TestMethod]
        public void SqlServerExecutor_IsAnISqlExecutor()
        {
            // Constructing does not open a connection, so this is safe with no DB.
            ISqlExecutor executor = new SqlServerExecutor("Server=.;Database=x;Trusted_Connection=True;");

            Assert.IsNotNull(executor);
        }
    }
}
