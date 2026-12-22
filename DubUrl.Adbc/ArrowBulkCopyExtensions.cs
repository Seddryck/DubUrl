using Apache.Arrow.Ipc;
using DubUrl.Mapping;

namespace DubUrl.Adbc;

/// <summary>Arrow-native bulk-copy operations for providers that opt into Arrow ingestion.</summary>
public static class ArrowBulkCopyExtensions
{
    /// <summary>Appends Arrow batches to an existing table using the selected connector.</summary>
    /// <inheritdoc cref="IArrowBulkCopyProvider.WriteAsync"/>
    /// <exception cref="NotSupportedException">The selected connector does not expose URL-based Arrow ingestion.</exception>
    /// <remarks>
    /// The caller retains ownership of the stream. This operation never converts or retries a consumed stream.
    /// Session-bound databases require the overload accepting an open AdbcSession.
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
        var provider = GetCapability(connectionUrl).Provider;
        if (provider is IArrowSessionBulkCopyProvider sessionProvider)
        {
            await WriteSessionAsync(connectionUrl, sessionProvider, new(tableName, schemaName), source,
                new(ColumnMapping: columnMapping), cancellationToken).ConfigureAwait(false);
            return;
        }

        await provider.WriteAsync(connectionUrl, tableName, schemaName, source, columnMapping,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Ingests Arrow batches using explicit destination and ingestion options.</summary>
    /// <remarks>The provider must support URL-based ingestion. Legacy providers support append, schema and column mapping.</remarks>
    public static async Task BulkCopyArrowAsync(this ConnectionUrl connectionUrl, IArrowArrayStream source,
        ArrowBulkCopyDestination destination, ArrowBulkCopyOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connectionUrl);
        options ??= new();
        Validate(source, destination, options, cancellationToken);
        var capability = GetCapability(connectionUrl);
        if (capability.Provider is IArrowSessionBulkCopyProvider provider)
        {
            await WriteSessionAsync(connectionUrl, provider, destination, source, options, cancellationToken).ConfigureAwait(false);
            return;
        }

        ValidateSupport(capability.Support, destination, options, openSession: false);
        await capability.Provider.WriteAsync(connectionUrl, destination.TableName, destination.SchemaName,
            source, options.ColumnMapping, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Ingests Arrow batches into the existing, caller-owned ADBC session.</summary>
    /// <remarks>
    /// The session and source remain open after completion, cancellation or failure. The provider releases acquired batches
    /// and statements before the task completes. Do not use the session concurrently.
    /// Discover supported options through AdbcSession.ArrowBulkCopyCapability before selecting an ingestion path.
    /// </remarks>
    public static async Task BulkCopyArrowAsync(this AdbcSession session, IArrowArrayStream source,
        ArrowBulkCopyDestination destination, ArrowBulkCopyOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        options ??= new();
        Validate(source, destination, options, cancellationToken);
        if (session.ArrowBulkCopyCapability?.Provider is not IArrowSessionBulkCopyProvider provider)
            throw new NotSupportedException("Arrow ingestion on an open ADBC session is not supported by this connector.");

        ValidateSupport(provider.Support, destination, options, openSession: true);
        await provider.WriteAsync(session, destination, source, options, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task WriteSessionAsync(ConnectionUrl connectionUrl, IArrowSessionBulkCopyProvider provider,
        ArrowBulkCopyDestination destination, IArrowArrayStream source, ArrowBulkCopyOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connectionUrl);
        Validate(source, destination, options, cancellationToken);
        ValidateSupport(provider.Support, destination, options, openSession: false);
        using var session = AdbcConnectionUrl.Open(connectionUrl.GetProviderFactory(), connectionUrl.Parse(), new(provider),
            new UrlCapabilities(connectionUrl));
        cancellationToken.ThrowIfCancellationRequested();
        await provider.WriteAsync(session, destination, source, options, cancellationToken).ConfigureAwait(false);
    }

    private static ArrowBulkCopyCapability GetCapability(ConnectionUrl connectionUrl)
        => connectionUrl.TryGetCapability<ArrowBulkCopyCapability>(out var capability) && capability is not null
            ? capability
            : throw new NotSupportedException("Arrow bulk copy is not supported by the selected provider/connector registration.");

    private sealed class UrlCapabilities(ConnectionUrl url) : IProviderCapabilitySource
    {
        public bool TryGetCapability<TCapability>(out TCapability? capability) where TCapability : class
            => url.TryGetCapability(out capability);
    }

    private static void Validate(IArrowArrayStream source, ArrowBulkCopyDestination destination,
        ArrowBulkCopyOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination.TableName);
        if (destination.SchemaName is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(destination.SchemaName);
        if (destination.CatalogName is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(destination.CatalogName);
        if (!Enum.IsDefined(options.Mode))
            throw new ArgumentOutOfRangeException(nameof(options), "Select exactly one defined Arrow ingestion mode.");
        if (options.ColumnMapping is { } mapping)
        {
            if (mapping.Count == 0)
                throw new ArgumentException("An explicit column mapping must select at least one field.", nameof(options));
            var destinations = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (sourceName, destinationName) in mapping)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(sourceName);
                ArgumentException.ThrowIfNullOrWhiteSpace(destinationName);
                if (!destinations.Add(destinationName))
                    throw new ArgumentException("An explicit column mapping cannot target the same destination column twice.", nameof(options));
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    private static void ValidateSupport(ArrowBulkCopySupport support, ArrowBulkCopyDestination destination,
        ArrowBulkCopyOptions options, bool openSession)
    {
        if (openSession && !support.SupportsOpenSession)
            throw new NotSupportedException("Arrow ingestion on an open ADBC session is not supported by this connector.");
        if (!openSession && !support.SupportsUrl)
            throw new NotSupportedException("This connector requires Arrow ingestion on an existing open ADBC session.");
        if (!support.SupportsMode(options.Mode))
            throw new NotSupportedException($"Arrow ingestion mode '{options.Mode}' is not supported by this connector.");

        ValidateDestinationSupport(support, destination, options.ColumnMapping);
    }

    private static void ValidateDestinationSupport(ArrowBulkCopySupport support, ArrowBulkCopyDestination destination,
        IReadOnlyDictionary<string, string>? columnMapping)
    {
        if (destination.SchemaName is not null && !support.SupportsSchema)
            throw new NotSupportedException("An explicit Arrow ingestion schema is not supported by this connector.");
        if (destination.CatalogName is not null && !support.SupportsCatalog)
            throw new NotSupportedException("An explicit Arrow ingestion catalog is not supported by this connector.");
        if (columnMapping is not null && !support.SupportsColumnMapping)
            throw new NotSupportedException("An explicit Arrow ingestion column mapping is not supported by this connector.");
    }
}
