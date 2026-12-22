using System.Data;

namespace DubUrl.Querying;

// Implemented by commands in the optional ADBC assembly. Core only owns the payload.
internal interface IArrowQueryCommand
{
    IDisposable ExecuteArrow(CancellationToken cancellationToken);
    IReadOnlyList<QueryColumn> GetArrowColumns(IDisposable stream);
}

internal sealed class QueryResult(
    IDisposable payload,
    QueryRepresentation representation,
    QueryRepresentationSupport support,
    Func<IReadOnlyList<QueryColumn>> readColumns,
    IDbCommand? command = null,
    ConnectionLease? lease = null) : IQueryResult
{
    private readonly object _sync = new();
    private readonly DisposalCompletion _disposal = new();
    private bool _claimed;
    private bool _disposed;

    internal static QueryResult FromReader(IDataReader reader, QueryRepresentationSupport support = QueryRepresentationSupport.Native)
        => new(reader, QueryRepresentation.DataReader, support, () =>
            Array.AsReadOnly(Enumerable.Range(0, reader.FieldCount)
                .Select(i => new QueryColumn(reader.GetName(i), reader.GetDataTypeName(i))).ToArray()));

    public IReadOnlyList<QueryColumn> Columns
    {
        get
        {
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return readColumns();
            }
        }
    }

    public QueryRepresentationSupport GetSupport(QueryRepresentation requested)
        => requested == representation ? support : QueryRepresentationSupport.Unsupported;

    public IDataReader AsDataReader() => Claim<IDataReader>(QueryRepresentation.DataReader);

    internal T Claim<T>(QueryRepresentation requested) where T : class, IDisposable
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_claimed)
                throw new InvalidOperationException("The query result has already been claimed.");
            var value = GetPayload<T>(requested);
            _claimed = true;
            return value;
        }
    }

    internal T GetPayload<T>(QueryRepresentation requested) where T : class, IDisposable
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (GetSupport(requested) == QueryRepresentationSupport.Unsupported || payload is not T value)
                throw new NotSupportedException($"This query result does not provide {requested} access.");
            return value;
        }
    }

    internal ValueTask<T> ReadArrowAsync<T>(Func<ValueTask<T>> read, CancellationToken cancellationToken)
    {
        lock (_sync)
            ObjectDisposedException.ThrowIf(_disposed, this);
        return SqlErrorTranslation.ExecuteValueAsync(command!, read, cancellationToken);
    }

    public void Dispose() => Release(false).GetAwaiter().GetResult();

    public ValueTask DisposeAsync() => Release(true);

    private ValueTask Release(bool asynchronous)
    {
        lock (_sync)
            _disposed = true;

        return _disposal.Run(async () =>
        {
            try
            {
                if (asynchronous && payload is IAsyncDisposable asyncPayload)
                    await asyncPayload.DisposeAsync().ConfigureAwait(false);
                else
                    payload.Dispose();
                if (command is not null)
                    OutputParameterBindings.Capture(command);
            }
            finally
            {
                try
                {
                    if (asynchronous && command is IAsyncDisposable asyncCommand)
                        await asyncCommand.DisposeAsync().ConfigureAwait(false);
                    else
                        command?.Dispose();
                }
                finally
                {
                    if (asynchronous && lease is not null)
                        await lease.DisposeAsync().ConfigureAwait(false);
                    else
                        lease?.Dispose();
                }
            }
        });
    }

    internal static void RequireReader(QueryRepresentation? requested)
    {
        if (requested is not (null or QueryRepresentation.DataReader))
            throw new NotSupportedException($"This database does not provide {requested} access.");
    }
}
