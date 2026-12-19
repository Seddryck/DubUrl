using System.Data.Common;
using DubUrl.Querying;
using NUnit.Framework;

namespace DubUrl.Querying.Testing;

public class QuerySessionTest
{
    [Test]
    public async Task CardinalityAndSourcesShareBorrowedConnection()
    {
        DbProviderFactories.RegisterFactory("DuckDB.NET.Data", DuckDB.NET.Data.DuckDBClientFactory.Instance);
        await using var source = new ConnectionSourceUrl("duckdb://memory").Create();
        var session = new QuerySession(source);

        Assert.That(session.Scalar(CommandSpec.Sql("SELECT NULL")), Is.Null);
        Assert.That(await session.ScalarAsync(CommandSpec.Sql("SELECT NULL")), Is.Null);

        var empty = CommandSpec.Sql("SELECT 1 AS Value WHERE false");

        var many = CommandSpec.Sql("SELECT 1 AS Value UNION ALL SELECT 2 AS Value");
        Assert.That(session.First(many), Is.Not.Null);
        Assert.Throws<InvalidOperationException>(() => session.Single(many));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await session.SingleAsync(many));
        Assert.That(session.Many(many).Count(), Is.EqualTo(2));

        var parameterized = CommandSpec.Sql("SELECT ? AS Value",
            new DubUrl.Querying.Parametrizing.DubUrlParameterInt("value", 42));
        Assert.That(session.Scalar(parameterized), Is.EqualTo(42));
        Assert.That(session.First(empty), Is.Null);
        Assert.That(await session.SingleAsync(empty), Is.Null);
        Assert.That(session.Many(empty), Is.Empty);

        var template = CommandSpec.Template("SELECT $value; format=\"parameter\"$ AS Value",
            new Dictionary<string, object?> { ["value"] = 42 });
        Assert.That(await session.ScalarAsync(template), Is.EqualTo(42));
    }
}
