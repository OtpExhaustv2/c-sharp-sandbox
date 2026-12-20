using System.Data;
using System.Data.Common;
using System.Diagnostics;
using Sandbox.LinqToSql;

namespace Sandbox.RowMapping.Demo
{
    public enum Category
    {
        Hardware = 0,
        Tools = 1,
    }

    /// <summary>
    /// The only thing written by hand. The generator adds, in another part of this partial
    /// record, the <c>ResolveOrdinals</c> / <c>FromRow</c> implementation of IRowMappable.
    /// </summary>
    [GenerateRowMapper]
    public partial record Product(
        int Id,
        string Name,
        decimal? Price,
        Category Category,
        [property: Column("is_available")] bool IsAvailable);

    /// <summary>
    /// Maps the same rows three ways and compares them: concept 03's schema-less dictionaries,
    /// a runtime-reflection mapper, and the mapper generated at compile time.
    /// </summary>
    public static class RowMappingExamples
    {
        public static void Run()
        {
            Console.WriteLine("=== Typed rows from the generated mapper ===");
            using (var reader = BuildTable(rows: 3).CreateDataReader())
            {
                foreach (var product in reader.ReadAll<Product>())
                    Console.WriteLine("  " + product);
            }

            const int rows = 200_000;
            var table = BuildTable(rows);
            Console.WriteLine($"\n=== Mapping {rows:N0} rows, best of 5 ===");
            Console.WriteLine($"  {"strategy",-28}{"time",10}{"allocated",14}");

            Measure("dictionary (concept 03)", table, reader =>
            {
                var list = new List<IReadOnlyDictionary<string, object?>>();
                while (reader.Read())
                    list.Add(RowMaterializer.MapRow(reader));
                return list.Count;
            });
            Measure("reflection", table, reader => ReflectionRowMapper<Product>.ReadAll(reader).Count);
            Measure("source-generated", table, reader => reader.ReadAll<Product>().Count);
        }

        private static void Measure(string name, DataTable table, Func<DbDataReader, int> map)
        {
            using (var warmup = table.CreateDataReader())
                map(warmup);

            var bestTime = TimeSpan.MaxValue;
            var bestBytes = long.MaxValue;
            for (var run = 0; run < 5; run++)
            {
                using var reader = table.CreateDataReader();
                var bytesBefore = GC.GetAllocatedBytesForCurrentThread();
                var stopwatch = Stopwatch.StartNew();

                map(reader);

                stopwatch.Stop();
                var bytes = GC.GetAllocatedBytesForCurrentThread() - bytesBefore;
                if (stopwatch.Elapsed < bestTime) bestTime = stopwatch.Elapsed;
                if (bytes < bestBytes) bestBytes = bytes;
            }

            Console.WriteLine($"  {name,-28}{bestTime.TotalMilliseconds,7:N0} ms{bestBytes / 1024.0 / 1024.0,11:N1} MB");
        }

        private static DataTable BuildTable(int rows)
        {
            var table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Columns.Add("Name", typeof(string));
            table.Columns.Add("Price", typeof(decimal));
            table.Columns.Add("Category", typeof(int));
            table.Columns.Add("is_available", typeof(bool));

            for (var i = 1; i <= rows; i++)
                table.Rows.Add(i, "Product " + i, i % 10 == 0 ? DBNull.Value : i * 1.5m, i % 2, i % 3 != 0);

            return table;
        }
    }
}
