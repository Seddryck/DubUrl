using DubUrl.Querying.Reading;
using System.Data;
using System.Data.Common;
using System.Runtime.CompilerServices;

namespace DubUrl.Querying;

internal sealed class DatabaseCommandExecutor
{
    private readonly ConnectionUrl _connectionUrl;
    private readonly CommandProvisionerFactory _commandProvisionerFactory;
    private readonly IQueryLogger _queryLogger;
    private readonly Func<ConnectionSource> _source;

    public DatabaseCommandExecutor(ConnectionUrl connectionUrl, CommandProvisionerFactory commandProvisionerFactory, IQueryLogger queryLogger, Func<ConnectionSource> source)
        => (_connectionUrl, _commandProvisionerFactory, _queryLogger, _source) = (connectionUrl, commandProvisionerFactory, queryLogger, source);

    public T ExecuteScalar<T>(ICommandProvider commandProvider, Func<IDbCommand, T> consume)
    {
        using var lease = _source().Acquire();
        using var command = CreateCommand(commandProvider, lease.Handle);
        var result = SqlErrorTranslation.Execute(command, () => consume(command));
        OutputParameterBindings.Capture(command);
        return result;
    }

    public T ExecuteReader<T>(ICommandProvider commandProvider, Func<IDataReader, T> consume)
    {
        using var lease = _source().Acquire();
        using var command = CreateCommand(commandProvider, lease.Handle);
        T result;
        using (var reader = SqlErrorTranslation.Execute(command, command.ExecuteReader))
            result = SqlErrorTranslation.Execute(command, () => consume(reader));
        OutputParameterBindings.Capture(command);
        return result;
    }

    public IDbCommand PrepareOwnedCommand(ICommandProvider commandProvider)
    {
        var lease = _source().Acquire();
        try
        {
            return new OwnedDbCommand(CreateCommand(commandProvider, lease.Handle), lease.Handle, lease);
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    public OwnedDataReader ExecuteOwnedReader(ICommandProvider commandProvider)
        => ExecuteOwned(commandProvider, OpenReader);

    public Task<OwnedDataReader> ExecuteOwnedReaderAsync(ICommandProvider commandProvider, CancellationToken cancellationToken)
        => ExecuteOwnedAsync(commandProvider, OpenReaderAsync, cancellationToken);

    public IQueryResult Query(ICommandProvider commandProvider, QueryRepresentation? representation)
        => ExecuteOwned<IQueryResult>(commandProvider, (command, lease) =>
        {
            var arrow = SelectArrow(command, representation);
            return arrow is null
                ? QueryResult.FromReader(OpenReader(command, lease), ReaderSupport(command))
                : OpenArrow(command, lease, arrow, default);
        });

    public Task<IQueryResult> QueryAsync(ICommandProvider commandProvider, QueryRepresentation? representation, CancellationToken cancellationToken)
        => ExecuteOwnedAsync<IQueryResult>(commandProvider, async (command, lease, token) =>
        {
            var arrow = SelectArrow(command, representation);
            return arrow is null
                ? QueryResult.FromReader(await OpenReaderAsync(command, lease, token).ConfigureAwait(false), ReaderSupport(command))
                : OpenArrow(command, lease, arrow, token);
        }, cancellationToken);

    private static IArrowQueryCommand? SelectArrow(IDbCommand command, QueryRepresentation? representation)
    {
        if (command is IArrowQueryCommand arrow && representation is (null or QueryRepresentation.ArrowStream))
            return arrow;
        QueryResult.RequireReader(representation);
        return null;
    }

    private static QueryRepresentationSupport ReaderSupport(IDbCommand command)
        => command is IArrowQueryCommand ? QueryRepresentationSupport.Adapted : QueryRepresentationSupport.Native;

    private static QueryResult OpenArrow(IDbCommand command, ConnectionLease lease, IArrowQueryCommand arrow, CancellationToken token)
    {
        var stream = SqlErrorTranslation.Execute(command, () => arrow.ExecuteArrow(token), token);
        return new QueryResult(stream, QueryRepresentation.ArrowStream, QueryRepresentationSupport.Native,
            () => arrow.GetArrowColumns(stream), command, lease);
    }

    private static OwnedDataReader OpenReader(IDbCommand command, ConnectionLease lease)
        => new(SqlErrorTranslation.Execute(command, command.ExecuteReader), command, lease);

    private static async Task<OwnedDataReader> OpenReaderAsync(DbCommand command, ConnectionLease lease, CancellationToken cancellationToken)
    {
        var reader = await SqlErrorTranslation.ExecuteAsync(command, () => command.ExecuteReaderAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        return new OwnedDataReader(reader, command, lease);
    }

    private T ExecuteOwned<T>(ICommandProvider commandProvider, Func<IDbCommand, ConnectionLease, T> execute)
    {
        var lease = _source().Acquire();
        try
        {
            var command = CreateCommand(commandProvider, lease.Handle);
            try
            {
                return execute(command, lease);
            }
            catch
            {
                command.Dispose();
                throw;
            }
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    private async Task<T> ExecuteOwnedAsync<T>(
        ICommandProvider commandProvider,
        Func<DbCommand, ConnectionLease, CancellationToken, Task<T>> execute,
        CancellationToken cancellationToken)
    {
        var lease = await _source().AcquireAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var command = CreateDbCommand(commandProvider, lease.Connection);
            try
            {
                return await execute(command, lease, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                await command.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        catch
        {
            await lease.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task<T> ExecuteScalarAsync<T>(
        ICommandProvider commandProvider,
        Func<DbCommand, CancellationToken, Task<T>> consume,
        CancellationToken cancellationToken)
    {
        await using var lease = await _source().AcquireAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateDbCommand(commandProvider, lease.Connection);
        var result = await SqlErrorTranslation.ExecuteAsync(command, () => consume(command, cancellationToken), cancellationToken).ConfigureAwait(false);
        OutputParameterBindings.Capture(command);
        return result;
    }

    public async Task<T> ExecuteReaderAsync<T>(
        ICommandProvider commandProvider,
        Func<DbDataReader, CancellationToken, Task<T>> consume,
        CancellationToken cancellationToken)
    {
        await using var lease = await _source().AcquireAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateDbCommand(commandProvider, lease.Connection);
        T result;
        await using (var reader = await SqlErrorTranslation.ExecuteAsync(command, () => command.ExecuteReaderAsync(cancellationToken), cancellationToken).ConfigureAwait(false))
            result = await SqlErrorTranslation.ExecuteAsync(command, () => consume(reader, cancellationToken), cancellationToken).ConfigureAwait(false);
        OutputParameterBindings.Capture(command);
        return result;
    }

    public IEnumerable<T> Stream<T>(ICommandProvider commandProvider, Func<IDataReader, T> project)
    {
        using var lease = _source().Acquire();
        using var command = CreateCommand(commandProvider, lease.Handle);
        var reader = SqlErrorTranslation.Execute(command, command.ExecuteReader);
        try
        {
            Func<bool> read = reader.Read;
            Func<T> readRow = () => project(reader);
            while (SqlErrorTranslation.Execute(command, read))
                yield return SqlErrorTranslation.Execute(command, readRow);
        }
        finally
        {
            reader.Dispose();
            OutputParameterBindings.Capture(command);
        }
    }

    public async IAsyncEnumerable<T> StreamAsync<T>(
        ICommandProvider commandProvider,
        Func<DbDataReader, T> project,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var lease = await _source().AcquireAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateDbCommand(commandProvider, lease.Connection);
        var reader = await SqlErrorTranslation.ExecuteAsync(command, () => command.ExecuteReaderAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        try
        {
            Func<Task<bool>> read = () => reader.ReadAsync(cancellationToken);
            Func<T> readRow = () => project(reader);
            while (await SqlErrorTranslation.ExecuteAsync(command, read, cancellationToken).ConfigureAwait(false))
                yield return SqlErrorTranslation.Execute(command, readRow, cancellationToken);
        }
        finally
        {
            await reader.DisposeAsync().ConfigureAwait(false);
            OutputParameterBindings.Capture(command);
        }
    }

    private IDbCommand CreateCommand(ICommandProvider commandProvider, IDbConnection connection)
    {
        var command = connection.CreateCommand();
        try
        {
            Provision(commandProvider, command);
            return command;
        }
        catch
        {
            command.Dispose();
            throw;
        }
    }

    private DbCommand CreateDbCommand(ICommandProvider commandProvider, DbConnection connection)
    {
        var command = connection.CreateCommand();
        try
        {
            Provision(commandProvider, command);
            return command;
        }
        catch
        {
            command.Dispose();
            throw;
        }
    }

    private void Provision(ICommandProvider commandProvider, IDbCommand command)
    {
        foreach (var provisioner in _commandProvisionerFactory.Instantiate(commandProvider, _connectionUrl))
            provisioner.Execute(command);
        _queryLogger.Log(command.CommandText);
    }
}
