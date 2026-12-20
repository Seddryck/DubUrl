using DubUrl.Querying.Templating;
using DubUrl.Testing;
using NUnit.Framework;

namespace DubUrl.MicroOrm.Testing;

public class TypedTemplateTest
{
    private sealed class Sql<T>(string sql) : TypedCommandTemplate<T>
    {
        public override string TemplateText => sql;
    }

    private sealed record Values(object? Value);
    public sealed class Row { public int Value { get; set; } }
    private static readonly Sql<Values> Query = new("SELECT CAST($Value; format=\"parameter\"$ AS INTEGER) AS Value");

    [Test]
    public async Task Execute_AllMicroOrmQueryVariants_MapRows()
    {
        await using var source = new ConnectionSourceUrl("duckdb://memory").Create();
        await using var database = new DubUrl.MicroOrm.DatabaseUrl(source);
        var input = new Values(42);
        Assert.That(database.ReadSingle<Row, Values>(Query, input)!.Value, Is.EqualTo(42));
        Assert.That(database.ReadSingleNonNull<Row, Values>(Query, input)!.Value, Is.EqualTo(42));
        Assert.That(database.ReadFirst<Row, Values>(Query, input)!.Value, Is.EqualTo(42));
        Assert.That(database.ReadFirstNonNull<Row, Values>(Query, input).Value, Is.EqualTo(42));
        Assert.That(database.ReadMultiple<Row, Values>(Query, input).Single().Value, Is.EqualTo(42));
        Assert.That((await database.ReadSingleAsync<Row, Values>(Query, input))!.Value, Is.EqualTo(42));
        Assert.That((await database.ReadSingleNonNullAsync<Row, Values>(Query, input)).Value, Is.EqualTo(42));
        Assert.That((await database.ReadFirstAsync<Row, Values>(Query, input))!.Value, Is.EqualTo(42));
        Assert.That((await database.ReadFirstNonNullAsync<Row, Values>(Query, input)).Value, Is.EqualTo(42));
        await foreach (var row in database.ReadMultipleAsync<Row, Values>(Query, input)) Assert.That(row.Value, Is.EqualTo(42));
    }

    [Test]
    public void ApiCoverage_EveryCommandProviderQueryHasTypedOverload()
        => TypedTemplateApiAssertions.HasTypedOverloads(typeof(DatabaseUrl));
}
