using System.Reflection;
using System.Security;
using Apache.Arrow.Adbc;
using Apache.Arrow.Adbc.DriverManager;
using Microsoft.Win32;
using Tomlyn;
using Tomlyn.Model;

namespace DubUrl.Adbc;

internal enum AdbcDriverPlatform { Windows, Linux, MacOS }
internal sealed record AdbcDriverLocation(string Path, string? EntryPoint);

/// <summary>Discovers a native ADBC driver using standard ADBC and platform search locations.</summary>
/// <remarks>Environment and native libraries are read only when <see cref="Load"/> is called.</remarks>
public sealed class AdbcDriverDiscovery
{
    private readonly string driverName;
    private readonly string[] libraryNames;
    private readonly string? defaultEntryPoint;
    private readonly AdbcDriverPlatform platform;
    private readonly Func<string, string?> variable;
    private readonly Func<Environment.SpecialFolder, string> folder;
    private readonly Func<bool, AdbcDriverLocation?> registry;
    private readonly Func<AdbcDriverLocation, AdbcDriver> load;
    private readonly Func<string?> platformLibrary;

    /// <param name="driverName">Driver identifier used for the manifest filename and Windows registry key.</param>
    /// <param name="windowsLibraryNames">Native library filenames searched on Windows, in priority order.</param>
    /// <param name="linuxLibraryNames">Native library filenames searched on Linux, in priority order.</param>
    /// <param name="macOsLibraryNames">Native library filenames searched on macOS, in priority order.</param>
    /// <param name="defaultEntryPoint">Fallback entry point when metadata does not specify one; null uses Apache's convention.</param>
    /// <param name="assembly">Provider assembly used for native asset resolution; defaults to the DubUrl.Adbc assembly.</param>
    public AdbcDriverDiscovery(string driverName, IReadOnlyList<string> windowsLibraryNames,
        IReadOnlyList<string> linuxLibraryNames, IReadOnlyList<string> macOsLibraryNames,
        string? defaultEntryPoint = null, Assembly? assembly = null)
        : this(driverName, CurrentPlatform(), SelectLibraryNames(windowsLibraryNames, linuxLibraryNames, macOsLibraryNames),
            defaultEntryPoint, Environment.GetEnvironmentVariable, Environment.GetFolderPath,
            machine => ReadRegistry(driverName, machine), null, null, assembly) { }

    internal AdbcDriverDiscovery(string driverName, AdbcDriverPlatform platform, IReadOnlyList<string> libraryNames,
        string? defaultEntryPoint, Func<string, string?> variable, Func<Environment.SpecialFolder, string> folder,
        Func<bool, AdbcDriverLocation?> registry, Func<AdbcDriverLocation, AdbcDriver>? load,
        Func<string?>? platformLibrary, Assembly? assembly = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(driverName);
        if (driverName is "." or ".." || driverName.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_' or '.')))
            throw new ArgumentException("Use a bare ADBC driver identifier.", nameof(driverName));
        ArgumentNullException.ThrowIfNull(libraryNames);
        foreach (var name in libraryNames)
            if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.IndexOfAny(['/', '\\', ':']) >= 0)
                throw new ArgumentException("Use native library filenames without directory paths.", nameof(libraryNames));
        if (defaultEntryPoint is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(defaultEntryPoint);

        this.driverName = driverName;
        this.platform = platform;
        this.libraryNames = [.. libraryNames];
        this.defaultEntryPoint = defaultEntryPoint;
        this.variable = variable;
        this.folder = folder;
        this.registry = registry;
        this.load = load ?? LoadLocation;
        this.platformLibrary = platformLibrary ?? (() => NativeDriverLibrary.Find(this.libraryNames,
            defaultEntryPoint, assembly ?? typeof(AdbcDriverDiscovery).Assembly));
    }

    private static AdbcDriverPlatform CurrentPlatform() => OperatingSystem.IsWindows()
        ? AdbcDriverPlatform.Windows : OperatingSystem.IsMacOS() ? AdbcDriverPlatform.MacOS : AdbcDriverPlatform.Linux;

    private static IReadOnlyList<string> SelectLibraryNames(IReadOnlyList<string> windows,
        IReadOnlyList<string> linux, IReadOnlyList<string> macOs)
        => CurrentPlatform() switch { AdbcDriverPlatform.Windows => windows, AdbcDriverPlatform.MacOS => macOs, _ => linux };

    /// <summary>Loads a fresh driver using current configuration. The caller owns the returned driver.</summary>
    public AdbcDriver Load()
    {
        var searched = new List<string>();
        try
        {
            foreach (var source in Sources())
            {
                searched.Add(source.Description);
                var location = source.Find();
                if (location is not null)
                    return load(location);
            }
        }
        catch (Exception exception) when (exception is AdbcException or IOException or UnauthorizedAccessException
            or ArgumentException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException
            or BadImageFormatException or SecurityException or TomlException)
        {
            // Manifest text, native loader errors, environment values, and connection
            // options can contain secrets. Do not retain them in an inner exception.
            throw Failure($"Discovery or loading failed ({exception.GetType().Name}).", searched);
        }
        throw Failure("No installed driver was found.", searched);
    }

    private InvalidOperationException Failure(string reason, List<string> searched)
        => new($"Could not load the '{driverName}' ADBC driver. {reason} Searched: {string.Join("; ", searched.Distinct())}. " +
            "Install a native driver library matching the process architecture and an ADBC driver manifest, " +
            "set ADBC_DRIVER_PATH to its directory, or register AdbcProviderFactory.FromNative(libraryPath, entryPoint) explicitly. " +
            "Check the selected manifest, its library path, and entrypoint.");

    private IEnumerable<(string Description, Func<AdbcDriverLocation?> Find)> Sources()
    {
        // Preserve source order and evaluate environment/configuration only at Open time.
        yield return ("ADBC_DRIVER_PATH", () => AbsoluteDirectories("ADBC_DRIVER_PATH")
            .Select(FindInDirectory).FirstOrDefault(location => location is not null));
        foreach (var source in ConfigurationSources())
            yield return source;
        yield return (LibraryPathVariable + " native-library directories", FindInLibraryPath);
        yield return ("platform shared-library lookup (application/OS search paths)", () =>
        {
            var path = platformLibrary();
            return path is null ? null : new(path, null);
        });
    }

    private IEnumerable<(string Description, Func<AdbcDriverLocation?> Find)> ConfigurationSources()
        => platform switch
        {
            AdbcDriverPlatform.Windows =>
            [
                ($@"HKCU\SOFTWARE\ADBC\Drivers\{driverName}", () => registry(false)),
                ("%LOCALAPPDATA%/ADBC/Drivers", () => FindBelow(folder(Environment.SpecialFolder.LocalApplicationData), "ADBC", "Drivers")),
                ($@"HKLM\SOFTWARE\ADBC\Drivers\{driverName}", () => registry(true))
            ],
            AdbcDriverPlatform.MacOS =>
            [
                ("~/Library/Application Support/ADBC/Drivers", () => FindBelow(folder(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "ADBC", "Drivers")),
                ("/Library/Application Support/ADBC/Drivers", () => FindInDirectory("/Library/Application Support/ADBC/Drivers"))
            ],
            _ =>
            [
                ("$XDG_CONFIG_HOME/adbc/drivers or ~/.config/adbc/drivers", FindInLinuxConfiguration),
                ("/etc/adbc/drivers", () => FindInDirectory("/etc/adbc/drivers"))
            ]
        };

    private string LibraryPathVariable => platform switch
    {
        AdbcDriverPlatform.Windows => "PATH",
        AdbcDriverPlatform.MacOS => "DYLD_LIBRARY_PATH",
        _ => "LD_LIBRARY_PATH"
    };

    private IEnumerable<string> AbsoluteDirectories(string name)
        => (variable(name) ?? "").Split(platform == AdbcDriverPlatform.Windows ? ';' : ':',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(Path.IsPathFullyQualified);

    private AdbcDriverLocation? FindInLibraryPath()
        => AbsoluteDirectories(LibraryPathVariable).Select(FindLibraryInDirectory).FirstOrDefault(location => location is not null);

    private AdbcDriverLocation? FindInLinuxConfiguration()
    {
        var config = variable("XDG_CONFIG_HOME");
        return !string.IsNullOrEmpty(config) && Path.IsPathFullyQualified(config)
            ? FindBelow(config, "adbc", "drivers")
            : FindBelow(folder(Environment.SpecialFolder.UserProfile), ".config", "adbc", "drivers");
    }

    private AdbcDriverLocation? FindBelow(string root, params string[] segments)
        => string.IsNullOrEmpty(root) ? null : FindInDirectory(Path.Combine([root, .. segments]));

    private AdbcDriverLocation? FindInDirectory(string path)
    {
        var manifest = Path.Combine(path, driverName + ".toml");
        if (File.Exists(manifest))
            return new(manifest, null);
        return FindLibraryInDirectory(path);
    }

    private AdbcDriverLocation? FindLibraryInDirectory(string path)
        => libraryNames.Select(name => Path.Combine(path, name)).Where(File.Exists)
            .Select(file => new AdbcDriverLocation(file, null)).FirstOrDefault();

    internal AdbcDriver LoadLocation(AdbcDriverLocation location)
    {
        var path = location.Path;
        if (!Path.GetExtension(path).Equals(".toml", StringComparison.OrdinalIgnoreCase)
            && File.Exists(Path.ChangeExtension(path, ".toml")))
            path = Path.ChangeExtension(path, ".toml");
        var entryPoint = location.EntryPoint;
        if (Path.GetExtension(path).Equals(".toml", StringComparison.OrdinalIgnoreCase))
        {
            // Apache resolves and loads the manifest. Inspect its entry point only
            // when a provider-specific fallback is needed.
            if (entryPoint is null && defaultEntryPoint is not null)
            {
                var manifest = TomlSerializer.Deserialize<TomlTable>(File.ReadAllText(path))!;
                var hasEntryPoint = manifest.TryGetValue("Driver", out var table)
                    && table is TomlTable driver && driver.ContainsKey("entrypoint");
                if (!hasEntryPoint)
                    entryPoint = defaultEntryPoint;
            }
        }
        else
            entryPoint ??= defaultEntryPoint;
        return AdbcDriverManager.FindLoadDriver(path, entryPoint, AdbcLoadFlags.None);
    }

    private static AdbcDriverLocation? ReadRegistry(string driverName, bool machine)
    {
        if (!OperatingSystem.IsWindows())
            return null;
        using var hive = RegistryKey.OpenBaseKey(machine ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, RegistryView.Default);
        using var key = hive.OpenSubKey($@"SOFTWARE\ADBC\Drivers\{driverName}", writable: false);
        if (key is null)
            return null;
        var path = key.GetValue("driver") as string;
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new InvalidOperationException("Invalid ADBC registry driver path.");
        var entryPoint = key.GetValue("entrypoint") as string;
        return new(path, string.IsNullOrWhiteSpace(entryPoint) ? null : entryPoint);
    }
}
