using System.Data;

namespace Sandbox.RowMapping.Tests
{
    /// <summary>
    /// Behaviour of the mappers the generator produced for this very project
    /// (the types in TestRows.cs), read from in-memory DataTable readers.
    /// </summary>
    [TestClass]
    public class GeneratedMapperTests
    {
        private static DataTable Products()
        {
            var table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Columns.Add("Name", typeof(string));
            table.Columns.Add("Price", typeof(decimal));
            table.Rows.Add(1, "Bolt", 5.00m);
            table.Rows.Add(2, "Nut", DBNull.Value);
            return table;
        }

        private static DataTable Customers()
        {
            var table = new DataTable();
            table.Columns.Add("Id", typeof(long));
            table.Columns.Add("Name", typeof(string));
            table.Columns.Add("Email", typeof(string));
            table.Columns.Add("IsActive", typeof(bool));
            table.Columns.Add("CreatedAt", typeof(DateTime));
            table.Columns.Add("ExternalId", typeof(Guid));
            table.Columns.Add("Status", typeof(int));
            table.Columns.Add("PreviousStatus", typeof(int));
            table.Rows.Add(7L, "Ada", "ada@example.com", true, new DateTime(2026, 1, 2), Guid.Parse("11111111-2222-3333-4444-555555555555"), 1, 0);
            table.Rows.Add(8L, "Bob", DBNull.Value, false, new DateTime(2026, 3, 4), Guid.Empty, 0, DBNull.Value);
            return table;
        }

        [TestMethod]
        public void PositionalRecord_IsBuiltThroughItsConstructor()
        {
            using var reader = Products().CreateDataReader();

            var rows = reader.ReadAll<ProductRow>();

            Assert.HasCount(2, rows);
            Assert.AreEqual(new ProductRow(1, "Bolt", 5.00m), rows[0]);
        }

        [TestMethod]
        public void NullableColumn_MapsDbNullToNull()
        {
            using var reader = Products().CreateDataReader();

            var rows = reader.ReadAll<ProductRow>();

            Assert.AreEqual(new ProductRow(2, "Nut", null), rows[1]);
        }

        [TestMethod]
        public void ColumnOrder_DoesNotMatter()
        {
            var table = new DataTable();
            table.Columns.Add("Price", typeof(decimal));
            table.Columns.Add("Unrelated", typeof(string));
            table.Columns.Add("Name", typeof(string));
            table.Columns.Add("Id", typeof(int));
            table.Rows.Add(9.5m, "ignored", "Washer", 3);
            using var reader = table.CreateDataReader();

            var rows = reader.ReadAll<ProductRow>();

            Assert.AreEqual(new ProductRow(3, "Washer", 9.5m), rows[0]);
        }

        [TestMethod]
        public void Class_IsBuiltThroughItsSetters_WithTypedGetters()
        {
            using var reader = Customers().CreateDataReader();

            var ada = reader.ReadAll<CustomerRow>()[0];

            Assert.AreEqual(7L, ada.Id);
            Assert.AreEqual("Ada", ada.Name);
            Assert.AreEqual("ada@example.com", ada.Email);
            Assert.IsTrue(ada.IsActive);
            Assert.AreEqual(new DateTime(2026, 1, 2), ada.CreatedAt);
            Assert.AreEqual(Guid.Parse("11111111-2222-3333-4444-555555555555"), ada.ExternalId);
        }

        [TestMethod]
        public void Enums_AreReadFromTheirUnderlyingType()
        {
            using var reader = Customers().CreateDataReader();

            var rows = reader.ReadAll<CustomerRow>();

            Assert.AreEqual(Status.Published, rows[0].Status);
            Assert.AreEqual(Status.Draft, rows[0].PreviousStatus);
            Assert.AreEqual(Status.Draft, rows[1].Status);
            Assert.IsNull(rows[1].PreviousStatus);
        }

        [TestMethod]
        public void IgnoredAndReadOnlyProperties_AreNotMapped()
        {
            // The table has neither a NotAColumn nor a DisplayName column:
            // resolving ordinals would throw if the generator had mapped them.
            using var reader = Customers().CreateDataReader();

            var bob = reader.ReadAll<CustomerRow>()[1];

            Assert.IsNull(bob.NotAColumn);
            Assert.IsNull(bob.Email);
        }

        [TestMethod]
        public void ColumnAttribute_RenamesConstructorAndPropertyColumns()
        {
            var table = new DataTable();
            table.Columns.Add("order_id", typeof(int));
            table.Columns.Add("total_amount", typeof(decimal));
            table.Rows.Add(42, 99.90m);
            using var reader = table.CreateDataReader();

            var order = reader.ReadAll<OrderRow>()[0];

            Assert.AreEqual(42, order.Id);
            Assert.AreEqual(99.90m, order.Total);
        }

        [TestMethod]
        public void OrdinaryConstructor_MatchesParametersToPropertiesIgnoringCase()
        {
            var table = new DataTable { CaseSensitive = true };
            table.Columns.Add("Id", typeof(int));
            table.Columns.Add("Label", typeof(string));
            table.Rows.Add(1, "urgent");
            using var reader = table.CreateDataReader();

            var tag = reader.ReadAll<TagRow>()[0];

            Assert.AreEqual(1, tag.Id);
            Assert.AreEqual("urgent", tag.Label);
        }

        [TestMethod]
        public void RecordStruct_AndNestedType_AreSupported()
        {
            var points = new DataTable();
            points.Columns.Add("X", typeof(double));
            points.Columns.Add("Y", typeof(double));
            points.Rows.Add(1.5, -2.0);
            var nested = new DataTable();
            nested.Columns.Add("Id", typeof(int));
            nested.Rows.Add(5);
            using var pointReader = points.CreateDataReader();
            using var nestedReader = nested.CreateDataReader();

            Assert.AreEqual(new PointRow(1.5, -2.0), pointReader.ReadAll<PointRow>()[0]);
            Assert.AreEqual(5, nestedReader.ReadAll<Outer.NestedRow>()[0].Id);
        }

        [TestMethod]
        public void MissingColumn_FailsWhenOrdinalsAreResolved()
        {
            var table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Rows.Add(1);
            using var reader = table.CreateDataReader();

            // The exception type is the provider's: DataTableReader throws ArgumentException,
            // SqlDataReader throws IndexOutOfRangeException. Either way it fails before any row is read.
            Assert.ThrowsExactly<ArgumentException>(() => reader.ReadAll<ProductRow>());
        }

        [TestMethod]
        public async Task AsyncAndStreamingReads_ReturnTheSameRows()
        {
            using var buffered = Products().CreateDataReader();
            using var streamed = Products().CreateDataReader();

            var list = await buffered.ReadAllAsync<ProductRow>();
            var stream = new List<ProductRow>();
            await foreach (var row in streamed.StreamAsync<ProductRow>())
                stream.Add(row);

            CollectionAssert.AreEqual(list, stream);
            Assert.HasCount(2, list);
        }

        [TestMethod]
        public void ReflectionMapper_ProducesTheSameRowsAsTheGeneratedOne()
        {
            using var generated = Products().CreateDataReader();
            using var reflected = Products().CreateDataReader();
            using var generatedCustomers = Customers().CreateDataReader();
            using var reflectedCustomers = Customers().CreateDataReader();

            CollectionAssert.AreEqual(generated.ReadAll<ProductRow>(), ReflectionRowMapper<ProductRow>.ReadAll(reflected));

            var expected = generatedCustomers.ReadAll<CustomerRow>();
            var actual = ReflectionRowMapper<CustomerRow>.ReadAll(reflectedCustomers);
            Assert.HasCount(expected.Count, actual);
            for (var i = 0; i < expected.Count; i++)
            {
                Assert.AreEqual(expected[i].Id, actual[i].Id);
                Assert.AreEqual(expected[i].Email, actual[i].Email);
                Assert.AreEqual(expected[i].Status, actual[i].Status);
                Assert.AreEqual(expected[i].PreviousStatus, actual[i].PreviousStatus);
                Assert.AreEqual(expected[i].ExternalId, actual[i].ExternalId);
            }
        }
    }
}
