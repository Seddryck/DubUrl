using DubUrl.Discovery;
using NUnit.Framework;

namespace DubUrl.Core.Testing;

public class AnalyticalSemanticViewTests
{
    [Test]
    public void IdentityIncludesSchemaViewRoleAndLogicalTable()
    {
        var view = new AnalyticalSemanticViewName("catalog", "sales", "report");
        var measure = view.ToMemberId(AnalyticalObjectKind.Measure, "name", "orders");

        Assert.Multiple(() =>
        {
            Assert.That(view.ToObjectId().Kind, Is.EqualTo(AnalyticalObjectKind.SemanticView));
            Assert.That(measure.SemanticView, Is.EqualTo(view));
            Assert.That(measure, Is.EqualTo(view.ToMemberId(AnalyticalObjectKind.Measure, "name", "orders")));
            Assert.That(measure, Is.Not.EqualTo(view.ToMemberId(AnalyticalObjectKind.Measure, "name", "returns")));
            Assert.That(measure, Is.Not.EqualTo(view.ToMemberId(AnalyticalObjectKind.Fact, "name", "orders")));
            Assert.That(measure, Is.Not.EqualTo((view with { Schema = "finance" })
                .ToMemberId(AnalyticalObjectKind.Measure, "name", "orders")));
            Assert.That(measure, Is.Not.EqualTo((view with { Name = "overview" })
                .ToMemberId(AnalyticalObjectKind.Measure, "name", "orders")));
        });
    }

    [Test]
    public void OlapDimensionsRetainTheirOwnKind()
    {
        var view = new AnalyticalSemanticViewName("catalog", "sales", "report");

        Assert.Throws<ArgumentOutOfRangeException>(() => view.ToMemberId(AnalyticalObjectKind.Dimension, "Date"));
        Assert.That(view.ToMemberId(AnalyticalObjectKind.DimensionField, "Date").Kind,
            Is.EqualTo(AnalyticalObjectKind.DimensionField));
    }
}
