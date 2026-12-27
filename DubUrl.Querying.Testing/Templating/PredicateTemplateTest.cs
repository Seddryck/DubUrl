using System.Data;
using DubUrl.Querying.Dialects;
using DubUrl.Querying.Dialects.Renderers;
using DubUrl.Querying.Parametrizing;
using DubUrl.Querying.Templating;
using Moq;
using NUnit.Framework;

namespace DubUrl.Querying.Testing.Templating;

public class PredicateTemplateTest
{
    private const string Source = "WHERE NOT $filter; format=\"predicate\"$ AND Id > $id; format=\"parameter\"$";

    [TestCase(false, "WHERE NOT (\"e\".\"External\"\"Id\" = ? OR ? IS NULL) AND Id > ?")]
    [TestCase(true, "WHERE NOT (\"e\".\"External\"\"Id\" = @p1 OR @p2 IS NULL) AND Id > @p3")]
    public void PredicateUsesTheExistingConnectorBindingInSqlOrder(bool named, string expected)
    {
        var dialect = new Mock<IDialect>();
        dialect.SetupGet(d => d.Renderer).Returns(new AnsiRenderer());
        dialect.Setup(d => d.RenderPredicate(It.IsAny<SqlPredicateContext>()))
            .Returns((SqlPredicateContext context) => $"{context.Column} = {context.Operand()} OR {context.Operand()} IS NULL");
        var template = new InlineTemplateCommandFactory(dialect.Object,
            named ? new NamedParametrizer() : new PositionalParametrizer()).Create(Source);
        var values = new Dictionary<string, object?>
        {
            ["filter"] = SqlPredicate.NullSafeEquals(new SqlColumn("External\"Id", "e"), new TemplateParameter(null, DbType.String)),
            ["id"] = 42
        };

        var command = template.RenderCommand(values);

        Assert.That(command.CommandText, Is.EqualTo(expected));
        Assert.That(command.Parameters.Select(p => p.DbType), Is.EqualTo(new[] { DbType.String, DbType.String, DbType.Int32 }));
        Assert.That(command.Parameters.Take(2).All(p => p.Value is null), Is.True);
        Assert.That(command.Parameters[2].Value, Is.EqualTo(42));
    }

    [Test]
    public void TemplateAdapterSeparatesPhysicalValuesAndColumnIdentity()
    {
        var left = new SqlColumn("name", "a.b");
        var other = new SqlColumn("id");
        var equality = SqlPredicate.NullSafeEquals(left, other);
        Assert.That(equality.ToPredicate(), Is.EqualTo(new QueryModel.NullSafeEquals(left.ToColumn(), other.ToColumn())));
        var typed = new TemplateParameter(null, DbType.String);
        var bound = SqlPredicate.NullSafeEquals(left, typed);
        Assert.That(bound.ToPredicate("p"), Is.EqualTo(new QueryModel.NullSafeEquals(left.ToColumn(), new QueryModel.Parameter("p"))));
        Assert.That(bound.Value, Is.SameAs(typed));
        Assert.That(SqlPredicate.LikeIgnoreCase(left, "!%!_!!").ToPredicate(),
            Is.EqualTo(new QueryModel.LikeIgnoreCase(left.ToColumn(), "!%!_!!")));
        Assert.That(SqlPredicate.JsonPathExists(left, "$.a[0]").ToPredicate(),
            Is.EqualTo(new QueryModel.JsonPathExists(left.ToColumn(), "$.a[0]")));
        var leap = new DateTimeOffset(2024, 2, 29, 0, 0, 0, TimeSpan.Zero);
        Assert.That(SqlPredicate.WithinLast(left, 1, SqlTimeUnit.Years, leap).ToPredicate(),
            Is.EqualTo(new QueryModel.WithinLast(left.ToColumn(), 1, QueryModel.TimeUnit.Years, leap)));
    }

    [TestCase(SqlTimeUnit.Seconds, 2, "2024-03-31T09:59:58Z")]
    [TestCase(SqlTimeUnit.Minutes, 2, "2024-03-31T09:58:00Z")]
    [TestCase(SqlTimeUnit.Hours, 2, "2024-03-31T08:00:00Z")]
    [TestCase(SqlTimeUnit.Days, 2, "2024-03-29T10:00:00Z")]
    [TestCase(SqlTimeUnit.Months, 1, "2024-02-29T10:00:00Z")]
    [TestCase(SqlTimeUnit.Years, 1, "2023-03-31T10:00:00Z")]
    [TestCase(SqlTimeUnit.Years, 0, "2024-03-31T10:00:00Z")]
    public void WithinLastNormalizesToUtcAndComputesTheInclusiveStart(SqlTimeUnit unit, int amount, string expected)
    {
        var anchor = new DateTimeOffset(2024, 3, 31, 12, 0, 0, TimeSpan.FromHours(2));
        var predicate = SqlPredicate.WithinLast(new SqlColumn("ts"), amount, unit, anchor);

        Assert.That(predicate.AsOf.Offset, Is.EqualTo(TimeSpan.Zero));
        Assert.That(predicate.Start, Is.EqualTo(DateTimeOffset.Parse(expected, System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Test]
    public void WithinLastClampsLeapDayWhenSubtractingYears()
    {
        var leapDay = new DateTimeOffset(2024, 2, 29, 9, 0, 0, TimeSpan.Zero);
        var predicate = SqlPredicate.WithinLast(new SqlColumn("ts"), 1, SqlTimeUnit.Years, leapDay);
        Assert.That(predicate.Start, Is.EqualTo(new DateTimeOffset(2023, 2, 28, 9, 0, 0, TimeSpan.Zero)));
    }

    [Test]
    public void UnsupportedAndInvalidPredicatesFailBeforeExecutingSql()
    {
        var dialect = new Mock<IDialect> { CallBase = true };
        dialect.SetupGet(d => d.Renderer).Returns(new AnsiRenderer());
        var template = new InlineTemplateCommandFactory(dialect.Object, new NamedParametrizer()).Create(Source);
        var column = new SqlColumn("payload");
        var values = new Dictionary<string, object?> { ["filter"] = SqlPredicate.JsonPathExists(column, "$.customer.id"), ["id"] = 42 };

        Assert.That(() => template.RenderCommand(values), Throws.TypeOf<NotSupportedException>()
            .With.Message.Contains("JsonPathExists").And.Message.Contains("dialect"));
        Assert.Throws<InvalidOperationException>(() => template.Render(values));
        values["filter"] = "1 = 1";
        Assert.Throws<ArgumentException>(() => template.RenderCommand(values));
        Assert.Throws<ArgumentException>(() => SqlPredicate.JsonPathExists(column, "$.*"));
        Assert.Throws<ArgumentException>(() => SqlPredicate.LikeIgnoreCase(column, "x!z"));
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlPredicate.WithinLast(column, -1, SqlTimeUnit.Hours, DateTimeOffset.UnixEpoch));
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlPredicate.WithinLast(column, 1, (SqlTimeUnit)99, DateTimeOffset.UnixEpoch));
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlPredicate.WithinLast(column, 1, SqlTimeUnit.Months, DateTimeOffset.MinValue));
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlPredicate.WithinLast(column, int.MaxValue, SqlTimeUnit.Hours, DateTimeOffset.MaxValue));
    }
}
