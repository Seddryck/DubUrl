using Apache.Arrow.Ipc;
using DubUrl.Mapping;

namespace DubUrl.Adbc;

/// <summary>Ingests Arrow record batches into an existing database table.</summary>
public interface IArrowBulkCopyProvider
{
    /// <summary>Appends all batches from the source stream to the destination.</summary>
    /// <param name="connectionUrl">The destination connection URL. The provider owns and disposes any connection and driver resources it acquires.</param>
    /// <param name="tableName">The unqualified destination table identifier.</param>
    /// <param name="schemaName">The destination schema identifier, or null for the provider's default schema.</param>
    /// <param name="source">The caller-owned stream. The provider must release each batch it reads and must leave the stream open.</param>
    /// <param name="columnMapping">Source Arrow field name to destination column name. Null maps all fields by name.
    /// An explicit mapping selects only the listed fields. Missing, ambiguous or duplicate columns and incompatible types must be rejected.</param>
    /// <param name="cancellationToken">Cancellation for connection acquisition, batch reads and ingestion.</param>
    /// <remarks>
    /// The provider must honor the stream schema, including null values, and consume batches sequentially
    /// until the stream ends. Identifiers are interpreted as names using the destination's quoting and
    /// case rules. The provider must reject unsupported mappings before writing rows.
    /// Cancellation is cooperative and must propagate as OperationCanceledException when observed.
    /// Source and destination failures must propagate to the caller. The provider must release its
    /// resources on success, failure and cancellation before the task completes.
    /// Transaction and partial-write behavior are provider-specific.
    /// </remarks>
    Task WriteAsync(ConnectionUrl connectionUrl, string tableName, string? schemaName,
        IArrowArrayStream source, IReadOnlyDictionary<string, string>? columnMapping,
        CancellationToken cancellationToken);
}

/// <summary>Registers independent Arrow ingestion support with ProviderRegistration.WithCapabilities.</summary>
public sealed record ArrowBulkCopyCapability(IArrowBulkCopyProvider Provider)
{
    /// <summary>Describes the operations supported by the registered provider.</summary>
    public ArrowBulkCopySupport Support => Provider is IArrowSessionBulkCopyProvider sessionProvider
        ? sessionProvider.Support
        : ArrowBulkCopySupport.Legacy;
}

/// <summary>Registers Arrow ingestion on an attributed provider mapper.</summary>
public sealed class ArrowBulkCopyAttribute(
    [System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(
        System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type providerType)
    : ProviderCapabilityAttribute
{
    public override object CreateCapability() => new ArrowBulkCopyCapability(
        (IArrowBulkCopyProvider)(Activator.CreateInstance(providerType)
            ?? throw new InvalidOperationException("An Arrow bulk-copy provider must have a public parameterless constructor.")));
}
