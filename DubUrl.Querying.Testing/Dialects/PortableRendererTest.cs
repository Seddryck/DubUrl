using DubUrl.Querying.Dialects;
using DubUrl.Querying.Dialects.Renderers;
using DubUrl.Querying.Parametrizing;
using Moq;
using NUnit.Framework;
using Q = DubUrl.QueryModel;

namespace DubUrl.Querying.Testing.Dialects;

public class PortableRendererTest
{
    private static readonly Q.Parameter Input = new("input");
    private static readonly Dictionary<string, object?> Values = new() { ["input"] = "value" };

    private static QueryRenderer Renderer()
    {
        var dialect = new Mock<IQueryExpressionDialect>();
        dialect.SetupGet(d => d.Expressions).Returns(new TestExpressions());
        dialect.SetupGet(d => d.Renderer).Returns(new AnsiRenderer());
        dialect.Setup(d => d.ProjectBoolean(It.IsAny<Func<string>>())).Returns((Func<string> test) => test());
        return new QueryRenderer(dialect.Object, new NamedParametrizer());
    }

    [Test]
    public void RendersNestedArithmeticInOrder()
    {
        var difference = new Q.Arithmetic(Q.Literal.From(4), Q.ArithmeticOperator.Subtract, Input);
        var product = new Q.Arithmetic(new Q.Column("x"), Q.ArithmeticOperator.Multiply, difference);
        var sum = new Q.Arithmetic(product, Q.ArithmeticOperator.Add, Input);
        var result = Renderer().RenderValue(new Q.Arithmetic(sum, Q.ArithmeticOperator.Divide, Q.Literal.From(2)), Values);
        Assert.That(result.Sql, Is.EqualTo("divide(((\"x\" * (@p1 - @p2)) + @p3),@p4)"));
        Assert.That(result.Bindings.Select(b => b.Value), Is.EqualTo(new object[] { 4, "value", "value", 2 }));
    }

    [Test]
    public void TextSearchBindsEachOccurrenceInDialectOrder()
    {
        const string search = "50%_off[!]'";
        var operand = new Q.Call(Q.Function.Lower, new Q.Call(Q.Function.Trim, Input));
        var match = new Q.TextMatch(operand, Q.TextMatchOperator.EndsWith, Q.Literal.From(search), Q.TextComparison.IgnoreCase);
        var result = Renderer().RenderPredicate(new Q.Not(match), Values);
        Assert.That(result.Sql, Is.EqualTo("(NOT EndsWith_IgnoreCase(@p1,Lower(Trim(@p2)),@p3))"));
        Assert.That(result.Bindings.Select(b => b.Value), Is.EqualTo(new[] { search, "value", search }));
    }

    [Test]
    public void RendersNumericPartsAndConditions()
    {
        foreach (var part in Enum.GetValues<Q.DatePart>())
        {
            var date = new Q.ScalarConversion(Input, Q.ScalarType.Text, Q.ScalarType.DateTime);
            var test = new Q.Comparison(new Q.Extract(date, part), Q.ComparisonOperator.Equal, Q.Literal.From(1));
            var expression = new Q.Conditional(test, Q.Literal.From(10), Q.Literal.From(null));
            var value = Renderer().RenderValue(expression, Values);
            Assert.That(value.Sql, Is.EqualTo($"(CASE WHEN ({part}(DateTime(@p1)) = @p2) THEN @p3 ELSE @p4 END)"));
            Assert.That(value.Bindings.Select(b => b.Value), Is.EqualTo(new object?[] { "value", 1, 10, null }));
        }
    }

    [Test]
    public void DispatchesTypedConversionsAndRejectsUnsupportedDialects()
    {
        var basic = new QueryRenderer(Mock.Of<IQueryDialect>(), new NamedParametrizer());
        foreach (var target in Enum.GetValues<Q.ScalarType>().Where(t => Q.ScalarConversion.Supports(Q.ScalarType.Text, t)))
        {
            var convert = new Q.ScalarConversion(Input, Q.ScalarType.Text, target);
            Assert.That(Renderer().RenderValue(convert, Values).Sql, Is.EqualTo($"{target}(@p1)"));
            Assert.Throws<NotSupportedException>(() => basic.RenderValue(convert, Values));
        }
        Assert.Throws<NotSupportedException>(() => basic.RenderValue(new Q.Extract(Input, Q.DatePart.Month), Values));
        Assert.Throws<NotSupportedException>(() => Renderer().RenderValue(
            new Q.Call(Q.Function.ForProvider("test", "untrusted"), Input), Values));
    }

    [Test]
    public void DialectCanTypeDecimalBindingsWithoutInliningValues()
    {
        var test = new Q.Comparison(Input, Q.ComparisonOperator.GreaterThan, Q.Literal.From(2.5m));
        var result = Renderer().RenderPredicate(test, new Dictionary<string, object?> { ["input"] = 3.5m });
        Assert.That(result.Sql, Is.EqualTo("(numeric(@p1) > numeric(@p2))"));
        Assert.That(result.Bindings.Select(b => b.Value), Is.EqualTo(new[] { 3.5m, 2.5m }));
        Assert.That(Renderer().RenderValue(new Q.Literal(typeof(decimal), null)).Sql, Is.EqualTo("numeric(@p1)"));
    }

    private sealed class TestExpressions : IQueryExpressionSql
    {
        public string Placeholder(string placeholder, Type? valueType) => valueType == typeof(decimal) ? $"numeric({placeholder})" : placeholder;
        public string Divide(Func<string> left, Func<string> right) => $"divide({left()},{right()})";
        public string TextFunction(Q.Function function, Func<string> operand) => $"{function.Name}({operand()})";
        public string Match(Q.TextMatchOperator op, Q.TextComparison comparison, Func<string> operand, Func<string> search)
            => $"{op}_{comparison}({search()},{operand()},{search()})";
        public string Extract(Q.DatePart part, Q.ScalarType source, Func<string> operand) => $"{part}({operand()})";
        public string ConvertScalar(Q.ScalarType source, Q.ScalarType target, Func<string> operand) => $"{target}({operand()})";
    }
}
