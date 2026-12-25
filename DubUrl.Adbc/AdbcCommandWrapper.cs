using Apache.Arrow.Adbc;
using Apache.Arrow.Ipc;
using DubUrl.Querying;
using ClientCommand = Apache.Arrow.Adbc.Client.AdbcCommand;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;

namespace DubUrl.Adbc;

internal sealed class AdbcCommandWrapper(DbConnection connection, ClientCommand inner) : DbCommand, IArrowQueryCommand
{
    private bool readyToBind;
    private DbParameterCollection? parameters;

    [AllowNull]
    public override string CommandText
    {
        get => inner.CommandText;
        set
        {
            inner.CommandText = value ?? string.Empty;
            readyToBind = false;
        }
    }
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
    protected override DbParameterCollection DbParameterCollection => parameters ??= inner.Parameters;
    protected override DbTransaction? DbTransaction { get => inner.Transaction; set => inner.Transaction = value; }
    public override void Cancel() => inner.AdbcStatement.Cancel();
    public override void Prepare()
    {
        readyToBind = false;
        inner.Prepare();
        readyToBind = true;
    }

    private void PrepareForBinding()
    {
        if (readyToBind || parameters is not { Count: > 0 } || string.IsNullOrEmpty(CommandText))
            return;

        // The Apache command's Prepare replaces caller-supplied parameters with
        // schema-derived ones. Only prepare the native statement for implicit binding.
        try { inner.AdbcStatement.Prepare(); }
        catch (Exception error) when (error is NotSupportedException or NotImplementedException
            or AdbcException { Status: AdbcStatusCode.NotImplemented })
        {
            // Some drivers support direct binding only.
        }
        readyToBind = true;
    }

    protected override DbParameter CreateDbParameter() => inner.CreateParameter();
    public override int ExecuteNonQuery()
    {
        PrepareForBinding();
        return inner.ExecuteNonQuery();
    }

    IDisposable IArrowQueryCommand.ExecuteArrow(CancellationToken cancellationToken) => ExecuteStream(cancellationToken);

    private IArrowArrayStream ExecuteStream(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IArrowArrayStream stream;
        try
        {
            using var registration = AdbcCancellation.Register(cancellationToken, Cancel);
            cancellationToken.ThrowIfCancellationRequested();
            PrepareForBinding();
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
        => CreateReader(behavior, CancellationToken.None);

    private DbDataReader CreateReader(CommandBehavior behavior, CancellationToken cancellationToken)
    {
        // One Arrow stream already provides a single, forward-only result.
        const CommandBehavior supported = CommandBehavior.SequentialAccess | CommandBehavior.SingleResult
            | CommandBehavior.SingleRow | CommandBehavior.SchemaOnly | CommandBehavior.CloseConnection;
        if ((behavior & ~supported) != 0)
            throw new InvalidOperationException($"{behavior} is not supported with this provider");
        var stream = ExecuteStream(cancellationToken);
        try
        {
            return new AdbcDataReaderWrapper(stream, connection, behavior, inner.DecimalBehavior, inner.StructBehavior);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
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
            PrepareForBinding();
            cancellationToken.ThrowIfCancellationRequested();
            return await inner.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (AdbcCancellation.IsRequested(error, cancellationToken))
        {
            throw new OperationCanceledException(error.Message, error, cancellationToken);
        }
    }

    protected override Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<DbDataReader>(cancellationToken);
        try { return Task.FromResult(CreateReader(behavior, cancellationToken)); }
        catch (Exception error) { return Task.FromException<DbDataReader>(error); }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            inner.Dispose();
        base.Dispose(disposing);
    }
}
