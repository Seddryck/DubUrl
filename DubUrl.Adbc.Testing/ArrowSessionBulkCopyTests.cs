using Apache.Arrow;
using Apache.Arrow.Adbc;
using Apache.Arrow.Ipc;
using DubUrl.Mapping;
using DubUrl.Querying.Dialects;
using DubUrl.Querying.Parametrizing;
using Moq;
using NUnit.Framework;

namespace DubUrl.Adbc.Testing;

public sealed class ArrowSessionBulkCopyTests
{
    private static readonly ArrowBulkCopySupport AllOperations = new(
        ArrowBulkCopyMode.Append | ArrowBulkCopyMode.Create | ArrowBulkCopyMode.Replace | ArrowBulkCopyMode.CreateOrAppend,
        true, true, true, true, true);
    private static readonly ArrowBulkCopyDestination Destination = new("orders", "sales", "warehouse");

    [Test]
    public void SessionDiscoversCapabilitiesFromTheSelectedProviderRegistration()
    {
        var first = new Connector();
        var second = new Connector();
        var firstCapability = new ExampleCapability("first");
        var secondCapability = new ExampleCapability("second");
        var arrowProvider = Mock.Of<IArrowBulkCopyProvider>();
        var registry = new ProviderCatalogBuilder();
        registry.AddProvider(first.Registration("adbc+test", arrowProvider).WithCapabilities(firstCapability));
        registry.AddProvider(second.Registration("adbc+test+second", arrowProvider).WithCapabilities(secondCapability));

        using var session = new AdbcConnectionUrl("test+adbc+second://host", registry.Build()).Open();
        IProviderCapabilitySource capabilities = session;
        Assert.That(capabilities.TryGetCapability<ExampleCapability>(out var capability), Is.True);
        Assert.That(capability, Is.SameAs(secondCapability));
        Assert.That(capabilities.TryGetCapability<ArrowBulkCopyCapability>(out var arrow), Is.True);
        Assert.That(arrow, Is.SameAs(session.ArrowBulkCopyCapability));
        Assert.That(capabilities.TryGetCapability<object>(out var unsupported), Is.False);
        Assert.That(unsupported, Is.Null);
        Assert.That(session.Connection, Is.SameAs(second.Connection.Object));
        first.Driver.Verify(x => x.Open(It.IsAny<IReadOnlyDictionary<string, string>>()), Times.Never);
        second.Driver.Verify(x => x.Open(It.IsAny<IReadOnlyDictionary<string, string>>()), Times.Once);

        session.Dispose();
        Assert.Throws<ObjectDisposedException>(() => capabilities.TryGetCapability<ExampleCapability>(out _));
    }

    [Test]
    public void FactorySessionWithoutRegistrationHasNoGenericCapabilities()
    {
        var connector = new Connector();
        var factory = new AdbcProviderFactory(() => connector.Driver.Object);
        using var session = factory.OpenSession(new Dictionary<string, string>());
        Assert.That(session.TryGetCapability<ExampleCapability>(out var capability), Is.False);
        Assert.That(capability, Is.Null);
        Assert.That(session.TryGetCapability<ArrowBulkCopyCapability>(out _), Is.False);
    }

    private sealed record ExampleCapability(string Name);

    [TestCase(ArrowBulkCopyMode.Append)]
    [TestCase(ArrowBulkCopyMode.Create)]
    [TestCase(ArrowBulkCopyMode.Replace)]
    [TestCase(ArrowBulkCopyMode.CreateOrAppend)]
    public async Task SessionDispatchUsesSelectedDriverAndLeavesSessionOpen(ArrowBulkCopyMode mode)
    {
        var first = new Connector();
        var second = new Connector();
        var firstProvider = new Mock<IArrowSessionBulkCopyProvider>(MockBehavior.Strict);
        var secondProvider = new Mock<IArrowSessionBulkCopyProvider>(MockBehavior.Strict);
        secondProvider.SetupGet(x => x.Support).Returns(AllOperations);
        var registry = new ProviderCatalogBuilder();
        registry.AddProvider(first.Registration("adbc+test", firstProvider.Object));
        registry.AddProvider(second.Registration("adbc+test+second", secondProvider.Object));
        var stream = new Mock<IArrowArrayStream>(MockBehavior.Strict);
        using var session = new AdbcConnectionUrl("test+adbc+second://host", registry.Build()).Open();

        var options = new ArrowBulkCopyOptions(mode, new Dictionary<string, string> { ["value"] = "amount" });
        secondProvider.Setup(x => x.WriteAsync(session, Destination, stream.Object, options, default))
            .Returns(Task.CompletedTask);
        Assert.That(session.ArrowBulkCopyCapability!.Support.SupportsMode(mode), Is.True);

        await session.BulkCopyArrowAsync(stream.Object, Destination, options);
        secondProvider.Verify(x => x.WriteAsync(session, Destination, stream.Object, options, default), Times.Once);
        firstProvider.VerifyNoOtherCalls();
        first.Driver.Verify(x => x.Open(It.IsAny<IReadOnlyDictionary<string, string>>()), Times.Never);
        second.Driver.Verify(x => x.Open(It.IsAny<IReadOnlyDictionary<string, string>>()), Times.Once);
        second.Connection.Verify(x => x.Dispose(), Times.Never);
        Assert.That(session.Connection, Is.SameAs(second.Connection.Object));
        stream.VerifyNoOtherCalls();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task UrlDispatchOwnsOpenedSessionAndSupportsLegacyOverload(bool useLegacyOverload)
    {
        var connector = new Connector();
        var provider = new Mock<IArrowSessionBulkCopyProvider>(MockBehavior.Strict);
        provider.SetupGet(x => x.Support).Returns(AllOperations);
        var url = connector.Url(provider.Object);
        var stream = new Mock<IArrowArrayStream>(MockBehavior.Strict);
        var destination = new ArrowBulkCopyDestination("orders");
        var options = new ArrowBulkCopyOptions();
        AdbcSession? opened = null;
        provider.Setup(x => x.WriteAsync(It.IsAny<AdbcSession>(), destination, stream.Object, options, default))
            .Callback<AdbcSession, ArrowBulkCopyDestination, IArrowArrayStream, ArrowBulkCopyOptions, CancellationToken>(
                (session, _, _, _, _) =>
                {
                    Assert.That(session.Connection, Is.SameAs(connector.Connection.Object));
                    connector.Connection.Verify(x => x.Dispose(), Times.Never);
                    opened = session;
                }).Returns(Task.CompletedTask);

        if (useLegacyOverload)
            await url.BulkCopyArrowAsync("orders", stream.Object);
        else
            await url.BulkCopyArrowAsync(stream.Object, destination);

        Assert.That(opened, Is.Not.Null);
        Assert.Throws<ObjectDisposedException>(() => _ = opened!.Connection);
        connector.VerifyDisposed();
        stream.VerifyNoOtherCalls();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task UrlDispatchDisposesOwnedSessionAfterFailureOrCancellation(bool cancel)
    {
        var connector = new Connector();
        var provider = new Mock<IArrowSessionBulkCopyProvider>();
        provider.SetupGet(x => x.Support).Returns(AllOperations);
        var url = connector.Url(provider.Object);
        var stream = new Mock<IArrowArrayStream>(MockBehavior.Strict);
        using var cts = new CancellationTokenSource();
        var options = new ArrowBulkCopyOptions();
        var failure = new InvalidOperationException("destination failed");
        provider.Setup(x => x.WriteAsync(It.IsAny<AdbcSession>(), Destination, stream.Object, options, cts.Token))
            .Returns(() =>
            {
                if (cancel)
                {
                    cts.Cancel();
                    return Task.FromCanceled(cts.Token);
                }
                return Task.FromException(failure);
            });

        if (cancel)
            await Assert.CatchAsync<OperationCanceledException>(() => url.BulkCopyArrowAsync(stream.Object, Destination, options, cts.Token));
        else
            Assert.That(await Assert.ThrowsAsync<InvalidOperationException>(() =>
                url.BulkCopyArrowAsync(stream.Object, Destination, options, cts.Token)), Is.SameAs(failure));

        connector.VerifyDisposed();
        stream.VerifyNoOtherCalls();
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task SessionBoundProviderRejectsUrlBeforeOpening(bool useLegacyOverload)
    {
        var connector = new Connector();
        var provider = new Mock<IArrowSessionBulkCopyProvider>(MockBehavior.Strict);
        provider.SetupGet(x => x.Support).Returns(AllOperations with { SupportsUrl = false });
        var url = connector.Url(provider.Object);
        var stream = new Mock<IArrowArrayStream>(MockBehavior.Strict);
        if (useLegacyOverload)
            await Assert.ThrowsAsync<NotSupportedException>(() => url.BulkCopyArrowAsync("orders", stream.Object));
        else
            await Assert.ThrowsAsync<NotSupportedException>(() => url.BulkCopyArrowAsync(stream.Object, Destination));

        connector.Driver.Verify(x => x.Open(It.IsAny<IReadOnlyDictionary<string, string>>()), Times.Never);
        provider.Verify(x => x.WriteAsync(It.IsAny<AdbcSession>(), It.IsAny<ArrowBulkCopyDestination>(),
            It.IsAny<IArrowArrayStream>(), It.IsAny<ArrowBulkCopyOptions>(), It.IsAny<CancellationToken>()), Times.Never);
        stream.VerifyNoOtherCalls();
    }

    [Test]
    public async Task RejectsUnsupportedOptionsWithoutReadingSource()
    {
        var connector = new Connector();
        var provider = new Mock<IArrowSessionBulkCopyProvider>(MockBehavior.Strict);
        provider.SetupGet(x => x.Support).Returns(new ArrowBulkCopySupport(ArrowBulkCopyMode.Append, true, true, false, false, false));
        using var session = connector.Open(provider.Object);
        var stream = new Mock<IArrowArrayStream>(MockBehavior.Strict);
        var table = new ArrowBulkCopyDestination("orders");

        await Assert.ThrowsAsync<NotSupportedException>(() => session.BulkCopyArrowAsync(stream.Object, table,
            new(ArrowBulkCopyMode.Replace)));
        await Assert.ThrowsAsync<NotSupportedException>(() => session.BulkCopyArrowAsync(stream.Object, table with { SchemaName = "sales" }));
        await Assert.ThrowsAsync<NotSupportedException>(() => session.BulkCopyArrowAsync(stream.Object, table with { CatalogName = "warehouse" }));
        await Assert.ThrowsAsync<NotSupportedException>(() => session.BulkCopyArrowAsync(stream.Object, table,
            new(ColumnMapping: new Dictionary<string, string> { ["value"] = "amount" })));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.BulkCopyArrowAsync(stream.Object, table,
            new(ArrowBulkCopyMode.Append | ArrowBulkCopyMode.Replace)));
        await Assert.ThrowsAsync<ArgumentException>(() => session.BulkCopyArrowAsync(stream.Object, new(" ")));
        await Assert.ThrowsAsync<ArgumentException>(() => session.BulkCopyArrowAsync(stream.Object, table with { SchemaName = "" }));
        await Assert.ThrowsAsync<ArgumentException>(() => session.BulkCopyArrowAsync(stream.Object, table,
            new(ColumnMapping: new Dictionary<string, string> { ["first"] = "value", ["second"] = "value" })));
        await Assert.CatchAsync<OperationCanceledException>(() => session.BulkCopyArrowAsync(stream.Object, table,
            cancellationToken: new CancellationToken(true)));

        stream.VerifyNoOtherCalls();
        connector.Connection.Verify(x => x.Dispose(), Times.Never);
    }

    [Test]
    public async Task LegacyProviderSupportsExplicitAppendButRejectsOpenSession()
    {
        var connector = new Connector();
        var legacy = new Mock<IArrowBulkCopyProvider>(MockBehavior.Strict);
        var stream = new Mock<IArrowArrayStream>(MockBehavior.Strict);
        var url = connector.Url(legacy.Object);
        var destination = new ArrowBulkCopyDestination("orders", "sales");
        legacy.Setup(x => x.WriteAsync(url, "orders", "sales", stream.Object, null, default)).Returns(Task.CompletedTask);
        await url.BulkCopyArrowAsync(stream.Object, destination);
        await Assert.ThrowsAsync<NotSupportedException>(() => url.BulkCopyArrowAsync(stream.Object, destination,
            new(ArrowBulkCopyMode.Create)));

        using var session = connector.Open(legacy.Object);
        Assert.That(session.ArrowBulkCopyCapability!.Support.SupportsOpenSession, Is.False);
        await Assert.ThrowsAsync<NotSupportedException>(() => session.BulkCopyArrowAsync(stream.Object, destination));
        stream.VerifyNoOtherCalls();
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    public async Task BorrowedSessionRemainsUsableAfterSuccessFailureOrCancellation(bool cancel, bool fail)
    {
        var connector = new Connector();
        var provider = new Mock<IArrowSessionBulkCopyProvider>();
        provider.SetupGet(x => x.Support).Returns(AllOperations);
        using var session = connector.Open(provider.Object);
        using var cts = new CancellationTokenSource();
        var stream = new Mock<IArrowArrayStream>(MockBehavior.Strict);
        var failure = new InvalidOperationException("source failed");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = new ArrowBulkCopyOptions();
        stream.Setup(x => x.ReadNextRecordBatchAsync(cts.Token)).Returns(async () =>
        {
            entered.SetResult();
            await release.Task;
            cts.Token.ThrowIfCancellationRequested();
            if (fail) throw failure;
            return (RecordBatch?)null;
        });
        provider.Setup(x => x.WriteAsync(session, Destination, stream.Object, options, cts.Token))
            .Returns(async () =>
            {
                using var statement = session.Connection.CreateStatement();
                while (await stream.Object.ReadNextRecordBatchAsync(cts.Token) is { } batch)
                    batch.Dispose();
            });
        var operation = session.BulkCopyArrowAsync(stream.Object, Destination, options, cts.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(operation.IsCompleted, Is.False);
        if (cancel) cts.Cancel();
        release.SetResult();

        if (cancel)
            await Assert.CatchAsync<OperationCanceledException>(async () => await operation);
        else if (fail)
            Assert.That(await Assert.ThrowsAsync<InvalidOperationException>(async () => await operation), Is.SameAs(failure));
        else
            await operation;

        connector.Statement.Verify(x => x.Dispose(), Times.Once);
        connector.Connection.Verify(x => x.Dispose(), Times.Never);
        stream.Verify(x => x.ReadNextRecordBatchAsync(cts.Token), Times.Once);
        stream.VerifyNoOtherCalls();
        using var subsequent = session.Connection.CreateStatement();
        Assert.That(subsequent, Is.SameAs(connector.Statement.Object));
    }

    [Test]
    public async Task DisposedSessionRejectsFurtherIngestion()
    {
        var connector = new Connector();
        var provider = new Mock<IArrowSessionBulkCopyProvider>(MockBehavior.Strict);
        var session = connector.Open(provider.Object);
        session.Dispose();
        var stream = new Mock<IArrowArrayStream>(MockBehavior.Strict);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => session.BulkCopyArrowAsync(stream.Object, Destination));
        stream.VerifyNoOtherCalls();
    }

    private sealed class Connector
    {
        public Mock<AdbcDriver> Driver { get; } = new();
        public Mock<AdbcConnection> Connection { get; } = new();
        public Mock<AdbcStatement> Statement { get; } = new();
        public Mock<AdbcDatabase> Database { get; } = new();

        public Connector()
        {
            Driver.Setup(x => x.Open(It.IsAny<IReadOnlyDictionary<string, string>>())).Returns(Database.Object);
            Database.Setup(x => x.Connect(It.IsAny<IReadOnlyDictionary<string, string>>())).Returns(Connection.Object);
            Connection.Setup(x => x.CreateStatement()).Returns(Statement.Object);
        }

        public ProviderRegistration Registration(string alias, IArrowBulkCopyProvider provider)
        {
            var mapper = new Mock<IMapper>();
            mapper.Setup(x => x.GetConnectionString()).Returns("host=host");
            return new ProviderRegistration(alias, [alias], alias, () => new AdbcProviderFactory(() => Driver.Object),
                Mock.Of<IDialect>(), Mock.Of<IParametrizer>, _ => mapper.Object)
                .WithCapabilities(new ArrowBulkCopyCapability(provider));
        }

        private ISchemeRegistry Registry(IArrowBulkCopyProvider provider)
        {
            var registry = new ProviderCatalogBuilder();
            registry.AddProvider(Registration("adbc+test", provider));
            return registry.Build();
        }

        public ConnectionUrl Url(IArrowBulkCopyProvider provider) => new("adbc+test://host", Registry(provider));
        public AdbcSession Open(IArrowBulkCopyProvider provider) => new AdbcConnectionUrl("adbc+test://host", Registry(provider)).Open();

        public void VerifyDisposed()
        {
            Connection.Verify(x => x.Dispose(), Times.Once);
            Database.Verify(x => x.Dispose(), Times.Once);
            Driver.Verify(x => x.Dispose(), Times.Once);
        }
    }
}
