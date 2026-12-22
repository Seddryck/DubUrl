using System.Data;
using System.Data.Common;
using Apache.Arrow;
using Apache.Arrow.Ipc;
using DubUrl.BulkCopy;
using DubUrl.Mapping;
using DubUrl.Querying.Dialects;
using DubUrl.Querying.Parametrizing;
using Moq;
using NUnit.Framework;

namespace DubUrl.Adbc.Testing;

public sealed class ArrowBulkCopyTests
{
    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task DiscoversCapabilitiesIndependently(bool arrow, bool rows)
    {
        var provider = new Mock<IArrowBulkCopyProvider>();
        var rowProvider = new Mock<IBulkCopyProvider>();
        var engine = new Mock<IBulkCopyEngine>();
        rowProvider.Setup(x => x.Create(It.IsAny<ConnectionUrl>(), It.IsAny<IBulkCopyDependencyResolver>()))
            .Returns(engine.Object);
        var url = CreateConnection(arrow ? provider.Object : null, rows ? rowProvider.Object : null);
        var stream = new Mock<IArrowArrayStream>(MockBehavior.Strict);

        Assert.That(url.TryGetCapability<ArrowBulkCopyCapability>(out var capability), Is.EqualTo(arrow));
        Assert.That(url.TryGetCapability<BulkCopyCapability>(out _), Is.EqualTo(rows));
        if (arrow)
        {
            Assert.That(capability!.Provider, Is.SameAs(provider.Object));
            await url.BulkCopyArrowAsync("orders", stream.Object);
            provider.Verify(x => x.WriteAsync(url, "orders", null, stream.Object, null, default), Times.Once);
        }
        else
            await Assert.ThrowsAsync<NotSupportedException>(() => url.BulkCopyArrowAsync("orders", stream.Object));

        using var reader = Mock.Of<IDataReader>();
        if (rows)
        {
            url.BulkCopy("orders", reader);
            engine.Verify(x => x.Write("orders", reader), Times.Once);
            engine.Verify(x => x.Dispose(), Times.Once);
        }
        else
            Assert.Throws<NotSupportedException>(() => url.BulkCopy("orders", reader));

        stream.VerifyNoOtherCalls();
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    public async Task LeavesSourceOpenAndAwaitsProviderCleanup(bool cancel, bool fail)
    {
        using var cancellation = new CancellationTokenSource();
        var stream = new Mock<IArrowArrayStream>();
        var failure = new InvalidOperationException("Read failed");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var connection = new Mock<IDisposable>();
        var mapping = new Dictionary<string, string> { ["value"] = "amount" };
        var provider = new TestProvider(connection.Object, mapping);
        var url = CreateConnection(provider);
        stream.Setup(x => x.ReadNextRecordBatchAsync(cancellation.Token)).Returns(async () =>
        {
            entered.SetResult();
            await release.Task;
            cancellation.Token.ThrowIfCancellationRequested();
            if (fail) throw failure;
            return (RecordBatch?)null;
        });

        var write = url.BulkCopyArrowAsync("orders", stream.Object, "sales", mapping, cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(write.IsCompleted, Is.False);
        connection.Verify(x => x.Dispose(), Times.Never);
        if (cancel) cancellation.Cancel();
        release.SetResult();

        if (cancel)
            await Assert.CatchAsync<OperationCanceledException>(async () => await write);
        else if (fail)
            Assert.That(await Assert.ThrowsAsync<InvalidOperationException>(async () => await write), Is.SameAs(failure));
        else
            await write;

        connection.Verify(x => x.Dispose(), Times.Once);
        stream.Verify(x => x.ReadNextRecordBatchAsync(cancellation.Token), Times.Once);
        stream.Verify(x => x.Dispose(), Times.Never);
    }

    [Test]
    public async Task PreCanceledOperationDoesNotInvokeProvider()
    {
        var provider = new Mock<IArrowBulkCopyProvider>(MockBehavior.Strict);
        var stream = new Mock<IArrowArrayStream>(MockBehavior.Strict);
        var url = CreateConnection(provider.Object);
        await Assert.CatchAsync<OperationCanceledException>(() =>
            url.BulkCopyArrowAsync("orders", stream.Object, cancellationToken: new CancellationToken(true)));
        provider.VerifyNoOtherCalls();
        stream.VerifyNoOtherCalls();
    }

    private static ConnectionUrl CreateConnection(IArrowBulkCopyProvider? arrow = null, IBulkCopyProvider? rows = null)
    {
        var factory = new Mock<DbProviderFactory>();
        factory.Setup(x => x.CreateConnectionStringBuilder()).Returns(new DbConnectionStringBuilder());
        var registration = new ProviderRegistration("Test", ["test"], "Test", () => factory.Object,
            Mock.Of<IDialect>(), Mock.Of<IParametrizer>, _ => Mock.Of<IMapper>());
        if (rows is not null)
            registration.WithCapabilities(new BulkCopyCapability(rows));
        if (arrow is not null)
            registration.WithCapabilities(new ArrowBulkCopyCapability(arrow));
        var catalog = new ProviderCatalogBuilder();
        catalog.AddProvider(registration);
        return new ConnectionUrl("test://host", catalog.Build());
    }

    private sealed class TestProvider(IDisposable connection, IReadOnlyDictionary<string, string> mapping)
        : IArrowBulkCopyProvider
    {
        public async Task WriteAsync(ConnectionUrl connectionUrl, string tableName, string? schemaName,
            IArrowArrayStream source, IReadOnlyDictionary<string, string>? columnMapping,
            CancellationToken cancellationToken)
        {
            using (connection)
            {
                Assert.That(tableName, Is.EqualTo("orders"));
                Assert.That(schemaName, Is.EqualTo("sales"));
                Assert.That(columnMapping, Is.SameAs(mapping));
                while (await source.ReadNextRecordBatchAsync(cancellationToken) is { } batch)
                    batch.Dispose();
            }
        }
    }
}
