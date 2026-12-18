using Apache.Arrow.Ipc;

namespace DubUrl.Adbc;

/// <summary>Arrow-native bulk-copy operations for providers that opt into Arrow ingestion.</summary>
public static class ArrowBulkCopyExtensions
{
    /// <summary>Appends Arrow batches to an existing table using the selected connector.</summary>
    /// <inheritdoc cref="IArrowBulkCopyProvider.WriteAsync"/>
    /// <exception cref="NotSupportedException">The selected connector does not expose Arrow ingestion.</exception>
    /// <remarks>
    /// Use ConnectionUrl.TryGetCapability&lt;ArrowBulkCopyCapability&gt; to discover support before
    /// selecting an ingestion path. For a connector with only row bulk copy, use its IDataReader API
    /// with a separately prepared reader. This operation never converts or retries a consumed stream.
    /// The caller must dispose the source after the returned task completes, including on failure or cancellation.
    /// </remarks>
    public static async Task BulkCopyArrowAsync(this ConnectionUrl connectionUrl, string tableName,
        IArrowArrayStream source, string? schemaName = null,
        IReadOnlyDictionary<string, string>? columnMapping = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connectionUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        ArgumentNullException.ThrowIfNull(source);
        if (schemaName is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(schemaName);

        cancellationToken.ThrowIfCancellationRequested();
        if (!connectionUrl.TryGetCapability<ArrowBulkCopyCapability>(out var capability) || capability is null)
            throw new NotSupportedException("Arrow bulk copy is not supported by the selected provider/connector registration.");

        await capability.Provider.WriteAsync(connectionUrl, tableName, schemaName, source, columnMapping,
            cancellationToken).ConfigureAwait(false);
    }
}
