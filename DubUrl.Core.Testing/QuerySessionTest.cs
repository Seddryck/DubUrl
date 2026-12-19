using System.Data.Common;
using DubUrl.MicroOrm;
using DubUrl.Querying;
using NUnit.Framework;

namespace DubUrl.Core.Testing;

public class QuerySessionTest
{
    public sealed class Row
    {
        public int Value { get; set; }
    }

    [Test]
    public async Task CardinalityAndSourcesShareBorrowedConnection()
    {
        DbProviderFactories.RegisterFactory("DuckDB.NET.Data", DuckDB.NET.Data.DuckDBClientFactory.Instance);
        await using var source = new ConnectionSourceUrl("duckdb://memory").Create();
        var session = new QuerySession(source);
        var mapper = new RowMapper(session);

        Assert.That(session.Scalar(CommandSpec.Sql("SELECT NULL")), Is.Null);
        Assert.That(await session.ScalarAsync(CommandSpec.Sql("SELECT NULL")), Is.Null);

        var empty = CommandSpec.Sql("SELECT 1 AS Value WHERE false");
        Assert.That(mapper.First<Row>(empty), Is.Null);
        Assert.That(await mapper.SingleAsync<Row>(empty), Is.Null);
        Assert.That(mapper.Many<Row>(empty), Is.Empty);

        var many = CommandSpec.Sql("SELECT 1 AS Value UNION ALL SELECT 2 AS Value");
        Assert.That(mapper.First<Row>(many)!.Value, Is.EqualTo(1));
        Assert.Throws<InvalidOperationException>(() => mapper.Single<Row>(many));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await mapper.SingleAsync<Row>(many));
        Assert.That(mapper.Many<Row>(many).Select(row => row.Value), Is.EqualTo(new[] { 1, 2 }));

        var parameterized = CommandSpec.Sql("SELECT ? AS Value",
            new DubUrl.Querying.Parametrizing.DubUrlParameterInt("value", 42));
        Assert.That(mapper.Single<Row>(parameterized)!.Value, Is.EqualTo(42));
        Assert.That(session.First(empty), Is.Null);
        Assert.That(await session.SingleAsync(empty), Is.Null);
        Assert.That(session.Many(empty), Is.Empty);

        var template = CommandSpec.Template("SELECT $value; format=\"parameter\"$ AS Value",
            new Dictionary<string, object?> { ["value"] = 42 });
        Assert.That((await mapper.SingleAsync<Row>(template))!.Value, Is.EqualTo(42));
    }
}
