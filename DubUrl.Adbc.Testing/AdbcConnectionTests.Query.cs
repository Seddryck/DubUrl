using Apache.Arrow.Adbc;
using Apache.Arrow.Ipc;
using DubUrl.Querying;
using Moq;
using NUnit.Framework;

namespace DubUrl.Adbc.Testing;

public partial class AdbcConnectionTests
{
    [Test]
    public async Task QueryAsync_EarlyStreamDisposal_ReleasesExecutionOnlyOnce()
    {
        var stream = ReturnTrackedStream();
        await using IAsyncDatabaseUrl url = new DatabaseUrl("adbc+duckdb://");
        await using var result = await url.QueryAsync("SELECT 42");
        Assert.That(result.GetSupport(QueryRepresentation.ArrowStream), Is.EqualTo(QueryRepresentationSupport.Native));
        Assert.That(result.GetSupport(QueryRepresentation.DataReader), Is.EqualTo(QueryRepresentationSupport.Unsupported));
        Assert.Throws<NotSupportedException>(() => result.AsDataReader());

        using (result.AsArrowStream())
        {
            Assert.Throws<InvalidOperationException>(() => result.AsArrowStream());
            Assert.Throws<InvalidOperationException>(() => result.AsDataReader());
            Assert.That(disposed, Is.Empty);
        }
        await result.DisposeAsync();
        Assert.That(disposed, Is.EqualTo(new[] { "stream", "statement", "connection", "database", "driver" }));
        Assert.Throws<ObjectDisposedException>(() => result.AsArrowStream());
        statement.Verify(x => x.ExecuteQuery(), Times.Once);
        stream.Verify(x => x.ReadNextRecordBatchAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public async Task QueryAsync_ReaderPreference_UsesAdaptedRows()
    {
        ReturnRows(42, null);
        await using var url = new DatabaseUrl("adbc+duckdb://");
        await using var result = await url.QueryAsync("SELECT value FROM example", representation: QueryRepresentation.DataReader);
        Assert.That(result.GetSupport(QueryRepresentation.DataReader), Is.EqualTo(QueryRepresentationSupport.Adapted));
        Assert.That(result.Columns, Is.EqualTo(new[] { new QueryColumn("value", "int64") }));
        Assert.That(result.GetSupport(QueryRepresentation.ArrowStream), Is.EqualTo(QueryRepresentationSupport.Unsupported));
        Assert.Throws<NotSupportedException>(() => result.AsArrowStream());
        using var reader = result.AsDataReader();
        Assert.That(reader.Read(), Is.True);
        Assert.That(reader.GetInt64(0), Is.EqualTo(42));
        Assert.That(reader.Read(), Is.True);
        Assert.That(reader.IsDBNull(0), Is.True);
        Assert.Throws<InvalidOperationException>(() => result.AsDataReader());
        statement.Verify(x => x.ExecuteQuery(), Times.Once);
    }

    [Test]
    public void Query_ExecutionFailure_ClosesStatementAndConnection()
    {
        using var url = new DatabaseUrl("adbc+duckdb://");
        statement.Setup(x => x.Dispose()).Callback(() => disposed.Add("statement"));
        statement.Setup(x => x.ExecuteQuery()).Throws(new AdbcException("deadline", AdbcStatusCode.Timeout));

        Assert.Throws<DubUrlCommandTimeoutException>(() => url.Query("SELECT 42"));
        Assert.That(disposed, Is.EqualTo(new[] { "statement", "connection", "database", "driver" }));
    }

    [Test]
    public async Task QueryAsync_CancellationDuringSynchronousExecution_DiscardsStream()
    {
        using var cancel = new CancellationTokenSource();
        var stream = ReturnTrackedStream();
        statement.Setup(x => x.ExecuteQuery()).Callback(cancel.Cancel).Returns(new Apache.Arrow.Adbc.QueryResult(0, stream.Object));
        statement.Setup(x => x.Cancel()).Throws(new AdbcException("Cancellation unavailable", AdbcStatusCode.NotImplemented));
        await using var url = new DatabaseUrl("adbc+duckdb://");

        await Assert.CatchAsync<OperationCanceledException>(async () => await url.QueryAsync("SELECT 42", cancel.Token));
        Assert.That(disposed, Is.EqualTo(new[] { "stream", "statement", "connection", "database", "driver" }));
        statement.Verify(x => x.Cancel(), Times.Once);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ExecuteArrowStreamAsync_ReadFailureOrCancellation_ReleasesExecution(bool canceled)
    {
        using var cancel = new CancellationTokenSource();
        var stream = ReturnTrackedStream();
        var failure = new InvalidOperationException("fetch failed");
        stream.Setup(x => x.ReadNextRecordBatchAsync(cancel.Token)).Returns(() =>
        {
            if (!canceled)
                return ValueTask.FromException<Apache.Arrow.RecordBatch?>(failure);
            cancel.Cancel();
            return ValueTask.FromCanceled<Apache.Arrow.RecordBatch?>(cancel.Token);
        });
        await using var url = new DatabaseUrl("adbc+duckdb://");
        using var result = await url.ExecuteArrowStreamAsync("SELECT 42");
        if (canceled)
            await Assert.CatchAsync<OperationCanceledException>(async () => await result.ReadNextRecordBatchAsync(cancel.Token));
        else
            Assert.That(await Assert.ThrowsAsync<InvalidOperationException>(async () => await result.ReadNextRecordBatchAsync(cancel.Token)), Is.SameAs(failure));
        stream.Verify(x => x.ReadNextRecordBatchAsync(cancel.Token), Times.Once);
        Assert.That(disposed, Is.EqualTo(new[] { "stream", "statement", "connection", "database", "driver" }));
    }

    [Test]
    public async Task ExecuteArrowStreamAsync_DisposalReturnsBorrowedConnectionToSource()
    {
        ReturnTrackedStream();
        await using var source = new ConnectionSourceUrl("adbc+duckdb://")
            .Create(new ConnectionSourceOptions { ReuseMode = ConnectionReuseMode.RetainedExclusive });
        await using (var url = new DatabaseUrl(source))
        {
            using (await url.ExecuteArrowStreamAsync("SELECT 42"))
                Assert.That(disposed, Is.Empty);
            Assert.That(disposed, Is.EqualTo(new[] { "stream", "statement" }));
        }
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using (var lease = await source.AcquireAsync(deadline.Token))
            Assert.That(lease.Connection.State, Is.EqualTo(System.Data.ConnectionState.Open));
        await source.DisposeAsync();
        Assert.That(disposed, Is.EqualTo(new[] { "stream", "statement", "connection", "database", "driver" }));
    }

    private Mock<IArrowArrayStream> ReturnTrackedStream()
    {
        var stream = new Mock<IArrowArrayStream>();
        stream.Setup(x => x.Dispose()).Callback(() => disposed.Add("stream"));
        statement.Setup(x => x.Dispose()).Callback(() => disposed.Add("statement"));
        statement.Setup(x => x.ExecuteQuery()).Returns(new Apache.Arrow.Adbc.QueryResult(0, stream.Object));
        return stream;
    }
}
