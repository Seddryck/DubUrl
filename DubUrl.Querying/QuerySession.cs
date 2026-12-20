using System.Data;

namespace DubUrl.Querying;

/// <summary>Executes commands against a borrowed connection source.</summary>
public sealed class QuerySession
{
    private readonly DatabaseCommandExecutor _executor;

    public QuerySession(ConnectionSource source, Reading.CommandProvisionerFactory? provisioner = null, IQueryLogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        _executor = new(source.QueryContext, provisioner ?? new(), logger ?? NullQueryLogger.Instance, () => source);
    }

    public object? Scalar(CommandSpec command)
        => Normalize(_executor.ExecuteScalar(command.Provider, db => db.ExecuteScalar()));

    public async Task<object?> ScalarAsync(CommandSpec command, CancellationToken cancellationToken = default)
        => Normalize(await _executor.ExecuteScalarAsync(command.Provider, (db, token) => db.ExecuteScalarAsync(token), cancellationToken).ConfigureAwait(false));

    public object? First(CommandSpec command)
        => First<object>(command, reader => reader.ToExpandoObject());

    public Task<object?> FirstAsync(CommandSpec command, CancellationToken cancellationToken = default)
        => FirstAsync<object>(command, reader => reader.ToExpandoObject(), cancellationToken);

    public object? Single(CommandSpec command)
        => Single<object>(command, reader => reader.ToExpandoObject());

    public Task<object?> SingleAsync(CommandSpec command, CancellationToken cancellationToken = default)
        => SingleAsync<object>(command, reader => reader.ToExpandoObject(), cancellationToken);

    public IEnumerable<object> Many(CommandSpec command)
        => Many<object>(command, reader => reader.ToExpandoObject());

    public IAsyncEnumerable<object> ManyAsync(CommandSpec command, CancellationToken cancellationToken = default)
        => ManyAsync<object>(command, reader => reader.ToExpandoObject(), cancellationToken);

    public T? First<T>(CommandSpec command, Func<IDataReader, T> project) where T : class
        => _executor.ExecuteReader(command.Provider, reader => reader.Read() ? project(reader) : null);

    public Task<T?> FirstAsync<T>(CommandSpec command, Func<IDataReader, T> project, CancellationToken cancellationToken = default) where T : class
        => _executor.ExecuteReaderAsync(command.Provider, async (reader, token) =>
            await reader.ReadAsync(token).ConfigureAwait(false) ? project(reader) : null, cancellationToken);

    public T? Single<T>(CommandSpec command, Func<IDataReader, T> project) where T : class
        => _executor.ExecuteReader(command.Provider, reader =>
        {
            if (!reader.Read()) return null;
            var result = project(reader);
            return reader.Read() ? throw new InvalidOperationException("The query returned more than one row.") : result;
        });

    public Task<T?> SingleAsync<T>(CommandSpec command, Func<IDataReader, T> project, CancellationToken cancellationToken = default) where T : class
        => _executor.ExecuteReaderAsync(command.Provider, async (reader, token) =>
        {
            if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
            var result = project(reader);
            return await reader.ReadAsync(token).ConfigureAwait(false) ? throw new InvalidOperationException("The query returned more than one row.") : result;
        }, cancellationToken);

    public IEnumerable<T> Many<T>(CommandSpec command, Func<IDataReader, T> project)
        => _executor.Stream(command.Provider, project);

    public IAsyncEnumerable<T> ManyAsync<T>(CommandSpec command, Func<IDataReader, T> project, CancellationToken cancellationToken = default)
        => _executor.StreamAsync(command.Provider, project, cancellationToken);

    public IQueryResult Query(CommandSpec command, QueryRepresentation? representation = null)
        => _executor.Query(command.Provider, representation);

    public Task<IQueryResult> QueryAsync(CommandSpec command, QueryRepresentation? representation = null, CancellationToken cancellationToken = default)
        => _executor.QueryAsync(command.Provider, representation, cancellationToken);

    private static object? Normalize(object? value) => value == DBNull.Value ? null : value;
}
