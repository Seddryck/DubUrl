using DubUrl.Querying.Dialects;
using NUnit.Framework;

namespace DubUrl.Core.Testing;

public class SchemaTypedIndexDefinitionTests
{
    [TestCase(SchemaIndexStructure.Default, true)]
    [TestCase(SchemaIndexStructure.Ordered, false)]
    public void OrderedLegacyDefinition_RoundTrips(SchemaIndexStructure structure, bool useProviderDefault)
    {
        var columns = new SchemaIndexColumn[] { new("a", true), new("b"), new("c", false) };
        var original = new SchemaIndexDefinition("ix", columns, true, structure);
        var typed = (SchemaOrderedIndexDefinition)original.ToTypedDefinition();
        Assert.Multiple(() =>
        {
            Assert.That(typed.UseProviderDefault, Is.EqualTo(useProviderDefault));
            Assert.That(typed.ToLegacyDefinition(), Is.EqualTo(original));
        });
    }

    [Test]
    public void HashDefinition_RoundTripsThroughQualifiedContext()
    {
        var index = new SchemaSqlObjectName("ix", "sales");
        var table = new TableDefinitionContext(new("orders", "sales"), ["a", "b"],
            Indexes: [new SchemaHashIndexDefinition("ix", ["a", "b"], true).ToLegacyDefinition()]);
        var typed = new SchemaHashIndexDefinition("ix", ["a", "b"], true);
        var context = new IndexDefinitionContext(index, table, typed);
        var recovered = (SchemaHashIndexDefinition)context.ToTypedDefinition();
        Assert.Multiple(() =>
        {
            Assert.That(context.Index, Is.EqualTo(index));
            Assert.That(context.Table, Is.EqualTo(table));
            Assert.That(context.Structure, Is.EqualTo(SchemaIndexStructure.Hash));
            Assert.That(context.Columns.All(column => column.Descending is null), Is.True);
            Assert.That(recovered.Keys, Is.EqualTo(typed.Keys));
            Assert.That(recovered.Unique, Is.True);
            Assert.That(table.ToTypedIndexes()!.Single(), Is.TypeOf<SchemaHashIndexDefinition>());
        });
    }

    [Test]
    public void HashWithDirection_CannotBeConvertedLosslessly()
    {
        var definition = new SchemaIndexDefinition("ix", [new("a", true)], false, SchemaIndexStructure.Hash);
        Assert.Throws<ArgumentException>(() => definition.ToTypedDefinition());
    }
}
