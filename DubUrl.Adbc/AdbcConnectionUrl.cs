using System.Data.Common;
using DubUrl.Mapping;
using DubUrl.Parsing;

namespace DubUrl.Adbc;

/// <summary>Opens an Arrow-native ADBC session using DubUrl's URL mappings.</summary>
public sealed class AdbcConnectionUrl
{
    private readonly ISchemeRegistry registry;

    public string Url { get; }

    /// <summary>Uses the default provider mappings and registered ADBC factory.</summary>
    public AdbcConnectionUrl(string url) : this(url, DefaultRegistry.Get()) { }

    public AdbcConnectionUrl(string url, ISchemeRegistry registry)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        Url = url;
        this.registry = registry ?? throw new ArgumentNullException(nameof(registry));
    }

    /// <summary>
    /// Resolves the URL and opens an owning session. The caller must dispose statements,
    /// result streams, and batches before disposing the session.
    /// </summary>
    public AdbcSession Open()
    {
        var uri = ConnectionUri.Parse(Url);
        var resolved = registry.Resolve(uri);
        var capabilities = new RegisteredCapabilities(registry, uri.Scheme.ProviderScheme);
        capabilities.TryGetCapability<ArrowBulkCopyCapability>(out var capability);
        return Open(resolved.ProviderFactory, resolved.ConnectionString, capability, capabilities);
    }

    internal static AdbcSession Open(DbProviderFactory providerFactory, string connectionString,
        ArrowBulkCopyCapability? capability, IProviderCapabilitySource? capabilities = null)
    {
        if (providerFactory is not AdbcProviderFactory factory)
            throw new NotSupportedException("Arrow-native access requires an AdbcProviderFactory. Use an ADBC URL with a matching factory registration. For an installed connector, use matching DubUrl.Adbc and Apache Arrow API versions in the application and connector, then refresh the registry.");

        var builder = new DbConnectionStringBuilder { ConnectionString = connectionString };
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string key in builder.Keys)
            parameters.Add(key, Convert.ToString(builder[key], System.Globalization.CultureInfo.InvariantCulture)!);

        return factory.OpenSession(parameters, capability, capabilities);
    }

    private sealed class RegisteredCapabilities(ISchemeRegistry registry, SchemeKey scheme) : IProviderCapabilitySource
    {
        public bool TryGetCapability<TCapability>(out TCapability? capability) where TCapability : class
            => registry.TryGetCapability(scheme, out capability);
    }
}
