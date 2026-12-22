using Apache.Arrow.Ipc;

namespace DubUrl.Adbc;

/// <summary>Ingestion modes that a session-aware Arrow provider can support.</summary>
[Flags]
public enum ArrowBulkCopyMode
{
    /// <summary>Writes to an existing destination table.</summary>
    Append = 1,
    /// <summary>Creates a new table and writes the input.</summary>
    Create = 2,
    /// <summary>Replaces an existing destination table.</summary>
    Replace = 4,
    /// <summary>Creates a missing table or appends to an existing one.</summary>
    CreateOrAppend = 8
}

/// <summary>Names of the destination table, schema and catalog. Null selects the provider's default.</summary>
public sealed record ArrowBulkCopyDestination(string TableName, string? SchemaName = null, string? CatalogName = null);

/// <summary>Options for one Arrow ingestion operation.</summary>
/// <param name="Mode">A single ingestion mode. The default is append.</param>
/// <param name="ColumnMapping">An optional selection of source fields and their destination names. Null maps all fields by name.</param>
public sealed record ArrowBulkCopyOptions(ArrowBulkCopyMode Mode = ArrowBulkCopyMode.Append,
    IReadOnlyDictionary<string, string>? ColumnMapping = null);

/// <summary>Operations supported by an Arrow provider registration.</summary>
/// <param name="Modes">The supported ingestion modes, combined as flags.</param>
/// <param name="SupportsOpenSession">Whether the provider can ingest on a borrowed session.</param>
/// <param name="SupportsUrl">Whether ingestion can safely open and dispose a destination session.</param>
/// <param name="SupportsSchema">Whether an explicit schema is accepted.</param>
/// <param name="SupportsCatalog">Whether an explicit catalog is accepted.</param>
/// <param name="SupportsColumnMapping">Whether an explicit field selection or mapping is accepted.</param>
public sealed record ArrowBulkCopySupport(ArrowBulkCopyMode Modes, bool SupportsOpenSession, bool SupportsUrl,
    bool SupportsSchema, bool SupportsCatalog, bool SupportsColumnMapping)
{
    internal static ArrowBulkCopySupport Legacy { get; } =
        new(ArrowBulkCopyMode.Append, false, true, true, false, true);

    /// <summary>Determines whether an individual ingestion mode is supported.</summary>
    public bool SupportsMode(ArrowBulkCopyMode mode)
        => Enum.IsDefined(mode) && (Modes & mode) == mode;
}

/// <summary>Opt-in extension for providers that can ingest on an existing native ADBC session.</summary>
public interface IArrowSessionBulkCopyProvider : IArrowBulkCopyProvider
{
    /// <summary>Supported operations for this registered driver implementation.</summary>
    /// <remarks>Set SupportsUrl to false when the destination exists only for the lifetime of an open session.</remarks>
    ArrowBulkCopySupport Support { get; }

    /// <summary>Ingests Arrow batches through the borrowed session.</summary>
    /// <remarks>
    /// The provider must not dispose or reopen the session or its connection. It owns any statements
    /// and batches it acquires, and releases them before completing the task. The source stream stays
    /// caller-owned. Consume successive batches sequentially using bounded memory, observe cancellation,
    /// and propagate failures without retrying consumed input. Validate unsupported operations before
    /// consuming the source where possible. Honor the stream schema and preserve Arrow nulls.
    /// Create, replace and create-or-append apply once to the whole operation.
    /// Transaction and partial-write behavior are provider-specific.
    /// </remarks>
    Task WriteAsync(AdbcSession session, ArrowBulkCopyDestination destination, IArrowArrayStream source,
        ArrowBulkCopyOptions options, CancellationToken cancellationToken);

    Task IArrowBulkCopyProvider.WriteAsync(ConnectionUrl connectionUrl, string tableName, string? schemaName,
        IArrowArrayStream source, IReadOnlyDictionary<string, string>? columnMapping, CancellationToken cancellationToken)
        => ArrowBulkCopyExtensions.WriteSessionAsync(connectionUrl, this,
            new ArrowBulkCopyDestination(tableName, schemaName), source,
            new ArrowBulkCopyOptions(ColumnMapping: columnMapping), cancellationToken);
}
