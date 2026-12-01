using System.Data;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using DubUrl.Adomd.Wrappers;
using Microsoft.AnalysisServices.AdomdClient;

namespace DubUrl.Adomd;

/// <summary>Reads metadata from an Analysis Services endpoint through ADOMD.</summary>
public sealed class AnalysisServicesMetadataCapability
{
    private static readonly XNamespace Engine = "http://schemas.microsoft.com/analysisservices/2003/engine";
    private static readonly XNamespace Engine300 = "http://schemas.microsoft.com/analysisservices/2011/engine/300";

    /// <summary>
    /// Discovers the server mode using an open connection. Returns <see cref="AnalysisServicesServerMode.Unknown"/>
    /// when the XMLA response is missing, malformed, or does not identify a recognized mode.
    /// ADOMD errors from the Discover request propagate to the caller.
    /// </summary>
    /// <param name="connection">An open DubUrl ADOMD connection or native ADOMD connection.</param>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is null.</exception>
    /// <exception cref="NotSupportedException"><paramref name="connection"/> does not use ADOMD.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="connection"/> is closed.</exception>
    [SuppressMessage("Performance", "S2325:Make methods that don't access instance data static",
        Justification = "Callers invoke this operation on the capability instance returned by provider discovery.")]
    public AnalysisServicesServerMode GetServerMode(IDbConnection connection)
    {
        var adomd = RequireOpenConnection(connection);
        var restrictions = new AdomdRestrictionCollection
        {
            new AdomdRestriction("ObjectExpansion", "ReferenceOnly")
        };
        using var metadata = adomd.GetSchemaDataSet("DISCOVER_XML_METADATA", restrictions);
        return ReadServerMode(metadata);
    }

    /// <summary>Lists members of a known level in a cube in the open connection's current catalog.</summary>
    /// <remarks>Returns the server's rowset order, which can differ from MDX axis order.</remarks>
    public IReadOnlyList<AnalysisServicesCubeMember> GetLevelMembers(IDbConnection connection, string cubeName, string levelUniqueName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(levelUniqueName);
        return GetMembers(connection, cubeName, levelUniqueName, children: false);
    }

    /// <summary>Lists the immediate children of a known parent member in a cube in the open connection's current catalog.</summary>
    /// <remarks>Returns the server's rowset order, which can differ from MDX <c>.Children</c> order.</remarks>
    public IReadOnlyList<AnalysisServicesCubeMember> GetMemberChildren(IDbConnection connection, string cubeName, string parentUniqueName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parentUniqueName);
        return GetMembers(connection, cubeName, parentUniqueName, children: true);
    }

    private static IReadOnlyList<AnalysisServicesCubeMember> GetMembers(IDbConnection connection, string cubeName, string uniqueName, bool children)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cubeName);
        var adomd = RequireOpenConnection(connection);
        var catalog = adomd.Database;
        if (string.IsNullOrWhiteSpace(catalog))
            throw new InvalidOperationException("Cube member lookup requires a current catalog.");

        return ReadMembers(catalog, cubeName, uniqueName, children, adomd.GetSchemaDataSet);
    }

    internal static IReadOnlyList<AnalysisServicesCubeMember> ReadMembers(string catalog, string cubeName, string uniqueName, bool children,
        Func<string, AdomdRestrictionCollection, DataSet> discover)
    {
        var restrictions = new AdomdRestrictionCollection
        {
            new AdomdRestriction("CATALOG_NAME", catalog),
            new AdomdRestriction("CUBE_NAME", cubeName),
            new AdomdRestriction(children ? "MEMBER_UNIQUE_NAME" : "LEVEL_UNIQUE_NAME", uniqueName)
        };
        if (children)
            restrictions.Add(new AdomdRestriction("TREE_OP", 1));

        using var data = discover("MDSCHEMA_MEMBERS", restrictions);
        return data.Tables.Count == 0 ? [] : data.Tables[0].Rows.Cast<DataRow>()
            .Select(row => new AnalysisServicesCubeMember(
                row.Field<string>("MEMBER_UNIQUE_NAME") ?? throw new DataException("MDSCHEMA_MEMBERS returned a null member unique name."),
                row.Field<string>("MEMBER_CAPTION")))
            .ToArray();
    }

    internal static AdomdConnection RequireOpenConnection(IDbConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        var adomd = connection switch
        {
            AdomdConnectionWrapper { Connection: AdomdConnection inner } => inner,
            AdomdConnection native => native,
            _ => throw new NotSupportedException("Analysis Services metadata requires an ADOMD connection.")
        };
        if (adomd.State != ConnectionState.Open)
            throw new InvalidOperationException("Analysis Services metadata requires an open ADOMD connection.");

        return adomd;
    }

    internal static AnalysisServicesServerMode ReadServerMode(DataSet metadata)
    {
        if (metadata.Tables.Count == 0)
            return AnalysisServicesServerMode.Unknown;

        var table = metadata.Tables[0];
        if (table.Rows.Count == 0 || table.Columns.Count == 0
            || table.Rows[0][0] is not string xml || string.IsNullOrWhiteSpace(xml))
            return AnalysisServicesServerMode.Unknown;

        XDocument document;
        try
        {
            document = XDocument.Parse(xml);
        }
        catch (XmlException)
        {
            return AnalysisServicesServerMode.Unknown;
        }

        var mode = document.Descendants(Engine300 + "ServerMode").FirstOrDefault();
        return mode?.Value.Trim() switch
        {
            "Tabular" or "SharePoint" => AnalysisServicesServerMode.Tabular,
            "Multidimensional" or "Default" => AnalysisServicesServerMode.Multidimensional,
            null when IsLegacyVersion(document) => AnalysisServicesServerMode.Multidimensional,
            _ => AnalysisServicesServerMode.Unknown
        };
    }

    private static bool IsLegacyVersion(XDocument document)
    {
        var version = document.Descendants(Engine + "Version").FirstOrDefault()?.Value.Trim();
        var major = version?.Split('.', 2)[0];
        return int.TryParse(major, NumberStyles.None, CultureInfo.InvariantCulture, out var release)
            && release is > 0 and < 11;
    }
}
