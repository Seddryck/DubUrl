using Apache.Arrow.Adbc;
using Moq;
using NUnit.Framework;
using System.Data;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

namespace DubUrl.Adbc.Testing;

[NonParallelizable]
public class AdbcDriverDiscoveryTests
{
    private string root = null!;
    private string? previousDriverPath;

    [SetUp]
    public void SetUp()
    {
        root = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"adbc-discovery-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        previousDriverPath = Environment.GetEnvironmentVariable("ADBC_DRIVER_PATH");
    }

    [TearDown]
    public void TearDown()
    {
        Environment.SetEnvironmentVariable("ADBC_DRIVER_PATH", previousDriverPath);
        var parent = Path.GetFullPath(TestContext.CurrentContext.WorkDirectory) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(root).StartsWith(parent, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Unexpected test directory.");
        Directory.Delete(root, recursive: true);
    }

    private string DirectoryWith(string name, string filename)
    {
        var path = Path.Combine(root, name);
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, filename), "test placeholder");
        return path;
    }

    private AdbcDriverDiscovery Discovery(AdbcDriverPlatform platform,
        Func<string, string?>? variable = null, Func<bool, AdbcDriverLocation?>? registry = null,
        Func<AdbcDriverLocation, AdbcDriver>? load = null, Func<string?>? native = null,
        string name = "sample_driver", string? entryPoint = null)
        => new(name, platform, platform switch
        {
            AdbcDriverPlatform.Windows => [$"{name}.dll"],
            AdbcDriverPlatform.MacOS => [$"lib{name}.dylib"],
            _ => [$"lib{name}.so"]
        }, entryPoint, variable ?? (_ => null), _ => root, registry ?? (_ => null),
            load ?? (_ => new Mock<AdbcDriver>().Object), native ?? (() => null));

    [Test]
    public void EnvironmentDirectories_AreSearchedInOrderBeforeRegistry()
    {
        var first = DirectoryWith("first", "sample_driver.dll");
        var second = DirectoryWith("second", "sample_driver.dll");
        AdbcDriverLocation? selected = null;
        using var driver = Discovery(AdbcDriverPlatform.Windows,
            variable: name => name == "ADBC_DRIVER_PATH" ? first + ";" + second : null,
            registry: _ => throw new AssertionException("Registry should not be searched after environment match"),
            load: location => { selected = location; return new Mock<AdbcDriver>().Object; }).Load();
        Assert.That(selected, Is.EqualTo(new AdbcDriverLocation(Path.Combine(first, "sample_driver.dll"), null)));
    }

    [Test]
    public void EnvironmentDirectories_SkipMissingCandidates()
    {
        var second = DirectoryWith("second", "sample_driver.dll");
        AdbcDriverLocation? selected = null;
        using var driver = Discovery(AdbcDriverPlatform.Windows,
            variable: _ => Path.Combine(root, "absent") + ";" + second,
            load: location => { selected = location; return new Mock<AdbcDriver>().Object; }).Load();
        Assert.That(selected!.Path, Is.EqualTo(Path.Combine(second, "sample_driver.dll")));
    }

    [Test]
    public void Directory_ManifestTakesPrecedenceOverBareLibrary()
    {
        var path = DirectoryWith("drivers", "sample_driver.dll");
        File.WriteAllText(Path.Combine(path, "sample_driver.toml"), "placeholder");
        AdbcDriverLocation? selected = null;
        using var driver = Discovery(AdbcDriverPlatform.Windows,
            variable: _ => path,
            load: location => { selected = location; return new Mock<AdbcDriver>().Object; }).Load();
        Assert.That(selected, Is.EqualTo(new AdbcDriverLocation(Path.Combine(path, "sample_driver.toml"), null)));
    }

    [Test]
    public void Windows_UserRegistryPrecedesUserDirectoryAndMachineRegistry()
    {
        var local = Path.Combine(root, "ADBC", "Drivers");
        Directory.CreateDirectory(local);
        File.WriteAllText(Path.Combine(local, "sample_driver.dll"), "placeholder");
        var expected = new AdbcDriverLocation(Path.Combine(root, "registered.dll"), "registered_entrypoint");
        AdbcDriverLocation? selected = null;
        using var driver = Discovery(AdbcDriverPlatform.Windows,
            registry: machine => machine ? throw new AssertionException("HKLM should not be searched") : expected,
            load: location => { selected = location; return new Mock<AdbcDriver>().Object; }).Load();
        Assert.That(selected, Is.SameAs(expected));
    }

    [Test]
    public void Windows_UserDirectoryPrecedesMachineRegistry()
    {
        var local = Path.Combine(root, "ADBC", "Drivers");
        Directory.CreateDirectory(local);
        File.WriteAllText(Path.Combine(local, "sample_driver.toml"), "placeholder");
        AdbcDriverLocation? selected = null;
        using var driver = Discovery(AdbcDriverPlatform.Windows,
            registry: machine => machine ? throw new AssertionException("HKLM should not be searched") : null,
            load: location => { selected = location; return new Mock<AdbcDriver>().Object; }).Load();
        Assert.That(selected!.Path, Is.EqualTo(Path.Combine(local, "sample_driver.toml")));
    }

    [Test]
    public void Windows_MachineRegistryPrecedesPlatformLookup()
    {
        var expected = new AdbcDriverLocation(Path.Combine(root, "machine.dll"), "machine_entrypoint");
        AdbcDriverLocation? selected = null;
        using var driver = Discovery(AdbcDriverPlatform.Windows,
            registry: machine => machine ? expected : null,
            load: location => { selected = location; return new Mock<AdbcDriver>().Object; },
            native: () => throw new AssertionException("Platform lookup should not run")).Load();
        Assert.That(selected, Is.SameAs(expected));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Linux_UsesXdgOrHomeConfigurationDirectory(bool xdg)
    {
        var directory = Path.Combine(root, xdg ? "adbc" : ".config", xdg ? "drivers" : "adbc");
        if (!xdg)
            directory = Path.Combine(directory, "drivers");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "libsample_driver.so"), "placeholder");
        AdbcDriverLocation? selected = null;
        using var driver = Discovery(AdbcDriverPlatform.Linux,
            variable: key => xdg && key == "XDG_CONFIG_HOME" ? root : null,
            load: location => { selected = location; return new Mock<AdbcDriver>().Object; }).Load();
        Assert.That(selected!.Path, Is.EqualTo(Path.Combine(directory, "libsample_driver.so")));
    }

    [Test]
    public void MacOS_UsesApplicationSupportDirectoryAndDylib()
    {
        var directory = Path.Combine(root, "Library", "Application Support", "ADBC", "Drivers");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "libsample_driver.dylib"), "placeholder");
        AdbcDriverLocation? selected = null;
        using var driver = Discovery(AdbcDriverPlatform.MacOS,
            load: location => { selected = location; return new Mock<AdbcDriver>().Object; }).Load();
        Assert.That(selected!.Path, Is.EqualTo(Path.Combine(directory, "libsample_driver.dylib")));
    }

    [Test]
    public void Windows_PlatformPathDirectory_IsSearchedAfterConfiguration()
    {
        var directory = DirectoryWith("path", "sample_driver.dll");
        AdbcDriverLocation? selected = null;
        using var driver = Discovery(AdbcDriverPlatform.Windows,
            variable: key => key == "PATH" ? directory : null,
            load: location => { selected = location; return new Mock<AdbcDriver>().Object; },
            native: () => throw new AssertionException("Native lookup should not be needed")).Load();
        Assert.That(selected!.Path, Is.EqualTo(Path.Combine(directory, "sample_driver.dll")));
    }

    [Test]
    public void MissingDriver_ReportsMechanismsAndRemediationWithoutEnvironmentContents()
    {
        const string sensitive = "sensitive-environment-sentinel";
        var exception = Assert.Throws<InvalidOperationException>(() => Discovery(AdbcDriverPlatform.Windows,
            variable: _ => Path.Combine(root, sensitive)).Load())!;
        Assert.That(exception.Message, Does.Contain("ADBC_DRIVER_PATH").And.Contain("HKCU").And.Contain("HKLM")
            .And.Contain("platform shared-library").And.Contain("FromNative"));
        Assert.That(exception.ToString(), Does.Not.Contain(sensitive));
        Assert.That(exception.InnerException, Is.Null);
    }

    [Test]
    public void SelectedDriverLoadFailure_DoesNotFallThroughOrExposeLoaderMessage()
    {
        var directory = DirectoryWith("broken", "sample_driver.dll");
        var exception = Assert.Throws<InvalidOperationException>(() => Discovery(AdbcDriverPlatform.Windows,
            variable: _ => directory,
            load: _ => throw new DllNotFoundException("sensitive-loader-sentinel"),
            native: () => throw new AssertionException("Must not fall through")).Load())!;
        Assert.That(exception.ToString(), Does.Not.Contain("sensitive-loader-sentinel"));
        Assert.That(exception.Message, Does.Contain("DllNotFoundException"));
    }


    [Test]
    public void DistinctIdentifiersSelectOnlyTheirOwnManifestOrLibrary()
    {
        var directory = DirectoryWith("both", "sample_driver.toml");
        File.WriteAllText(Path.Combine(directory, "second_driver.dll"), "other driver");
        AdbcDriverLocation? selected = null;
        using var first = Discovery(AdbcDriverPlatform.Windows, variable: _ => directory,
            load: location => { selected = location; return new Mock<AdbcDriver>().Object; }).Load();
        Assert.That(selected!.Path, Is.EqualTo(Path.Combine(directory, "sample_driver.toml")));
        using var second = Discovery(AdbcDriverPlatform.Windows, variable: _ => directory,
            name: "second_driver", load: location => { selected = location; return new Mock<AdbcDriver>().Object; }).Load();
        Assert.That(selected!.Path, Is.EqualTo(Path.Combine(directory, "second_driver.dll")));
    }

    [Test]
    public void NativeLibraryCandidatesAreSearchedInConfiguredOrder()
    {
        var directory = DirectoryWith("candidates", "second.dll");
        File.WriteAllText(Path.Combine(directory, "first.dll"), "preferred");
        AdbcDriverLocation? selected = null;
        var discovery = new AdbcDriverDiscovery("sample", AdbcDriverPlatform.Windows, ["first.dll", "second.dll"],
            null, _ => directory, _ => root, _ => null,
            location => { selected = location; return new Mock<AdbcDriver>().Object; }, () => null);
        using var driver = discovery.Load();
        Assert.That(selected!.Path, Is.EqualTo(Path.Combine(directory, "first.dll")));
    }

    private static string NativeLibraryName => OperatingSystem.IsWindows() ? "duckdb.dll"
        : OperatingSystem.IsMacOS() ? "libduckdb.dylib" : "libduckdb.so";

    private static string NativeLibraryPath => Path.Combine(AppContext.BaseDirectory, "runtimes",
        RuntimeInformation.RuntimeIdentifier, "native", NativeLibraryName);

    private AdbcDriverDiscovery NativeDiscovery(string name, string? defaultEntryPoint)
        => new(name, ["duckdb.dll"], ["libduckdb.so"], ["libduckdb.dylib"],
            defaultEntryPoint, typeof(AdbcDriverDiscoveryTests).Assembly);

    private void WriteManifest(string name, string? entryPoint)
    {
        var driver = new Tomlyn.Model.TomlTable { ["shared"] = NativeLibraryPath };
        if (entryPoint is not null)
            driver["entrypoint"] = entryPoint;
        var manifest = new Tomlyn.Model.TomlTable { ["manifest_version"] = 1L, ["Driver"] = driver };
        File.WriteAllText(Path.Combine(root, name + ".toml"), Tomlyn.TomlSerializer.Serialize(manifest));
    }

    [TestCase(null, "duckdb_adbc_init")]
    [TestCase("duckdb_adbc_init", "incorrect_default")]
    [TestCase("duckdb_adbc_init", null)]
    public void NativeManifest_UsesMetadataBeforeOptionalFallback(string? metadata, string? fallback)
    {
        WriteManifest("example", metadata);
        Environment.SetEnvironmentVariable("ADBC_DRIVER_PATH", root);
        var discovery = NativeDiscovery("example", fallback);
        var factory = new AdbcProviderFactory(discovery.Load);
        using var connection = factory.CreateConnection();
        connection.ConnectionString = "path=:memory:";
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 42::BIGINT";
        Assert.That(command.ExecuteScalar(), Is.EqualTo(42L));
        using var session = factory.OpenSession(new Dictionary<string, string> { ["path"] = ":memory:" });
        using var statement = session.Connection.CreateStatement();
        statement.SqlQuery = "SELECT 42::BIGINT";
        using var stream = statement.ExecuteQuery().Stream!;
        Assert.That(stream.Schema.FieldsList, Has.Count.EqualTo(1));
    }

    [Test]
    public void NativeBareLibrary_UsesConfiguredDefaultWithoutManifest()
    {
        Environment.SetEnvironmentVariable("ADBC_DRIVER_PATH", Path.GetDirectoryName(NativeLibraryPath));
        using var driver = NativeDiscovery("example", "duckdb_adbc_init").Load();
        using var database = driver.Open(new Dictionary<string, string> { ["path"] = ":memory:" });
        Assert.That(database, Is.Not.Null);
    }

    [Test]
    public void RegistryEntryPoint_OverridesManifestAndDefault()
    {
        WriteManifest("example", "incorrect_metadata");
        var discovery = NativeDiscovery("example", "incorrect_default");
        using var driver = discovery.LoadLocation(new(Path.Combine(root, "example.toml"), "duckdb_adbc_init"));
        using var database = driver.Open(new Dictionary<string, string> { ["path"] = ":memory:" });
        Assert.That(database, Is.Not.Null);
    }

    [Test]
    public void NativeDriverLookup_RetriesMissesAndReusesLoadedModuleAcrossOpens()
    {
        var assembly = typeof(AdbcDriverDiscoveryTests).Assembly;
        var context = AssemblyLoadContext.GetLoadContext(assembly)!;
        var alias = $"test_driver_{Guid.NewGuid():N}";
        var attempts = 0;
        nint Resolve(Assembly requestingAssembly, string name)
        {
            if (requestingAssembly != assembly || name != alias || ++attempts == 1)
                return 0;
            return NativeLibrary.Load(NativeLibraryPath);
        }

        context.ResolvingUnmanagedDll += Resolve;
        try
        {
            var discovery = new AdbcDriverDiscovery(alias, [alias], [alias], [alias], "duckdb_adbc_init", assembly);
            Assert.That(attempts, Is.Zero);
            Assert.Throws<InvalidOperationException>(() => discovery.Load());
            using var first = discovery.Load();
            using var second = discovery.Load();
            Assert.That(second, Is.Not.SameAs(first));
            Assert.That(attempts, Is.EqualTo(2));
        }
        finally { context.ResolvingUnmanagedDll -= Resolve; }
    }

    [Test]
    public void NativeDriverLookup_UsesConfiguredProviderAssembly()
    {
        var path = NativeDriverLibrary.Find([NativeLibraryName], "duckdb_adbc_init", typeof(AdbcDriverDiscoveryTests).Assembly);
        Assert.That(path, Is.Not.Null);
        using var driver = NativeDiscovery("example", "duckdb_adbc_init").LoadLocation(new(path!, null));
        using var database = driver.Open(new Dictionary<string, string> { ["path"] = ":memory:" });
        Assert.That(database, Is.Not.Null);
    }

    [Test]
    public void ConfiguredFactory_DefersDiscoveryAndReadsEnvironmentOnEachOpen()
    {
        var discovery = NativeDiscovery("example", "duckdb_adbc_init");
        var factory = new AdbcProviderFactory(discovery.Load);
        Environment.SetEnvironmentVariable("ADBC_DRIVER_PATH", root);
        using var connection = factory.CreateConnection();
        connection.ConnectionString = "path=:memory:";
        Assert.That(connection.State, Is.EqualTo(ConnectionState.Closed));
        WriteManifest("example", "duckdb_adbc_init");
        connection.Open();
        connection.Close();
        WriteManifest("example", "invalid-entrypoint-sentinel");
        var error = Assert.Throws<InvalidOperationException>(connection.Open)!;
        Assert.That(error.Message, Does.Contain("ADBC_DRIVER_PATH").And.Contain("Check the selected manifest"));
        Assert.That(error.ToString(), Does.Not.Contain("invalid-entrypoint-sentinel"));
    }

    [Test]
    public void InvalidManifest_DiagnosticsExcludeManifestContents()
    {
        File.WriteAllText(Path.Combine(root, "example.toml"), "invalid = ??? sensitive-manifest-sentinel");
        Environment.SetEnvironmentVariable("ADBC_DRIVER_PATH", root);
        var error = Assert.Throws<InvalidOperationException>(() => NativeDiscovery("example", "duckdb_adbc_init").Load())!;
        Assert.That(error.Message, Does.Contain("ADBC_DRIVER_PATH"));
        Assert.That(error.ToString(), Does.Not.Contain("sensitive-manifest-sentinel"));
    }
}
