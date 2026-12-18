using Apache.Arrow.Ipc;
using DubUrl.Querying;
using ClientCommand = Apache.Arrow.Adbc.Client.AdbcCommand;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;

namespace DubUrl.Adbc;

internal sealed class AdbcCommandWrapper(DbConnection connection, ClientCommand inner) : DbCommand, IArrowQueryCommand
{
    [AllowNull]
    public override string CommandText { get => inner.CommandText; set => inner.CommandText = value ?? string.Empty; }
    public override int CommandTimeout { get => inner.CommandTimeout; set => inner.CommandTimeout = value; }
    public override CommandType CommandType { get => inner.CommandType; set => inner.CommandType = value; }
    public override bool DesignTimeVisible { get; set; }
    public override UpdateRowSource UpdatedRowSource { get; set; }
    [AllowNull]
    protected override DbConnection DbConnection
    {
        get => connection;
        set
        {
            if (!ReferenceEquals(value, connection))
                throw new NotSupportedException("Create a command from its ADBC connection.");
        }
    }
    protected override DbParameterCollection DbParameterCollection => inner.Parameters;
    protected override DbTransaction? DbTransaction { get => inner.Transaction; set => inner.Transaction = value; }
    public override void Cancel() => inner.AdbcStatement.Cancel();
    public override void Prepare() => inner.Prepare();
    protected override DbParameter CreateDbParameter() => inner.CreateParameter();
    public override int ExecuteNonQuery() => inner.ExecuteNonQuery();

    IDisposable IArrowQueryCommand.ExecuteArrow(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IArrowArrayStream stream;
        try
        {
            using var registration = AdbcCancellation.Register(cancellationToken, Cancel);
            cancellationToken.ThrowIfCancellationRequested();
            // ExecuteQuery binds the Apache client's parameters but never creates a row reader.
            stream = inner.ExecuteQuery().Stream
                ?? throw new InvalidOperationException("The ADBC query did not return an Arrow stream.");
        }
        catch (Exception error) when (AdbcCancellation.IsRequested(error, cancellationToken))
        {
            throw new OperationCanceledException(error.Message, error, cancellationToken);
        }
        if (cancellationToken.IsCancellationRequested)
        {
            stream.Dispose();
            cancellationToken.ThrowIfCancellationRequested();
        }
        return new CancellableArrowStream(stream, Cancel);
    }

    IReadOnlyList<QueryColumn> IArrowQueryCommand.GetArrowColumns(IDisposable stream)
        => Array.AsReadOnly(((IArrowArrayStream)stream).Schema.FieldsList
            .Select(field => new QueryColumn(field.Name, field.DataType.Name)).ToArray());

    public override object? ExecuteScalar()
    {
        using var reader = ExecuteReader();
        return reader.Read() && reader.FieldCount > 0 ? reader.GetValue(0) : null;
    }

    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
    {
        var reader = inner.ExecuteReader(behavior & ~CommandBehavior.CloseConnection);
        return new AdbcDataReaderWrapper(reader, behavior.HasFlag(CommandBehavior.CloseConnection) ? connection : null, Cancel);
    }

    public override async Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken)
    {
        await using var reader = await ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) && reader.FieldCount > 0 ? reader.GetValue(0) : null;
    }

    public override async Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var registration = AdbcCancellation.Register(cancellationToken, Cancel);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return await inner.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (AdbcCancellation.IsRequested(error, cancellationToken))
        {
            throw new OperationCanceledException(error.Message, error, cancellationToken);
        }
    }

    protected override async Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DbDataReader reader;
        try
        {
            using var registration = AdbcCancellation.Register(cancellationToken, Cancel);
            cancellationToken.ThrowIfCancellationRequested();
            reader = await inner.ExecuteReaderAsync(behavior & ~CommandBehavior.CloseConnection, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (AdbcCancellation.IsRequested(error, cancellationToken))
        {
            throw new OperationCanceledException(error.Message, error, cancellationToken);
        }
        var wrapper = new AdbcDataReaderWrapper(reader, behavior.HasFlag(CommandBehavior.CloseConnection) ? connection : null, Cancel);
        if (cancellationToken.IsCancellationRequested)
        {
            await wrapper.DisposeAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }
        return wrapper;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            inner.Dispose();
        base.Dispose(disposing);
    }
}
