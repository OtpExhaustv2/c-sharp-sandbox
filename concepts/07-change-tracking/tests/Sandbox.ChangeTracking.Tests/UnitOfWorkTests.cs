using Microsoft.Data.Sqlite;
using Sandbox.LinqToSql;

namespace Sandbox.ChangeTracking.Tests
{
    /// <summary>The whole loop against a real (in-memory SQLite) database.</summary>
    [TestClass]
    public class UnitOfWorkTests
    {
        private SqliteConnection _connection = null!;
        private UnitOfWork _unitOfWork = null!;

        [TestInitialize]
        public async Task OpenDatabase()
        {
            _connection = await TestModel.OpenDatabaseAsync();
            _unitOfWork = NewUnitOfWork();
        }

        [TestCleanup]
        public void CloseDatabase() => _connection.Dispose();

        private UnitOfWork NewUnitOfWork() => new(_connection, TestModel.Build(), SqlDialect.Sqlite);

        private Task<long> CountAsync(string where = "1 = 1")
            => TestModel.ScalarAsync<long>(_connection, $"SELECT COUNT(*) FROM Products WHERE {where}");

        [TestMethod]
        public async Task Find_LoadsARow_ConvertsItsValues_AndTracksItAsUnchanged()
        {
            var hammer = await _unitOfWork.FindAsync<Product>(2);

            Assert.IsNotNull(hammer);
            Assert.AreEqual("Hammer", hammer.Name);
            Assert.AreEqual(25.50m, hammer.Price);
            Assert.AreEqual(Category.Tools, hammer.Category);
            Assert.AreEqual(new DateTime(2026, 1, 2), hammer.DiscontinuedAt);
            Assert.AreEqual(EntityState.Unchanged, _unitOfWork.ChangeTracker.StateOf(hammer));
        }

        [TestMethod]
        public async Task Find_UnknownKey_ReturnsNull()
        {
            Assert.IsNull(await _unitOfWork.FindAsync<Product>(999));
        }

        [TestMethod]
        public async Task Find_Twice_ReturnsTheSameInstance_WithoutGoingBackToTheDatabase()
        {
            var first = await _unitOfWork.FindAsync<Product>(1);
            await TestModel.ExecuteAsync(_connection, "UPDATE Products SET Name = 'Changed behind our back' WHERE Id = 1");

            var second = await _unitOfWork.FindAsync<Product>(1);

            Assert.AreSame(first, second);
            Assert.AreEqual("Bolt", second!.Name);
        }

        [TestMethod]
        public async Task Save_UpdatesOnlyWhatChanged_ThenHasNothingLeftToDo()
        {
            var bolt = (await _unitOfWork.FindAsync<Product>(1))!;
            bolt.Price = 7.25m;

            Assert.AreEqual(1, await _unitOfWork.SaveChangesAsync());

            Assert.AreEqual(1, await CountAsync("Id = 1 AND CAST(Price AS REAL) = 7.25 AND Name = 'Bolt'"));
            Assert.AreEqual(EntityState.Unchanged, _unitOfWork.ChangeTracker.StateOf(bolt));
            Assert.AreEqual(0, await _unitOfWork.SaveChangesAsync());
        }

        [TestMethod]
        public async Task Save_InsertsAddedEntities_AndAssignsTheirGeneratedKeys()
        {
            var washer = new Product { Name = "Washer", Price = 0.10m, Category = Category.Hardware };
            _unitOfWork.Add(washer);

            await _unitOfWork.SaveChangesAsync();

            Assert.AreEqual(3, washer.Id);
            Assert.AreEqual(EntityState.Unchanged, _unitOfWork.ChangeTracker.StateOf(washer));
            Assert.AreSame(washer, await _unitOfWork.FindAsync<Product>(3));
            Assert.AreEqual(1, await CountAsync("Id = 3 AND Name = 'Washer'"));
        }

        [TestMethod]
        public async Task Save_AnInsertedEntityCanThenBeModifiedAndSavedAgain()
        {
            var washer = new Product { Name = "Washer", Price = 0.10m };
            _unitOfWork.Add(washer);
            await _unitOfWork.SaveChangesAsync();

            washer.Price = 0.20m;
            await _unitOfWork.SaveChangesAsync();

            Assert.AreEqual(1, await CountAsync("Name = 'Washer' AND CAST(Price AS REAL) = 0.20"));
        }

        [TestMethod]
        public async Task Save_DeletesRemovedEntities_AndStopsTrackingThem()
        {
            var bolt = (await _unitOfWork.FindAsync<Product>(1))!;
            _unitOfWork.Remove(bolt);

            Assert.IsNull(await _unitOfWork.FindAsync<Product>(1), "pending deletion hides the entity");
            await _unitOfWork.SaveChangesAsync();

            Assert.AreEqual(0, await CountAsync("Id = 1"));
            Assert.AreEqual(EntityState.Detached, _unitOfWork.ChangeTracker.StateOf(bolt));
            Assert.IsNull(await _unitOfWork.FindAsync<Product>(1));
        }

        [TestMethod]
        public async Task Save_WritesEverythingInOneGo_InsertsThenUpdatesThenDeletes()
        {
            var bolt = (await _unitOfWork.FindAsync<Product>(1))!;
            var hammer = (await _unitOfWork.FindAsync<Product>(2))!;
            _unitOfWork.Remove(hammer);
            bolt.Name = "Bolt M8";
            _unitOfWork.Add(new Product { Name = "Washer" });

            var preview = _unitOfWork.PreviewCommands().Select(c => c.Sql.Split(' ')[0]).ToArray();
            var executed = await _unitOfWork.SaveChangesAsync();

            CollectionAssert.AreEqual(new[] { "INSERT", "UPDATE", "DELETE" }, preview);
            Assert.AreEqual(3, executed);
            Assert.AreEqual(2, await CountAsync());
            Assert.AreEqual(1, await CountAsync("Name = 'Bolt M8'"));
        }

        [TestMethod]
        public async Task Save_WhenACommandFails_RollsEverythingBack_AndCanBeRetried()
        {
            var bolt = (await _unitOfWork.FindAsync<Product>(1))!;
            bolt.Price = 9m;
            var washer = new Product { Name = "Washer" };
            var duplicate = new Product { Name = "Hammer" }; // violates the UNIQUE constraint on Name
            _unitOfWork.Add(washer);
            _unitOfWork.Add(duplicate);

            await Assert.ThrowsExactlyAsync<SqliteException>(() => _unitOfWork.SaveChangesAsync());

            // Database: untouched, including the insert that had succeeded before the failure.
            Assert.AreEqual(2, await CountAsync());
            Assert.AreEqual(1, await CountAsync("Id = 1 AND CAST(Price AS REAL) = 5.00"));
            // Tracker: untouched too, so nothing is lost.
            Assert.AreEqual(0, washer.Id);
            Assert.AreEqual(EntityState.Added, _unitOfWork.ChangeTracker.StateOf(washer));
            Assert.AreEqual(EntityState.Modified, _unitOfWork.ChangeTracker.StateOf(bolt));

            duplicate.Name = "Mallet";
            Assert.AreEqual(3, await _unitOfWork.SaveChangesAsync());
            Assert.AreEqual(4, await CountAsync());
            Assert.AreEqual(1, await CountAsync("Id = 1 AND CAST(Price AS REAL) = 9"));
        }

        [TestMethod]
        public async Task Save_WhenTheRowDisappearedMeanwhile_ThrowsConcurrencyException_AndRollsBack()
        {
            var bolt = (await _unitOfWork.FindAsync<Product>(1))!;
            var hammer = (await _unitOfWork.FindAsync<Product>(2))!;
            hammer.Price = 30m;
            bolt.Price = 6m;
            await TestModel.ExecuteAsync(_connection, "DELETE FROM Products WHERE Id = 1");

            var exception = await Assert.ThrowsExactlyAsync<ConcurrencyException>(() => _unitOfWork.SaveChangesAsync());

            Assert.AreSame(bolt, exception.Entry.Entity);
            Assert.AreEqual(1, await CountAsync("Id = 2 AND CAST(Price AS REAL) = 25.50"), "the other update was rolled back");
        }

        [TestMethod]
        public async Task ApplicationAssignedKey_AndRenamedColumn_RoundTrip()
        {
            _unitOfWork.Add(new Country { Code = "BE", DisplayName = "Belgium" });
            await _unitOfWork.SaveChangesAsync();

            var other = NewUnitOfWork();
            var belgium = (await other.FindAsync<Country>("BE"))!;
            belgium.DisplayName = "Belgique";
            await other.SaveChangesAsync();

            Assert.AreEqual("Belgique", await TestModel.ScalarAsync<string>(
                _connection, "SELECT display_name FROM Countries WHERE Code = 'BE'"));
        }

        [TestMethod]
        public async Task Query_WithALinqToSqlQuery_ReturnsTrackedEntities()
        {
            var query = SqlQuery.From("Products")
                .Where(r => (int)r["Category"] == 1)
                .ToSql();

            var tools = await _unitOfWork.QueryAsync<Product>(query);

            Assert.HasCount(1, tools);
            Assert.AreEqual("Hammer", tools[0].Name);
            Assert.AreEqual(EntityState.Unchanged, _unitOfWork.ChangeTracker.StateOf(tools[0]));
        }

        [TestMethod]
        public async Task Query_ResolvesRowsAlreadyTracked_ToTheExistingInstances_KeepingPendingChanges()
        {
            var bolt = (await _unitOfWork.FindAsync<Product>(1))!;
            var hammer = (await _unitOfWork.FindAsync<Product>(2))!;
            bolt.Name = "Renamed, not saved yet";
            _unitOfWork.Remove(hammer);

            var all = await _unitOfWork.QueryAsync<Product>(SqlQuery.From("Products").ToSql());

            Assert.HasCount(1, all, "the row pending deletion is left out");
            Assert.AreSame(bolt, all[0]);
            Assert.AreEqual("Renamed, not saved yet", all[0].Name);
        }

        [TestMethod]
        public async Task SeparateUnitsOfWork_DoNotShareInstances()
        {
            var mine = await _unitOfWork.FindAsync<Product>(1);
            var theirs = await NewUnitOfWork().FindAsync<Product>(1);

            Assert.AreNotSame(mine, theirs);
        }
    }
}
