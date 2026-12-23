using Apache.Arrow.Adbc;
using DubUrl.Mapping;

namespace DubUrl.Adbc;

/// <summary>Owns an ADBC connection, database, and driver for Arrow-native access.</summary>
/// <remarks>
/// Dispose statements, result streams, and batches before the session. The connection
/// is borrowed: do not dispose it separately. A session is not thread safe.
/// </remarks>
public sealed class AdbcSession : IDisposable, IProviderCapabilitySource
{
    private readonly AdbcDriver driver;
    private readonly AdbcDatabase database;
    private readonly AdbcConnection connection;
    private readonly ArrowBulkCopyCapability? arrowBulkCopy;
    private readonly IProviderCapabilitySource? capabilities;
    private bool disposed;

    internal AdbcSession(AdbcDriver driver, AdbcDatabase database, AdbcConnection connection,
        ArrowBulkCopyCapability? arrowBulkCopy, IProviderCapabilitySource? capabilities = null)
        => (this.driver, this.database, this.connection, this.arrowBulkCopy, this.capabilities) = (driver, database, connection, arrowBulkCopy, capabilities);

    /// <summary>The borrowed Apache ADBC connection. Statements expose Arrow results directly.</summary>
    public AdbcConnection Connection
    {
        get
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return connection;
        }
    }

    /// <summary>The Arrow ingestion capability of the registration that opened this session, if any.</summary>
    public ArrowBulkCopyCapability? ArrowBulkCopyCapability
    {
        get
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return arrowBulkCopy;
        }
    }

    /// <summary>Gets an optional capability from the provider registration that opened this session.</summary>
    public bool TryGetCapability<TCapability>(out TCapability? capability) where TCapability : class
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (typeof(TCapability) == typeof(ArrowBulkCopyCapability))
        {
            capability = arrowBulkCopy as TCapability;
            return capability is not null;
        }

        if (capabilities is not null)
            return capabilities.TryGetCapability(out capability);

        capability = null;
        return false;
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        try
        {
            connection.Dispose();
        }
        finally
        {
            try { database.Dispose(); }
            finally { driver.Dispose(); }
        }
    }
}
