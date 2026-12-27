using NUnit.Framework;
using Q = DubUrl.QueryModel;

namespace DubUrl.Parser.Testing;

public class QueryModelAdapterTests
{
    [Test]
    public void PreservesSyntaxAlongsideDecodedValues()
    {
        var source = SqlParserAdapter.ParseCheckExpression("[amount] > 001.00", SqlDialect.SqlServer);
        Assert.That(source.ToPredicate(), Is.EqualTo(new Q.Comparison(new Q.Column("amount"), Q.ComparisonOperator.GreaterThan, Q.Literal.From(1m))));
        Assert.That(((SqlExpression.BinaryOp)source).Right, Is.EqualTo(new SqlExpression.Literal.Number("001.00")));
        var qualified = SqlParserAdapter.ParseCheckExpression("\"a.b\".\"x\" IS NOT NULL", SqlDialect.PostgreSql);
        Assert.That(qualified.ToPredicate(), Is.EqualTo(new Q.NullTest(new Q.Column("x", "a.b"), Q.NullOperator.IsNotNull)));
    }

    [TestCase("1234567890123456789012345678901234")]
    [TestCase("0.123456789012345678901234567891")]
    [TestCase("1e-50")]
    public void CannotRoundEvenOneBranch(string text)
    {
        var source = SqlParserAdapter.ParseCheckExpression($"amount > {text} OR amount IS NULL");
        Assert.Throws<NotSupportedException>(() => source.ToPredicate());
    }

    [Test]
    public void TypedAndNationalStrings()
    {
        var date = SqlParserAdapter.ParseCheckExpression("d = DATE '2024-02-29'");
        Assert.That(((Q.Comparison)date.ToPredicate()).Right, Is.EqualTo(Q.Literal.From(new DateOnly(2024, 2, 29))));
        var national = SqlParserAdapter.ParseCheckExpression("name = N'Å'", SqlDialect.SqlServer);
        Assert.That(((Q.Comparison)national.ToPredicate()).Right, Is.EqualTo(Q.Literal.From("Å")));
        Assert.That(((SqlExpression.BinaryOp)national).Right, Is.EqualTo(new SqlExpression.Literal.String("Å", true)));
        Assert.Throws<NotSupportedException>(() => new SqlExpression.Literal.TypedString("INTERVAL", "1").ToExpression());
    }

    [Test]
    public void KeepsLogicalOrder()
    {
        var source = SqlParserAdapter.ParseCheckExpression("amount > 100 OR amount IS NULL");
        var amount = new Q.Column("amount");
        Assert.That(source.ToPredicate(), Is.EqualTo(new Q.Logical(
            new Q.Comparison(amount, Q.ComparisonOperator.GreaterThan, Q.Literal.From(100m)),
            Q.LogicalOperator.Or, new Q.NullTest(amount))));
    }
}
