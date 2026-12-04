using Apache.Arrow;
using Apache.Arrow.Types;
using DubUrl.Mapping;
using DubUrl.Querying;
using NUnit.Framework;
using System.Data.Common;

namespace DubUrl.Adbc.Testing;

public partial class DuckdbDriverDiscoveryTests
{
    [TestCase("duckdb://memory", QueryRepresentation.DataReader)]
    [TestCase("adbc+duckdb://memory", QueryRepresentation.ArrowStream)]
    public async Task QueryAsync_DuckDbUsesNativeRepresentation(string url, QueryRepresentation representation)
    {
        DbProviderFactories.RegisterFactory(Provider, AdbcProviderFactory.FromNative(LibraryPath, "duckdb_adbc_init"));
        DbProviderFactories.RegisterFactory("DuckDB.NET.Data", DuckDB.NET.Data.DuckDBClientFactory.Instance);
        DefaultRegistry.Refresh();
        await using IAsyncDatabaseUrl database = new DatabaseUrl(url);
        await using var result = await database.QueryAsync("SELECT 42::BIGINT AS id");
        Assert.That(result.GetSupport(representation), Is.EqualTo(QueryRepresentationSupport.Native));
        Assert.That(result.Columns.Single().Name, Is.EqualTo("id"));
        if (representation == QueryRepresentation.DataReader)
        {
            Assert.That(result.GetSupport(QueryRepresentation.ArrowStream), Is.EqualTo(QueryRepresentationSupport.Unsupported));
            using var reader = result.AsDataReader();
            Assert.That(reader.Read(), Is.True);
            Assert.That(reader.GetInt64(0), Is.EqualTo(42));
        }
        else
        {
            using var stream = result.AsArrowStream();
            using var batch = await stream.ReadNextRecordBatchAsync();
            Assert.That(((Int64Array)batch!.Column(0)).GetValue(0), Is.EqualTo(42));
        }
    }

    [TestCase(0)]
    [TestCase(12_000)]
    public async Task QueryAsync_DuckDbArrowPreservesSchemaBatchBoundariesAndNulls(int size)
    {
        DbProviderFactories.RegisterFactory(Provider, AdbcProviderFactory.FromNative(LibraryPath, "duckdb_adbc_init"));
        DefaultRegistry.Refresh();
        await using var database = new DatabaseUrl("adbc+duckdb://");
        const string sql = """SELECT CASE WHEN i = 0 THEN NULL ELSE i END AS id FROM range($size; format="parameter"$::BIGINT) t(i) ORDER BY i""";
        await using var result = await database.QueryAsync(sql, new Dictionary<string, object?> { ["size"] = size });
        var schema = result.GetArrowSchema();
        Assert.That(schema.FieldsList.Single().DataType, Is.EqualTo(Int64Type.Default));
        Assert.That(schema.FieldsList.Single().IsNullable, Is.True);

        using var stream = result.AsArrowStream();
        Assert.That(stream.Schema, Is.SameAs(schema));
        var rows = 0;
        var batches = 0;
        var nulls = 0;
        while (await stream.ReadNextRecordBatchAsync() is { } batch)
        {
            using (batch)
            {
                batches++;
                rows += batch.Length;
                nulls += batch.Column(0).NullCount;
            }
        }
        Assert.That(rows, Is.EqualTo(size));
        Assert.That(nulls, Is.EqualTo(size == 0 ? 0 : 1));
        if (size > 0)
            Assert.That(batches, Is.GreaterThan(1));
    }

    [Test]
    public async Task ExecuteArrowStreamAsync_RowProviderRejectsBeforeExecutingSql()
    {
        DbProviderFactories.RegisterFactory("DuckDB.NET.Data", DuckDB.NET.Data.DuckDBClientFactory.Instance);
        DefaultRegistry.Refresh();
        await using var source = new ConnectionSourceUrl("duckdb://memory").Create();
        await using var database = new DatabaseUrl(source);
        await database.ReadScalarAsync("CREATE TABLE example (id INTEGER)");

        await Assert.ThrowsAsync<NotSupportedException>(async () =>
            await database.ExecuteArrowStreamAsync("INSERT INTO example VALUES (42) RETURNING id"));
        Assert.That(await database.ReadScalarAsync<long>("SELECT COUNT(*) FROM example"), Is.Zero);
    }
}
