namespace DubUrl.Querying.Dialects;

/// <summary>Common identity of a typed index definition within its owning table context.</summary>
public interface ISchemaIndexDefinition
{
    string Name { get; }
}

/// <summary>An index with ordered keys and optional uniqueness.</summary>
public sealed record SchemaOrderedIndexDefinition(string Name, IReadOnlyList<SchemaIndexColumn> Columns,
    bool Unique = false, bool UseProviderDefault = true) : ISchemaIndexDefinition
{
    public SchemaIndexDefinition ToLegacyDefinition()
        => new(Name, Columns, Unique, UseProviderDefault ? SchemaIndexStructure.Default : SchemaIndexStructure.Ordered);
}

/// <summary>An index with equality keys and no sort directions.</summary>
public sealed record SchemaHashIndexDefinition(string Name, IReadOnlyList<string> Keys,
    bool Unique = false) : ISchemaIndexDefinition
{
    public SchemaIndexDefinition ToLegacyDefinition()
        => new(Name, Keys.Select(key => new SchemaIndexColumn(key)).ToArray(), Unique, SchemaIndexStructure.Hash);
}

public static class SchemaIndexDefinitionExtensions
{
    /// <summary>Adapts supported typed definitions to the original provider rendering contract.</summary>
    public static SchemaIndexDefinition ToLegacyDefinition(this ISchemaIndexDefinition definition)
        => definition switch
        {
            SchemaOrderedIndexDefinition ordered => ordered.ToLegacyDefinition(),
            SchemaHashIndexDefinition hash => hash.ToLegacyDefinition(),
            null => throw new ArgumentNullException(nameof(definition)),
            _ => throw new NotSupportedException($"Index definition '{definition.GetType().Name}' has no legacy representation.")
        };
}
