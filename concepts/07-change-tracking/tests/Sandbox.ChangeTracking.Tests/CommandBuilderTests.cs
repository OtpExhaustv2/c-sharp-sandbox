namespace Sandbox.ChangeTracking.Tests
{
    /// <summary>The SQL generated for each state, checked as text: no database involved.</summary>
    [TestClass]
    public class CommandBuilderTests
    {
        private static readonly CommandBuilder SqlServer = new(SqlDialect.SqlServer);
        private static readonly CommandBuilder Sqlite = new(SqlDialect.Sqlite);

        private static ChangeTracker NewTracker() => new(TestModel.Build());

        [TestMethod]
        public void Update_OnlySetsTheColumnsThatChanged()
        {
            var tracker = NewTracker();
            var bolt = new Product { Id = 1, Name = "Bolt", Price = 5m };
            var entry = tracker.Attach(bolt);
            bolt.Price = 6m;
            tracker.DetectChanges();

            var command = SqlServer.Build(entry)!;

            Assert.AreEqual("UPDATE [Products] SET [Price] = @p0 WHERE [Id] = @p1", command.Sql);
            Assert.AreEqual(6m, command.Parameters["@p0"]);
            Assert.AreEqual(1, command.Parameters["@p1"]);
        }

        [TestMethod]
        public void Insert_WithGeneratedKey_OmitsTheKeyAndAsksForItBack_SqlServer()
        {
            var entry = NewTracker().Add(new Product { Name = "Washer", Price = 1m, Category = Category.Tools });

            var command = SqlServer.Build(entry)!;

            Assert.AreEqual(
                "INSERT INTO [Products] ([Name], [Price], [Category], [DiscontinuedAt]) " +
                "OUTPUT INSERTED.[Id] VALUES (@p0, @p1, @p2, @p3)",
                command.Sql);
            Assert.AreEqual("Washer", command.Parameters["@p0"]);
            Assert.AreEqual(1, command.Parameters["@p2"]);   // enum sent as its number
            Assert.IsNull(command.Parameters["@p3"]);
        }

        [TestMethod]
        public void Insert_WithGeneratedKey_UsesReturning_Sqlite()
        {
            var entry = NewTracker().Add(new Product { Name = "Washer" });

            var command = Sqlite.Build(entry)!;

            Assert.AreEqual(
                "INSERT INTO \"Products\" (\"Name\", \"Price\", \"Category\", \"DiscontinuedAt\") " +
                "VALUES (@p0, @p1, @p2, @p3) RETURNING \"Id\"",
                command.Sql);
        }

        [TestMethod]
        public void Insert_WithApplicationKey_IncludesTheKey_AndUsesRenamedColumns()
        {
            var entry = NewTracker().Add(new Country { Code = "BE", DisplayName = "Belgium" });

            var command = SqlServer.Build(entry)!;

            Assert.AreEqual("INSERT INTO [Countries] ([Code], [display_name]) VALUES (@p0, @p1)", command.Sql);
            Assert.AreEqual("BE", command.Parameters["@p0"]);
        }

        [TestMethod]
        public void Delete_TargetsTheKey()
        {
            var tracker = NewTracker();
            var bolt = new Product { Id = 7, Name = "Bolt" };
            var entry = tracker.Attach(bolt);
            tracker.Remove(bolt);

            var command = SqlServer.Build(entry)!;

            Assert.AreEqual("DELETE FROM [Products] WHERE [Id] = @p0", command.Sql);
            Assert.AreEqual(7, command.Parameters["@p0"]);
        }

        [TestMethod]
        public void UnchangedEntity_HasNoCommand()
        {
            var entry = NewTracker().Attach(new Product { Id = 1, Name = "Bolt" });

            Assert.IsNull(SqlServer.Build(entry));
        }

        [TestMethod]
        public void SelectByKey_ListsMappedColumnsOnly()
        {
            var command = SqlServer.SelectByKey(TestModel.Build().MapOf<Product>(), 3);

            Assert.AreEqual(
                "SELECT [Id], [Name], [Price], [Category], [DiscontinuedAt] FROM [Products] WHERE [Id] = @p0",
                command.Sql);
        }

        [TestMethod]
        public void Identifiers_AreEscaped()
        {
            Assert.AreEqual("[odd]]name]", SqlDialect.SqlServer.Quote("odd]name"));
            Assert.AreEqual("\"odd\"\"name\"", SqlDialect.Sqlite.Quote("odd\"name"));
        }
    }
}
