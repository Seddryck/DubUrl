using Apache.Arrow;
using Apache.Arrow.Adbc;
using Apache.Arrow.Ipc;
using Apache.Arrow.Types;
using DubUrl.Querying;
using Moq;
using NUnit.Framework;
using System.Data.Common;

namespace DubUrl.Adbc.Testing;

public partial class AdbcConnectionTests
{
    [Test]
    public void Cancel_ForwardsToNativeStatement()
    {
        using var connection = new ConnectionUrl("adbc+duckdb://").Open();
        using var command = connection.CreateCommand();
        command.Cancel();
        statement.Verify(x => x.Cancel(), Times.Once);
    }

    [Test]
    public void Cancel_PreservesDriverFailure()
    {
        var error = new AdbcException("Cancellation unavailable", AdbcStatusCode.NotImplemented);
        statement.Setup(x => x.Cancel()).Throws(error);
        using var connection = new ConnectionUrl("adbc+duckdb://").Open();
        using var command = connection.CreateCommand();
        Assert.That(Assert.Throws<AdbcException>(command.Cancel), Is.SameAs(error));
    }

    [TestCase(QueryRepresentation.ArrowStream)]
    [TestCase(QueryRepresentation.DataReader)]
    public async Task QueryAsync_NativeCancellationDuringExecutionReleasesResources(QueryRepresentation representation)
    {
        using var cancellation = new CancellationTokenSource();
        var error = new AdbcException("query canceled", AdbcStatusCode.Cancelled);
        statement.Setup(x => x.Dispose()).Callback(() => disposed.Add("statement"));
        statement.Setup(x => x.ExecuteQuery()).Callback(cancellation.Cancel).Throws(error);
        await using var url = new DatabaseUrl("adbc+duckdb://");

        var canceled = await Assert.CatchAsync<OperationCanceledException>(async () =>
            await url.QueryAsync("SELECT 42", cancellation.Token, representation));
        Assert.That(canceled!.CancellationToken, Is.EqualTo(cancellation.Token));
        Assert.That(canceled.InnerException, Is.SameAs(error));
        statement.Verify(x => x.Cancel(), Times.Once);
        Assert.That(disposed, Is.EqualTo(new[] { "statement", "connection", "database", "driver" }));
    }

    [Test]
    public async Task ExecuteNonQueryAsync_NativeCancellationForwardsToStatement()
    {
        using var cancellation = new CancellationTokenSource();
        var error = new AdbcException("update canceled", AdbcStatusCode.Cancelled);
        statement.Setup(x => x.ExecuteUpdate()).Callback(cancellation.Cancel).Throws(error);
        using var connection = new ConnectionUrl("adbc+duckdb://").Open();
        using var command = (DbCommand)connection.CreateCommand();
        var canceled = await Assert.CatchAsync<OperationCanceledException>(async () =>
            await command.ExecuteNonQueryAsync(cancellation.Token));
        Assert.That(canceled!.CancellationToken, Is.EqualTo(cancellation.Token));
        Assert.That(canceled.InnerException, Is.SameAs(error));
        statement.Verify(x => x.Cancel(), Times.Once);
    }

    [TestCase(QueryRepresentation.ArrowStream)]
    [TestCase(QueryRepresentation.DataReader)]
    public async Task ReadAsync_UntypedNativeStreamCancellationReleasesResources(QueryRepresentation representation)
    {
        using var cancellation = new CancellationTokenSource();
        var error = new Exception("query cancelled");
        var stream = ReturnTrackedStream();
        stream.SetupGet(x => x.Schema).Returns(new Apache.Arrow.Schema.Builder().Field(new Field("value", Int64Type.Default, true)).Build());
        stream.Setup(x => x.ReadNextRecordBatchAsync(It.IsAny<CancellationToken>())).Returns(() =>
        {
            cancellation.Cancel();
            return ValueTask.FromException<RecordBatch?>(error);
        });

        await using var url = new DatabaseUrl("adbc+duckdb://");
        await using (var result = await url.QueryAsync("SELECT 42", representation: representation))
        {
            if (representation == QueryRepresentation.ArrowStream)
            {
                using var arrow = result.AsArrowStream();
                var canceled = await Assert.CatchAsync<OperationCanceledException>(async () => await arrow.ReadNextRecordBatchAsync(cancellation.Token));
                Assert.That(canceled!.InnerException, Is.SameAs(error));
            }
            else
            {
                using var reader = (DbDataReader)result.AsDataReader();
                var canceled = await Assert.CatchAsync<OperationCanceledException>(async () => await reader.ReadAsync(cancellation.Token));
                Assert.That(canceled!.InnerException, Is.SameAs(error));
            }
        }
        statement.Verify(x => x.Cancel(), Times.Once);
        Assert.That(disposed, Is.EqualTo(new[] { "stream", "statement", "connection", "database", "driver" }));
    }

    [Test]
    public async Task ReaderMetadata_UsesArrowTypeWithoutFetchingRows()
    {
        var stream = ReturnTrackedStream();
        stream.SetupGet(x => x.Schema).Returns(new Apache.Arrow.Schema.Builder()
            .Field(new Field("value", Int64Type.Default, true)).Build());
        await using var url = new DatabaseUrl("adbc+duckdb://");
        await using var result = await url.QueryAsync("SELECT value", representation: QueryRepresentation.DataReader);
        Assert.That(result.Columns, Is.EqualTo(new[] { new QueryColumn("value", "int64") }));
        using var reader = (DbDataReader)result.AsDataReader();
        Assert.That(reader.GetDataTypeName(0), Is.EqualTo("int64"));
        Assert.That(reader.GetSchemaTable()!.Rows[0]["DataTypeName"], Is.EqualTo("int64"));
        Assert.That(reader.GetColumnSchema()[0].DataTypeName, Is.EqualTo("int64"));
        stream.Verify(x => x.ReadNextRecordBatchAsync(It.IsAny<CancellationToken>()), Times.Never);
    }
}
