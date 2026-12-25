using System.Data;
using System.Data.Common;
using Apache.Arrow;
using Apache.Arrow.Adbc;
using Apache.Arrow.Types;
using Moq;
using NUnit.Framework;

namespace DubUrl.Adbc.Testing;

public partial class AdbcConnectionTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task Parameters_PrepareBeforeBindingAndReuseParameterOnReexecution(bool explicitPrepare)
    {
        var calls = new List<string>();
        statement.Setup(x => x.Prepare()).Callback(() => calls.Add("prepare"));
        statement.Setup(x => x.GetParameterSchema()).Returns(new Apache.Arrow.Schema.Builder()
            .Field(new Field("id", Int32Type.Default, false)).Build());
        statement.Setup(x => x.Bind(It.IsAny<RecordBatch>(), It.IsAny<Apache.Arrow.Schema>()))
            .Callback<RecordBatch, Apache.Arrow.Schema>((batch, _) =>
            {
                using (batch)
                    calls.Add($"bind {((Int32Array)batch.Column(0)).GetValue(0)}");
            });

        using var connection = new ConnectionUrl("adbc+duckdb://").Open();
        using var command = (DbCommand)connection.CreateCommand();
        command.CommandText = "SELECT ?";
        var parameters = command.Parameters;
        if (explicitPrepare)
            command.Prepare();
        else
            AddInteger(command, 1);
        Assert.That(parameters.Count, Is.EqualTo(1));
        var parameter = parameters[0];
        parameter.Value = 1;
        ReturnRows(1);
        Assert.That(command.ExecuteScalar(), Is.EqualTo(1));
        parameter.Value = 2;
        ReturnRows(2);
        await using (var reader = await command.ExecuteReaderAsync())
            Assert.That(await reader.ReadAsync(), Is.True);

        Assert.That(command.Parameters, Is.SameAs(parameters));
        Assert.That(parameters[0], Is.SameAs(parameter));
        Assert.That(calls, Is.EqualTo(new[] { "prepare", "bind 1", "bind 2" }));
        statement.Verify(x => x.GetParameterSchema(), explicitPrepare ? Times.Once() : Times.Never());

        command.CommandText = "SELECT ? + 1";
        ReturnRows(3);
        Assert.That(command.ExecuteScalar(), Is.EqualTo(3));
        Assert.That(calls.TakeLast(2), Is.EqualTo(new[] { "prepare", "bind 2" }));
    }

    [Test]
    public void Parameters_DatabaseUrlPreparesOnlyBoundSql()
    {
        using var database = new DatabaseUrl("adbc+duckdb://");
        ReturnRows(42);
        Assert.That(database.ReadScalar<long>("SELECT 42"), Is.EqualTo(42));
        statement.Verify(x => x.Prepare(), Times.Never);
        ReturnRows(1);
        database.ReadScalar<long>("""SELECT $id; format="parameter"$""", new Dictionary<string, object?> { ["id"] = 1 });
        statement.Verify(x => x.Prepare(), Times.Once);
        statement.Verify(x => x.Bind(It.IsAny<RecordBatch>(), It.IsAny<Apache.Arrow.Schema>()), Times.Once);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Parameters_UpdatesBindWhenPreparationIsUnsupported(bool async)
    {
        statement.Setup(x => x.Prepare()).Throws(new AdbcException("unsupported", AdbcStatusCode.NotImplemented));
        statement.Setup(x => x.ExecuteUpdate()).Returns(new UpdateResult(1));
        using var connection = new ConnectionUrl("adbc+duckdb://").Open();
        using var command = (DbCommand)connection.CreateCommand();
        command.CommandText = "DELETE FROM example WHERE id = ?";
        AddInteger(command, 42);
        Assert.That(async ? await command.ExecuteNonQueryAsync() : command.ExecuteNonQuery(), Is.EqualTo(1));
        statement.Verify(x => x.Prepare(), Times.Once);
        statement.Verify(x => x.Bind(It.IsAny<RecordBatch>(), It.IsAny<Apache.Arrow.Schema>()), Times.Once);
    }

    [Test]
    public void Parameters_PreparationFailureDoesNotBindOrExecute()
    {
        var failure = new AdbcException("invalid SQL", AdbcStatusCode.InvalidArgument);
        statement.Setup(x => x.Prepare()).Throws(failure);
        using var connection = new ConnectionUrl("adbc+duckdb://").Open();
        using var command = (DbCommand)connection.CreateCommand();
        command.CommandText = "SELECT ?";
        AddInteger(command, 42);
        Assert.That(Assert.Throws<AdbcException>(() => command.ExecuteScalar()), Is.SameAs(failure));
        statement.Verify(x => x.Bind(It.IsAny<RecordBatch>(), It.IsAny<Apache.Arrow.Schema>()), Times.Never);
        statement.Verify(x => x.ExecuteQuery(), Times.Never);
    }

    private static void AddInteger(DbCommand command, int value)
    {
        var parameter = command.CreateParameter();
        parameter.DbType = DbType.Int32;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
