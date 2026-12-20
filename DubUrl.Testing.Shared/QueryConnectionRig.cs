using DubUrl.Querying;
using DubUrl.Querying.Reading;
using Moq;
using Moq.Protected;
using System.Data;
using System.Data.Common;

namespace DubUrl.Testing;

internal sealed class QueryConnectionRig : IDisposable
{
    public readonly Mock<DbConnection> Connection = new();
    public readonly List<Mock<DbCommand>> Commands = [];
    public readonly List<Mock<DbDataReader>> Readers = [];
    public readonly Mock<CommandProvisionerFactory> Provisioners = new();
    public readonly ConnectionSource Source;
    public bool FailCreate, FailProvision, FailExecute, FailRead, FailMap;
    public Exception? OpenError, ExecuteError, ReadError;
    public int Rows = 2;
    public int Opens;

    public QueryConnectionRig(ConnectionReuseMode mode = ConnectionReuseMode.RetainedExclusive)
    {
        var state = ConnectionState.Closed;
        Connection.SetupGet(c => c.State).Returns(() => state);
        void Open()
        {
            if (OpenError is not null) throw OpenError;
            state = ConnectionState.Open;
            Opens++;
        }
        Connection.Setup(c => c.Open()).Callback(Open);
        Connection.Setup(c => c.OpenAsync(It.IsAny<CancellationToken>())).Callback(Open).Returns(Task.CompletedTask);
        Connection.Setup(c => c.DisposeAsync()).Returns(ValueTask.CompletedTask);
        Connection.Protected().Setup<DbCommand>("CreateDbCommand").Returns(() =>
        {
            if (FailCreate) throw new InvalidOperationException("Create failed.");
            var command = new Mock<DbCommand>();
            command.SetupGet(c => c.CommandText).Returns("SELECT 42");
            object Scalar()
            {
                if (ExecuteError is not null) throw ExecuteError;
                return FailExecute ? throw new InvalidOperationException() : 42;
            }
            command.Setup(c => c.ExecuteScalar()).Returns(Scalar);
            command.Setup(c => c.ExecuteNonQuery()).Returns(() => (int)Scalar());
            command.Setup(c => c.ExecuteScalarAsync(It.IsAny<CancellationToken>())).Returns(() =>
                Task.FromResult<object?>(Scalar()));
            command.Setup(c => c.DisposeAsync()).Returns(ValueTask.CompletedTask);
            command.Protected().Setup<DbDataReader>("ExecuteDbDataReader", ItExpr.IsAny<CommandBehavior>()).Returns(CreateReader);
            command.Protected().Setup<Task<DbDataReader>>("ExecuteDbDataReaderAsync", ItExpr.IsAny<CommandBehavior>(), ItExpr.IsAny<CancellationToken>())
                .Returns(() => Task.FromResult(CreateReader()));
            Commands.Add(command);
            return command.Object;
        });
        Provisioners.Setup(p => p.Instantiate(It.IsAny<ICommandProvider>(), It.IsAny<ConnectionUrl>()))
            .Returns(() => FailProvision ? throw new InvalidOperationException("Provision failed.") : []);
        Source = ConnectionSourceFixture.CreateUrl(() => Connection.Object).Create(new() { ReuseMode = mode });
    }

    private DbDataReader CreateReader()
    {
        if (ExecuteError is not null) throw ExecuteError;
        if (FailExecute) throw new InvalidOperationException("Execute failed.");
        var reader = new Mock<DbDataReader>();
        int reads = 0;
        bool Read()
        {
            if (ReadError is not null) throw ReadError;
            return FailRead ? throw new InvalidOperationException("Read failed.") : reads++ < Rows;
        }
        reader.Setup(r => r.Read()).Returns(Read);
        reader.Setup(r => r.ReadAsync(It.IsAny<CancellationToken>())).Returns(() => Task.FromResult(Read()));
        reader.Setup(r => r.NextResult()).Returns(Read);
        reader.Setup(r => r.NextResultAsync(It.IsAny<CancellationToken>())).Returns(() => Task.FromResult(Read()));
        reader.SetupGet(r => r.FieldCount).Returns(1);
        reader.Setup(r => r.GetName(0)).Returns("Value");
        reader.Setup(r => r.GetValue(0)).Returns(() => FailMap ? throw new InvalidOperationException("Map failed.") : 42);
        reader.Setup(r => r.GetFieldType(0)).Returns(typeof(int));
        reader.Setup(r => r["Value"]).Returns(42);
        reader.Setup(r => r.DisposeAsync()).Returns(ValueTask.CompletedTask);
        Readers.Add(reader);
        return reader.Object;
    }

    public DatabaseUrl Database() => new(Source, Provisioners.Object, NullQueryLogger.Instance);
    public void Dispose() => Source.Dispose();
}
