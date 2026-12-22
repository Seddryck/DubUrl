using System.Data.Common;
using Apache.Arrow;
using Apache.Arrow.Adbc;
using Apache.Arrow.Ipc;
using Apache.Arrow.Types;
using DubUrl.Mapping;
using DubUrl.Parsing;
using DubUrl.Provider.DuckDb.Sql;
using DubUrl.Querying.Dialects;
using DubUrl.Querying.Parametrizing;
using DubUrl.Rewriting;
using Moq;
using NUnit.Framework;
using NativeConnection = Apache.Arrow.Adbc.AdbcConnection;

namespace DubUrl.Adbc.Testing;

public class AdbcDriverSelectionTests
{
    private const string DefaultAlias = "adbc+flighttest";
    private const string FirstAlias = DefaultAlias + "+first-driver";
    private const string SecondAlias = DefaultAlias + "+another-driver";
    private const string MissingAlias = DefaultAlias + "+missing-driver";
    private static readonly string[] FirstAliases = [DefaultAlias, FirstAlias];

    private Mock<AdbcDriver> firstDriver = null!;
    private Mock<AdbcDriver> secondDriver = null!;
    private SchemeRegistry registry = null!;

    [SetUp]
    public void SetUp()
    {
        firstDriver = CreateDriver();
        secondDriver = CreateDriver();
        var catalog = new ProviderCatalogBuilder();
        catalog.AddProvider(CreateRegistration(FirstAliases, "First", firstDriver));
        catalog.AddProvider(CreateRegistration([SecondAlias], "Second", secondDriver));
        catalog.AddProvider(CreateRegistration([MissingAlias], "Missing", null));
        registry = catalog.Build();
    }

    [TestCase(DefaultAlias, "First")]
    [TestCase(FirstAlias, "First")]
    [TestCase(SecondAlias, "Second")]
    [TestCase("ADBC+FLIGHTTEST+ANOTHER-DRIVER", "Second")]
    [TestCase("flighttest+adbc+another-driver", "Second")]
    public void Selection_AppliesToAllConnectionEntryPoints(string alias, string expected)
    {
        var url = $"{alias}://example.com";
        using (var connection = new ConnectionUrl(url, registry).Open())
            Assert.That(connection.State, Is.EqualTo(System.Data.ConnectionState.Open));

        using (var source = new DataSourceUrl(url, registry).Create())
        using (var connection = source.OpenConnection())
            Assert.That(connection.State, Is.EqualTo(System.Data.ConnectionState.Open));

        using (var database = new DatabaseUrl(new ConnectionUrlFactory(registry), url))
            Assert.That(database.ReadScalarNonNull<long>("SELECT 1"), Is.EqualTo(1L));

        using (var session = new AdbcConnectionUrl(url, registry).Open())
            Assert.That(session.Connection, Is.Not.Null);

        var selected = expected == "First" ? firstDriver : secondDriver;
        var unselected = expected == "First" ? secondDriver : firstDriver;
        selected.Verify(x => x.Open(It.Is<IReadOnlyDictionary<string, string>>(p =>
            p.Count == 2 && p["host"] == "example.com" && p["implementation"] == expected)),
            Times.Exactly(4));
        unselected.Verify(x => x.Open(It.IsAny<IReadOnlyDictionary<string, string>>()), Times.Never);
        Assert.That(new ConnectionUrl(url, registry).ProviderName, Is.EqualTo(expected));
    }

    [Test]
    public void Selection_ComposesWithTlsAndUsesSelectedCapability()
    {
        var url = $"{SecondAlias}+tls://example.com";
        using var session = new AdbcConnectionUrl(url, registry).Open();
        secondDriver.Verify(x => x.Open(It.Is<IReadOnlyDictionary<string, string>>(p =>
            p["tls"] == "Second" && p["implementation"] == "Second")), Times.Once);
        firstDriver.Verify(x => x.Open(It.IsAny<IReadOnlyDictionary<string, string>>()), Times.Never);
    }

    [TestCase(DefaultAlias + "+unknown")]
    [TestCase(FirstAlias + "+another-driver")]
    [TestCase(FirstAlias + "+first-driver")]
    public void Selection_UnknownOrMultipleHintsNeverFallBack(string alias)
    {
        Assert.That(registry.CanHandle(alias), Is.False);
        Assert.Throws<SchemeNotFoundException>(() => new ConnectionUrl($"{alias}://example.com", registry).Connect());
        firstDriver.Verify(x => x.Open(It.IsAny<IReadOnlyDictionary<string, string>>()), Times.Never);
        secondDriver.Verify(x => x.Open(It.IsAny<IReadOnlyDictionary<string, string>>()), Times.Never);
    }

    [Test]
    public void Selection_UnavailableDriverReportsProviderInsteadOfDefault()
    {
        Assert.That(registry.CanHandle(MissingAlias), Is.False);
        var exception = Assert.Throws<ProviderNotFoundException>(() =>
            new ConnectionUrl($"{MissingAlias}://example.com", registry).Connect());
        Assert.That(exception!.Message, Does.Contain("Missing"));
        firstDriver.Verify(x => x.Open(It.IsAny<IReadOnlyDictionary<string, string>>()), Times.Never);
    }

    private static Mock<AdbcDriver> CreateDriver()
    {
        var driver = new Mock<AdbcDriver>();
        var database = new Mock<AdbcDatabase>();
        var connection = new Mock<NativeConnection>();
        var statement = new Mock<AdbcStatement>();
        statement.SetupAllProperties();
        var schema = new Apache.Arrow.Schema.Builder().Field(new Field("value", Int64Type.Default, false)).Build();
        statement.Setup(x => x.ExecuteQuery()).Returns(() =>
        {
            var stream = new Mock<IArrowArrayStream>();
            stream.SetupGet(x => x.Schema).Returns(schema);
            stream.SetupSequence(x => x.ReadNextRecordBatchAsync(It.IsAny<CancellationToken>()))
                .Returns(new ValueTask<RecordBatch>(new RecordBatch(schema, [new Int64Array.Builder().Append(1).Build()], 1)))
                .Returns(new ValueTask<RecordBatch>((RecordBatch)null!));
            return new Apache.Arrow.Adbc.QueryResult(-1, stream.Object);
        });
        connection.Setup(x => x.CreateStatement()).Returns(statement.Object);
        database.Setup(x => x.Connect(It.IsAny<IReadOnlyDictionary<string, string>>())).Returns(connection.Object);
        driver.Setup(x => x.Open(It.IsAny<IReadOnlyDictionary<string, string>>())).Returns(database.Object);
        return driver;
    }

    private static ProviderRegistration CreateRegistration(string[] aliases, string name, Mock<AdbcDriver>? driver)
    {
        var factory = driver is null ? null : new AdbcProviderFactory(() => driver.Object);
        var dialectBuilder = new DialectRegistryBuilder();
        dialectBuilder.AddDialect<DuckDbDialect>([DefaultAlias]);
        var dialect = dialectBuilder.Build().Get<DuckDbDialect>();

        return new ProviderRegistration(name, aliases, name, () => factory,
            dialect, () => new PositionalParametrizer(), context =>
            {
                var mapper = new Mock<IMapper>();
                mapper.Setup(x => x.GetDialect()).Returns(context.Dialect);
                mapper.Setup(x => x.GetParametrizer()).Returns(context.Parametrizer);
                mapper.Setup(x => x.GetConnectivity()).Returns(Mock.Of<IConnectivity>());
                mapper.Setup(x => x.GetProviderName()).Returns(name);
                mapper.Setup(x => x.Rewrite(It.IsAny<ConnectionUri>())).Returns((ConnectionUri uri) =>
                {
                    Assert.That(uri.Scheme.Canonical, Is.EqualTo(DefaultAlias));
                    context.ConnectionStringBuilder["host"] = uri.Host;
                    context.ConnectionStringBuilder["implementation"] = name;
                    return new Dictionary<string, object>();
                });
                mapper.Setup(x => x.GetConnectionString()).Returns(() => context.ConnectionStringBuilder.ConnectionString);
                return mapper.Object;
            }).WithCapabilities(new ConnectionConfigurationCapability
            {
                ConfigureTls = (builder, _) => builder["tls"] = name
            });
    }
}
