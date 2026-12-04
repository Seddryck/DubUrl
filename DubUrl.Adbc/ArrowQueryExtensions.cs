using Apache.Arrow;
using Apache.Arrow.Ipc;
using DubUrl.Querying;

namespace DubUrl.Adbc;

/// <summary>Typed Arrow access for query results produced by the ADBC integration.</summary>
public static class ArrowQueryExtensions
{
    /// <summary>Returns the original Arrow schema without claiming the result or reading a batch.</summary>
    public static Schema GetArrowSchema(this IQueryResult result)
        => RequireArrowResult(result).GetPayload<IArrowArrayStream>(QueryRepresentation.ArrowStream).Schema;

    /// <summary>Claims the Arrow stream. Disposing it releases the query result and its execution resources.</summary>
    public static IArrowArrayStream AsArrowStream(this IQueryResult result)
    {
        var owner = RequireArrowResult(result);
        return new OwnedArrowStream(owner, owner.Claim<IArrowArrayStream>(QueryRepresentation.ArrowStream));
    }

    /// <summary>Executes a query and transfers ownership of the execution to the Arrow stream.</summary>
    public static Task<IArrowArrayStream> ExecuteArrowStreamAsync(this IAsyncDatabaseUrl database, string query, CancellationToken cancellationToken = default)
        => ClaimArrowStreamAsync(database.QueryAsync(query, cancellationToken, QueryRepresentation.ArrowStream));

    /// <inheritdoc cref="ExecuteArrowStreamAsync(IAsyncDatabaseUrl, string, CancellationToken)"/>
    public static Task<IArrowArrayStream> ExecuteArrowStreamAsync(this IAsyncDatabaseUrl database, ICommandProvider commandProvider, CancellationToken cancellationToken = default)
        => ClaimArrowStreamAsync(database.QueryAsync(commandProvider, cancellationToken, QueryRepresentation.ArrowStream));

    private static async Task<IArrowArrayStream> ClaimArrowStreamAsync(Task<IQueryResult> execution)
    {
        var result = await execution.ConfigureAwait(false);
        try { return result.AsArrowStream(); }
        catch
        {
            await result.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static QueryResult RequireArrowResult(IQueryResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result as QueryResult ?? throw new NotSupportedException("This query result does not provide Arrow stream access.");
    }

    private sealed class OwnedArrowStream(QueryResult owner, IArrowArrayStream stream) : IArrowArrayStream
    {
        public Schema Schema => owner.GetArrowSchema();

        public async ValueTask<RecordBatch?> ReadNextRecordBatchAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var batch = await owner.ReadArrowAsync(() => stream.ReadNextRecordBatchAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested)
                {
                    batch?.Dispose();
                    cancellationToken.ThrowIfCancellationRequested();
                }
                return batch;
            }
            catch
            {
                await owner.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        public void Dispose() => owner.Dispose();
    }
}
