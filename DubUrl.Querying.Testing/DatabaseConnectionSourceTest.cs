using DubUrl.Testing;
using DubUrl.Querying;
using DubUrl.Querying.Reading;
using Moq;
using Moq.Protected;
using NUnit.Framework;
using System.Data;
using System.Data.Common;

namespace DubUrl.Querying.Testing;

public class DatabaseConnectionSourceTest
{
    private sealed class DerivedDatabase(ConnectionSource source) : DatabaseUrl(source)
    {
        public List<string> CleanupCalls { get; } = [];

        public IDbCommand Prepare() => PrepareCommand(new InlineCommand("SELECT 42", NullQueryLogger.Instance));

        protected override void Dispose(bool disposing)
        {
            CleanupCalls.Add(disposing ? "sync" : "unmanaged");
            base.Dispose(disposing);
        }

        protected override async ValueTask DisposeAsyncCore()
        {
            CleanupCalls.Add("async");
            await base.DisposeAsyncCore().ConfigureAwait(false);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task DerivedDatabase_DisposalCallsMatchingHookAndPreservesBorrowedSource(bool asynchronous)
    {
        await using var source = ConnectionSourceFixture.CreateUrl(() => new ConnectionSourceFixture.TestConnection()).Create();
        var database = new DerivedDatabase(source);
        if (asynchronous) await database.DisposeAsync();
        else database.Dispose();
        Assert.That(database.CleanupCalls, Is.EqualTo(asynchronous ? new[] { "async", "unmanaged" } : new[] { "sync" }));
        Assert.Throws<ObjectDisposedException>(() => database.ReadScalar("SELECT 1"));
        await using var lease = await source.AcquireAsync();
    }

    [TestCase("url")]
    [TestCase("factory")]
    [TestCase("connection")]
    [TestCase("factory-with-provisioners")]
    public void ExistingConstructors_KeepProviderManagedBehaviorForDuckDb(string constructor)
    {
        DbProviderFactories.RegisterFactory("DuckDB.NET.Data", DuckDB.NET.Data.DuckDBClientFactory.Instance);
        const string url = "duckdb://memory";
        var factory = new ConnectionUrlFactory(DubUrl.Mapping.DefaultRegistry.Get());
        using var database = constructor switch
        {
            "url" => new DatabaseUrl(url),
            "factory" => new DatabaseUrl(factory, url),
            "connection" => new DatabaseUrl(factory.Instantiate(url), new(), NullQueryLogger.Instance),
            "factory-with-provisioners" => new DatabaseUrl(factory, new(), url),
            _ => throw new ArgumentOutOfRangeException(nameof(constructor))
        };

        using (database.ExecuteReader("CREATE TABLE connection_default_test (value INTEGER)")) { }
        // A new connection gets a fresh in-memory database. Auto would retain the table.
        var tables = database.ReadScalar("SELECT COUNT(*) FROM information_schema.tables WHERE table_name = 'connection_default_test'");
        Assert.That(Convert.ToInt32(tables), Is.Zero);
    }

    [Test]
    public async Task InjectedDefaultSource_UsesAutomaticRetentionForDuckDb()
    {
        DbProviderFactories.RegisterFactory("DuckDB.NET.Data", DuckDB.NET.Data.DuckDBClientFactory.Instance);
        await using var source = new ConnectionSourceUrl("duckdb://memory").Create();
        await using var database = new DatabaseUrl(source);
        using (database.ExecuteReader("CREATE TABLE connection_default_test (value INTEGER)")) { }
        var tables = await database.ReadScalarAsync("SELECT COUNT(*) FROM information_schema.tables WHERE table_name = 'connection_default_test'");
        Assert.That(Convert.ToInt32(tables), Is.EqualTo(1));
    }

    [Test]
    public async Task ConfirmedTimeout_DuringExecution_PreservesProviderExceptionAndReleasesLease()
    {
        var providerError = new Npgsql.NpgsqlException("Driver timeout", new TimeoutException());
        using var rig = new QueryConnectionRig { ExecuteError = providerError };
        await using var database = rig.Database();

        Assert.That(Assert.Throws<DubUrlCommandTimeoutException>(() => database.ReadScalar("SELECT 42"))!.InnerException,
            Is.SameAs(providerError));
        Assert.That((await Assert.ThrowsAsync<DubUrlCommandTimeoutException>(() => database.ReadScalarAsync("SELECT 42")))!.InnerException,
            Is.SameAs(providerError));
        Assert.That(Assert.Throws<DubUrlCommandTimeoutException>(() => database.ExecuteReader("SELECT 42"))!.InnerException,
            Is.SameAs(providerError));
        Assert.That((await Assert.ThrowsAsync<DubUrlCommandTimeoutException>(() => database.ExecuteReaderAsync("SELECT 42")))!.InnerException,
            Is.SameAs(providerError));

        using var derivedDatabase = new DerivedDatabase(rig.Source);
        using (var command = derivedDatabase.Prepare())
            Assert.That(Assert.Throws<DubUrlCommandTimeoutException>(() => command.ExecuteNonQuery())!.InnerException,
                Is.SameAs(providerError));

        rig.ExecuteError = null;
        Assert.That(await database.ReadScalarAsync<int>("SELECT 42"), Is.EqualTo(42));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ConfirmedTimeout_WhileReading_PreservesProviderException(bool nextResult)
    {
        var providerError = new Npgsql.NpgsqlException("Driver timeout", new TimeoutException());
        using var rig = new QueryConnectionRig();
        await using var database = rig.Database();

        using (var reader = database.ExecuteReader("SELECT 42"))
        {
            Assert.That(reader.Read(), Is.True);
            rig.ReadError = providerError;
            Assert.That(Assert.Throws<DubUrlCommandTimeoutException>(() => { _ = nextResult ? reader.NextResult() : reader.Read(); })!.InnerException,
                Is.SameAs(providerError));
        }

        await using (var reader = await database.ExecuteReaderAsync("SELECT 42"))
        {
            Assert.That((await Assert.ThrowsAsync<DubUrlCommandTimeoutException>(() => nextResult ? reader.NextResultAsync() : reader.ReadAsync()))!.InnerException,
                Is.SameAs(providerError));
        }

        Assert.That(Assert.Throws<DubUrlCommandTimeoutException>(() => database.ReadMultiple("SELECT 42").ToList())!.InnerException,
            Is.SameAs(providerError));
        Assert.That((await Assert.ThrowsAsync<DubUrlCommandTimeoutException>(() => database.ReadFirstAsync("SELECT 42")))!.InnerException,
            Is.SameAs(providerError));

        await using var rows = database.ReadMultipleAsync("SELECT 42").GetAsyncEnumerator();
        Assert.That((await Assert.ThrowsAsync<DubUrlCommandTimeoutException>(() => rows.MoveNextAsync().AsTask()))!.InnerException,
            Is.SameAs(providerError));
    }

    [Test]
    public async Task TimeoutShapedConnectionErrorAndAmbiguousCommandErrors_PropagateUnwrapped()
    {
        var providerError = new Npgsql.NpgsqlException("Open timeout", new TimeoutException());
        using var rig = new QueryConnectionRig { OpenError = providerError };
        await using var database = rig.Database();
        Assert.That(Assert.Throws<Npgsql.NpgsqlException>(() => database.ReadScalar("SELECT 42")), Is.SameAs(providerError));

        rig.OpenError = null;
        var serverCancellation = new Npgsql.PostgresException("canceling statement", "ERROR", "ERROR", "57014");
        rig.ExecuteError = serverCancellation;
        Assert.That((await Assert.ThrowsAsync<Npgsql.PostgresException>(() => database.ReadScalarAsync("SELECT 42"))), Is.SameAs(serverCancellation));

        rig.ExecuteError = new OperationCanceledException("Canceled", new TimeoutException());
        Assert.That((await Assert.ThrowsAsync<OperationCanceledException>(() => database.ReadScalarAsync("SELECT 42"))), Is.SameAs(rig.ExecuteError));
    }

    [TestCase(270007, true)]
    [TestCase(270005, false)]
    public void SnowflakeCancellation_RequiresTheDriversRequestTimeoutCode(int code, bool expected)
    {
        var detail = new Snowflake.Data.Client.SnowflakeDbException("HY000", code, "Driver detail", "");
        var providerError = new OperationCanceledException("Query interrupted", detail);
        Assert.That(CommandTimeoutTranslation.IsMatch(providerError), Is.EqualTo(expected));
    }

    [Test]
    public async Task SequentialQueries_BorrowSourceAndRetainConnection()
    {
        using var rig = new QueryConnectionRig();
        using (var database = rig.Database())
        {
            Assert.That(database.ReadScalar<int>("SELECT 42"), Is.EqualTo(42));
            Assert.That(await database.ReadScalarAsync<int>("SELECT 42"), Is.EqualTo(42));
        }
        Assert.That(rig.Opens, Is.EqualTo(1));
        rig.Connection.Protected().Verify("Dispose", Times.Never(), ItExpr.IsAny<bool>());
        rig.Connection.Verify(c => c.DisposeAsync(), Times.Never);
        using var lease = rig.Source.Acquire();
    }

    [Test]
    public void DisposedBorrower_RejectsUseWithoutDisposingSharedSource()
    {
        using var rig = new QueryConnectionRig();
        var database = rig.Database();
        var lazy = database.ReadMultiple("SELECT 42");
        database.Dispose();
        database.Dispose();
        Assert.Throws<ObjectDisposedException>(() => database.ReadScalar("SELECT 42"));
        Assert.Throws<ObjectDisposedException>(() => lazy.ToList());
        using var other = rig.Database();
        Assert.That(other.ReadScalar<int>("SELECT 42"), Is.EqualTo(42));
    }

    [Test]
    public void LazyEnumeration_AcquiresOnMoveNextAndReleasesOnEarlyDispose()
    {
        using var rig = new QueryConnectionRig();
        using var database = rig.Database();
        var enumerable = database.ReadMultiple("SELECT 42");
        Assert.That(rig.Opens, Is.Zero);
        using (var enumerator = enumerable.GetEnumerator())
            Assert.That(enumerator.MoveNext(), Is.True);
        using var lease = rig.Source.Acquire();
        rig.Readers[0].Protected().Verify("Dispose", Times.Once(), ItExpr.IsAny<bool>());
        rig.Commands[0].Protected().Verify("Dispose", Times.Once(), ItExpr.IsAny<bool>());
    }

    [Test]
    public async Task RawReader_KeepsLeaseUntilClose_AndReleasesExactlyOnce()
    {
        using var rig = new QueryConnectionRig();
        using var database = rig.Database();
        var reader = await database.ExecuteReaderAsync("SELECT 42");
        var waiting = rig.Source.AcquireAsync().AsTask();
        Assert.That(waiting.IsCompleted, Is.False);
        reader.Close();
        await reader.DisposeAsync();
        reader.Dispose();
        await using var lease = await waiting.WaitAsync(TimeSpan.FromSeconds(5));
        rig.Readers[0].Protected().Verify("Dispose", Times.Once(), ItExpr.IsAny<bool>());
        rig.Commands[0].Protected().Verify("Dispose", Times.Once(), ItExpr.IsAny<bool>());
        Assert.That(rig.Opens, Is.EqualTo(1));
    }

    [TestCase("create")]
    [TestCase("provision")]
    [TestCase("execute")]
    [TestCase("read")]
    [TestCase("map")]
    public async Task FailedQuery_ReleasesLeaseForNextQuery(string failure)
    {
        using var rig = new QueryConnectionRig();
        using var database = rig.Database();
        rig.FailCreate = failure == "create";
        rig.FailProvision = failure == "provision";
        rig.FailExecute = failure == "execute";
        rig.FailRead = failure == "read";
        rig.FailMap = failure == "map";
        Assert.Throws<InvalidOperationException>(() => database.ReadMultiple("SELECT 42").ToList());
        foreach (var reader in rig.Readers) reader.Protected().Verify("Dispose", Times.Once(), ItExpr.IsAny<bool>());
        foreach (var command in rig.Commands) command.Protected().Verify("Dispose", Times.Once(), ItExpr.IsAny<bool>());
        rig.FailCreate = rig.FailProvision = rig.FailExecute = rig.FailRead = rig.FailMap = false;
        await using var lease = await rig.Source.AcquireAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    public void SingleResult_PreservesCardinalityAndReleasesLease(int rows)
    {
        using var rig = new QueryConnectionRig { Rows = rows };
        using var database = rig.Database();
        if (rows == 2) Assert.Throws<InvalidOperationException>(() => database.ReadSingle("SELECT 42"));
        else Assert.That(database.ReadSingle("SELECT 42") is null, Is.EqualTo(rows == 0));
        using var lease = rig.Source.Acquire();
    }

    [TestCase("42601", typeof(DubUrlSqlSyntaxException))]
    [TestCase("42P01", typeof(DubUrlTableNotFoundException))]
    [TestCase("23505", typeof(DubUrlConstraintViolationException))]
    [TestCase("42000", typeof(Npgsql.PostgresException))]
    [TestCase("XX000", typeof(Npgsql.PostgresException))]
    [TestCase("57014", typeof(Npgsql.PostgresException))]
    public void StructuredSqlState_ClassifiesScalarFailuresOrPreservesOriginal(string state, Type expectedType)
    {
        var original = new Npgsql.PostgresException("The message does not determine classification.", "ERROR", "ERROR", state);
        using var rig = new QueryConnectionRig { ExecuteError = original };
        using var database = rig.Database();

        var thrown = Assert.Catch(() => database.ReadScalar("SELECT 42"));

        Assert.That(thrown, Is.TypeOf(expectedType));
        Assert.That(thrown is DubUrlException ? thrown.InnerException : thrown, Is.SameAs(original));
    }

    [Test]
    public async Task StructuredFailure_IsTranslatedDuringAsyncExecutionAndResultConsumption()
    {
        var original = new Npgsql.PostgresException("Provider diagnostic.", "ERROR", "ERROR", "42P01");
        using var rig = new QueryConnectionRig { ExecuteError = original };
        await using var database = rig.Database();

        var scalar = await Assert.ThrowsAsync<DubUrlTableNotFoundException>(() => database.ReadScalarAsync("SELECT 42"));
        var executeReader = await Assert.ThrowsAsync<DubUrlTableNotFoundException>(() => database.ExecuteReaderAsync("SELECT 42"));
        rig.ExecuteError = null;
        rig.ReadError = original;

        var materialized = await Assert.ThrowsAsync<DubUrlTableNotFoundException>(() => database.ReadFirstAsync("SELECT 42"));
        var streamed = await Assert.ThrowsAsync<DubUrlTableNotFoundException>(async () =>
        {
            await foreach (var _ in database.ReadMultipleAsync("SELECT 42")) { }
        });
        await using var reader = await database.ExecuteReaderAsync("SELECT 42");
        var rawRead = await Assert.ThrowsAsync<DubUrlTableNotFoundException>(() => reader.ReadAsync());
        var nextResult = await Assert.ThrowsAsync<DubUrlTableNotFoundException>(() => reader.NextResultAsync());

        foreach (var error in new[] { scalar, executeReader, materialized, streamed, rawRead, nextResult })
            Assert.That(error!.InnerException, Is.SameAs(original));
    }

    [TestCase(1003, typeof(DubUrlSqlSyntaxException))]
    [TestCase(100072, typeof(DubUrlConstraintViolationException))]
    [TestCase(2003, typeof(Snowflake.Data.Client.SnowflakeDbException))]
    public void SnowflakeVendorCode_ClassifiesOnlySpecificDiagnostics(int code, Type expectedType)
    {
        var original = new Snowflake.Data.Client.SnowflakeDbException("42000", code, "Provider diagnostic.", "query");
        using var rig = new QueryConnectionRig { ExecuteError = original };
        using var database = rig.Database();

        var thrown = Assert.Catch(() => database.ReadScalar("SELECT 42"));

        Assert.That(thrown, Is.TypeOf(expectedType));
        Assert.That(thrown is DubUrlException ? thrown.InnerException : thrown, Is.SameAs(original));
    }
    [Test]
    public void UnknownProviderAndNonSqlFailures_PreserveOriginalException()
    {
        using var rig = new QueryConnectionRig();
        using var database = rig.Database();

        foreach (var error in new Exception[]
        {
            new UnknownProviderException(),
            new Microsoft.Data.Sqlite.SqliteException("no such table", 1),
            new TimeoutException(),
            new OperationCanceledException()
        })
        {
            rig.ExecuteError = error;
            Assert.That(Assert.Catch(() => database.ReadScalar("SELECT 42")), Is.SameAs(error));
        }
    }

    private sealed class UnknownProviderException : DbException
    {
        public override string SqlState => "42P01";
    }

    [Test]
    public async Task DuckDb_TranslatesConstraintCodeAndPreservesGenericCommandErrors()
    {
        DbProviderFactories.RegisterFactory("DuckDB.NET.Data", DuckDB.NET.Data.DuckDBClientFactory.Instance);
        await using var source = new ConnectionSourceUrl("duckdb://memory").Create();
        await using var database = new DatabaseUrl(source);
        await using (await database.ExecuteReaderAsync("CREATE TABLE error_test (id INTEGER PRIMARY KEY)")) { }
        await using (await database.ExecuteReaderAsync("INSERT INTO error_test VALUES (1)")) { }

        var duplicate = await Assert.ThrowsAsync<DubUrlConstraintViolationException>(
            () => database.ExecuteReaderAsync("INSERT INTO error_test VALUES (1)"));
        Assert.That(duplicate!.InnerException, Is.TypeOf<DuckDB.NET.Data.DuckDBException>());
        Assert.Throws<DuckDB.NET.Data.DuckDBException>(() => database.ReadScalar("SELEC 1"));
        Assert.Throws<DuckDB.NET.Data.DuckDBException>(() => database.ReadScalar("SELECT * FROM missing_error_test"));
    }

    [Test]
    public async Task OwnedSource_DisposalWaitsForActiveReader()
    {
        var reader = new Mock<DbDataReader>();
        var command = new Mock<DbCommand>();
        command.SetupGet(c => c.CommandText).Returns("SELECT 1");
        command.Protected().Setup<DbDataReader>("ExecuteDbDataReader", ItExpr.IsAny<CommandBehavior>()).Returns(reader.Object);
        var connection = new Mock<DbConnection>();
        connection.Protected().Setup<DbCommand>("CreateDbCommand").Returns(command.Object);
        connection.Setup(c => c.DisposeAsync()).Returns(ValueTask.CompletedTask);
        var url = new Mock<ConnectionUrl>("test://localhost");
        url.Setup(c => c.Open()).Returns(connection.Object);
        var provisioners = new Mock<CommandProvisionerFactory>();
        provisioners.Setup(p => p.Instantiate(It.IsAny<ICommandProvider>(), It.IsAny<ConnectionUrl>())).Returns([]);
        var database = new DatabaseUrl(url.Object, provisioners.Object, NullQueryLogger.Instance);
        var ownedReader = database.ExecuteReader("SELECT 1");
        var disposal = database.DisposeAsync().AsTask();
        Assert.That(disposal.IsCompleted, Is.False);
        ownedReader.Dispose();
        await disposal.WaitAsync(TimeSpan.FromSeconds(5));
        connection.Protected().Verify("Dispose", Times.Once(), ItExpr.IsAny<bool>());
        Assert.Throws<ObjectDisposedException>(() => database.ExecuteReader("SELECT 1"));
    }
}
