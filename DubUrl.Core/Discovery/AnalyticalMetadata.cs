using System.Data;

namespace DubUrl.Discovery;

/// <summary>The metadata collections supported by an analytical reader.</summary>
public enum AnalyticalFeature
{
    Catalogs, Cubes, Perspectives, Tables, Columns, Measures, Dimensions, Hierarchies, Levels,
    PerspectiveMembership, DataTypes, SemanticViews, DimensionFields, Facts
}

/// <summary>Availability of an analytical metadata collection within the inspection scope.</summary>
public enum AnalyticalCoverage
{
    Available, Partial, Unsupported, Inaccessible
}

public enum AnalyticalObjectKind
{
    Catalog, Cube, Perspective, Table, Column, Measure, Dimension, Hierarchy, Level, SemanticView, DimensionField, Fact
}

/// <summary>An identity scoped to the catalog and, where applicable, a cube or perspective.</summary>
/// <remarks>The key is opaque and is independent of the displayed caption.</remarks>
public sealed record AnalyticalObjectId(AnalyticalObjectKind Kind, string Catalog, string? Scope, string Key)
{
    /// <summary>The containing semantic view, or this object's own qualified name for a semantic view.</summary>
    public AnalyticalSemanticViewName? SemanticView { get; init; }

    /// <summary>The provider's logical table name, when the semantic member belongs to one.</summary>
    public string? LogicalTable { get; init; }
}

/// <summary>A semantic view's catalog and name, with its schema when one is reported.</summary>
public sealed record AnalyticalSemanticViewName(string Catalog, string? Schema, string Name)
{
    public AnalyticalObjectId ToObjectId()
        => new(AnalyticalObjectKind.SemanticView, Catalog, null, Name) { SemanticView = this };

    public AnalyticalObjectId ToMemberId(AnalyticalObjectKind kind, string name, string? logicalTable = null)
    {
        if (kind is not (AnalyticalObjectKind.Measure or AnalyticalObjectKind.DimensionField or AnalyticalObjectKind.Fact))
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Expected a semantic view member kind.");

        return new(kind, Catalog, null, name) { SemanticView = this, LogicalTable = logicalTable };
    }
}

/// <summary>A provider-declared type and any facets reported by the endpoint.</summary>
public sealed record AnalyticalDataType(string NativeType, DbType? Type, long? Length, int? Precision, int? Scale);

public sealed record AnalyticalObject(AnalyticalObjectId Id, string Name, string Caption)
{
    public AnalyticalObjectId? Parent { get; init; }
    public string? UniqueName { get; init; }
    public AnalyticalDataType? DataType { get; init; }
    public bool? IsHidden { get; init; }
    public string? DisplayFolder { get; init; }
}

/// <summary>Associates a perspective with an object visible in that perspective.</summary>
public sealed record AnalyticalPerspectiveMember(AnalyticalObjectId Perspective, AnalyticalObjectId Member);

public sealed record AnalyticalDiagnostic(AnalyticalFeature? Feature, AnalyticalCoverage Coverage, string Message,
    AnalyticalObjectId? Object = null);

/// <summary>Catalog inventory and the analytical objects visible in the connection's current catalog.</summary>
public sealed record AnalyticalMetadata(
    IReadOnlyList<AnalyticalObject> Objects,
    IReadOnlyList<AnalyticalPerspectiveMember> PerspectiveMembers,
    IReadOnlyDictionary<AnalyticalFeature, AnalyticalCoverage> Coverage,
    IReadOnlyList<AnalyticalDiagnostic> Diagnostics);

/// <summary>Options for one read-only analytical metadata inspection.</summary>
public sealed record AnalyticalInspectionOptions
{
    /// <summary>A named, already loaded extension to inspect when supported by the provider.</summary>
    public string? SemanticViewExtension { get; init; }
}

/// <summary>Reads metadata from a borrowed open connection without changing its catalog or ownership.</summary>
public interface IAnalyticalMetadataReader
{
    /// <summary>Identifies native driver exceptions that indicate failure to access metadata or open a connection.</summary>
    bool IsAccessFailure(Exception exception) => false;

    ValueTask<AnalyticalMetadata> ReadAsync(IDbConnection connection, CancellationToken cancellationToken = default);

    /// <summary>Reads metadata with explicit options. The default retains the reader's existing behavior.</summary>
    ValueTask<AnalyticalMetadata> ReadAsync(IDbConnection connection, AnalyticalInspectionOptions options,
        CancellationToken cancellationToken)
        => ReadAsync(connection, cancellationToken);
}

public sealed record AnalyticalDiscoveryCapability(IAnalyticalMetadataReader Reader);
