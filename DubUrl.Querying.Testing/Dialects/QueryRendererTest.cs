using DubUrl.Querying.Dialects;
using DubUrl.Querying.Dialects.Renderers;
using DubUrl.Querying.Parametrizing;
using Moq;
using NUnit.Framework;
using Q = DubUrl.QueryModel;

namespace DubUrl.Querying.Testing.Dialects;

public class QueryRendererTest
{
    [Test]
    public void QuotesTableAndProjectionAliasesUsingPortableSyntax()
    {
        var dialect = new Mock<IQueryDialect>();
        dialect.SetupGet(d => d.Renderer).Returns(new AnsiRenderer());
        var table = new SchemaSqlObjectName("sales");
        dialect.Setup(d => d.RenderTableName(table)).Returns("\"sales\"");
        var renderer = new QueryRenderer(dialect.Object, new NamedParametrizer());
        var query = new Q.SelectQuery(new Q.NamedSource(new Q.ObjectName("sales"), "s"),
            [new(new Q.Column("amount", "s"), "value")]);

        Assert.That(renderer.Render(query).Sql, Is.EqualTo("SELECT \"s\".\"amount\" AS \"value\" FROM \"sales\" \"s\""));
    }
}
