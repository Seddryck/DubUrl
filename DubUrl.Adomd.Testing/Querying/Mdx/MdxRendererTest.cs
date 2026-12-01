using DubUrl.Adomd.Querying.Mdx;
using DubUrl.Adomd.Mapping;
using DubUrl.Adomd.Wrappers;
using DubUrl.Mapping;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DubUrl.Adomd.Testing.Querying.Mdx;

public class MdxRendererTest
{
    [TestCase("foo", "[foo]")]
    [TestCase("foo bar", "[foo bar]")]
    [TestCase("[a]]b]", "[[a]]]]b]]]")]
    public void Render_Identity_Expected(string value, string expected)
        => Assert.That(new MdxRenderer().Render(value, "Identity"), Is.EqualTo(expected));

    [Test]
    public void RenderTemplate_QualifiedParent_QuotesEachSegmentBeforeChildren()
    {
        using var database = CreateMdxDatabase();
        var template = database.CreateTemplate("""$parent; format="identity"$.Children""");
        var values = new Dictionary<string, object?>
        {
            ["parent"] = new MdxQualifiedIdentifier(["Date", "Fiscal.Calendar", "Month]", "January 2005"])
        };
        const string expected = "[Date].[Fiscal.Calendar].[Month]]].[January 2005].Children";

        Assert.That(template.Render(values), Is.EqualTo(expected));
        Assert.That(template.RenderCommand(values).CommandText, Is.EqualTo(expected));
    }

    [Test]
    public void RenderTemplate_SingleIdentifierWithDot_QuotesItAsOneSegment()
    {
        using var database = CreateMdxDatabase();
        var template = database.CreateTemplate("""$name; format="identity"$""");

        Assert.That(template.Render(new Dictionary<string, object?> { ["name"] = "Fiscal.Calendar]" }),
            Is.EqualTo("[Fiscal.Calendar]]]"));
    }

    private static DatabaseUrl CreateMdxDatabase()
    {
        DbProviderFactories.RegisterFactory("Microsoft.AnalysisServices.AdomdClient", AdomdFactory.Instance);
        var registry = new ProviderCatalogBuilder()
            .AddModule(new AttributeProviderModule(typeof(SsasMultidimMapper).Assembly))
            .Build();
        return new DatabaseUrl(new ConnectionUrlFactory(registry), "ssasmdx://localhost/Sales");
    }

    [TestCase("foo", "\"foo\"")]
    [TestCase("foo bar", "\"foo bar\"")]
    [TestCase(1, "1")]
    [TestCase(1.2, "1.2")]
    [TestCase(true, "TRUE")]
    [TestCase("a\"b", "\"a\"\"b\"")]
    [TestCase('"', "\"\"\"\"")]
    public void Render_Value_Expected(object value, string expected)
        => Assert.That(new MdxRenderer().Render(value, "Value"), Is.EqualTo(expected));

    [TestCase("2023-10-19 16:12:00.123", "CDATE(\"2023-10-19 16:12:00.123\")")]
    [TestCase("2023-10-19 16:12:00", "CDATE(\"2023-10-19 16:12:00\")")]
    public void Render_ValueDateTime_Expected(DateTime value, string expected)
        => Assert.That(new MdxRenderer().Render(value, "Value"), Is.EqualTo(expected));
}
