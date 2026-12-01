using System.Data;
using DubUrl.Adomd.Wrappers;
using Microsoft.AnalysisServices.AdomdClient;
using NUnit.Framework;

namespace DubUrl.Adomd.Testing;

public class AnalysisServicesCubeMemberTest
{
    private const string Cube = "Adventure Works";
    private const string YearLevel = "[Date].[Calendar].[Calendar Year]";
    private const string YearCaption = "CY 2008";

    [TestCase(false, YearLevel, "LEVEL_UNIQUE_NAME")]
    [TestCase(true, "[Date].[Calendar].[Calendar Year].&[2008]", "MEMBER_UNIQUE_NAME")]
    public void ReadMembers_UsesScopedRestrictionsAndPreservesRowsetOrder(bool children, string scope, string restriction)
    {
        IReadOnlyList<AnalysisServicesCubeMember> members = AnalysisServicesMetadataCapability.ReadMembers("AdventureWorks", Cube, scope, children, Discover);

        Assert.That(members, Is.EqualTo(new[]
        {
            new AnalysisServicesCubeMember("[Z]", "Last by caption"),
            new AnalysisServicesCubeMember("[A]", "First by caption")
        }));

        DataSet Discover(string rowset, AdomdRestrictionCollection restrictions)
        {
            Assert.That(rowset, Is.EqualTo("MDSCHEMA_MEMBERS"));
            var expected = new Dictionary<string, object>
            {
                ["CATALOG_NAME"] = "AdventureWorks",
                ["CUBE_NAME"] = Cube,
                [restriction] = scope
            };
            if (children)
                expected.Add("TREE_OP", 1);
            Assert.That(restrictions.Cast<AdomdRestriction>().ToDictionary(item => item.Name, item => item.Value), Is.EquivalentTo(expected));

            var data = new DataSet();
            var table = data.Tables.Add();
            table.Columns.Add("MEMBER_UNIQUE_NAME", typeof(string));
            table.Columns.Add("MEMBER_CAPTION", typeof(string));
            table.Rows.Add("[Z]", "Last by caption");
            table.Rows.Add("[A]", "First by caption");
            return data;
        }
    }

    [Test]
    public void GetLevelMembers_AdventureWorks_ReturnsCalendarYears()
    {
        using var connection = OpenAdventureWorks();
        var members = new AnalysisServicesMetadataCapability().GetLevelMembers(connection, Cube, YearLevel);

        Assert.That(members.Select(member => member.Caption), Does.Contain(YearCaption));
        Assert.That(members.Select(member => member.UniqueName), Is.Unique);
    }

    [Test]
    public void GetMemberChildren_AdventureWorks_MatchesMdxChildrenInOrder()
    {
        using var connection = OpenAdventureWorks();
        var metadata = new AnalysisServicesMetadataCapability();
        var parent = metadata.GetLevelMembers(connection, Cube, YearLevel).Single(member => member.Caption == YearCaption);
        var children = metadata.GetMemberChildren(connection, Cube, parent.UniqueName);

        using var command = connection.CreateCommand();
        command.CommandTimeout = 30;
        command.CommandText = """
            SELECT {[Measures].[Internet Sales Amount]} ON COLUMNS,
                   StrToMember(@Parent, CONSTRAINED).Children ON ROWS
            FROM [Adventure Works]
            """;
        var parameter = command.CreateParameter();
        parameter.ParameterName = "Parent";
        parameter.Value = parent.UniqueName;
        command.Parameters.Add(parameter);

        var expected = command.ExecuteCellSet().Axes[1].Set.Tuples.Cast<Microsoft.AnalysisServices.AdomdClient.Tuple>()
            .Select(tuple => tuple.Members[0].UniqueName).ToArray();
        Assert.That(expected, Has.Length.GreaterThan(1));
        Assert.That(children.Select(child => child.UniqueName), Is.EqualTo(expected));
    }

    private static IDbConnection OpenAdventureWorks()
    {
        var connectionString = Environment.GetEnvironmentVariable("DUBURL_ADOMD_TEST_CONNECTION");
        if (string.IsNullOrWhiteSpace(connectionString))
            Assert.Ignore("Set DUBURL_ADOMD_TEST_CONNECTION to an SSAS connection with the Adventure Works cube.");

        var connection = AdomdFactory.Instance.CreateConnection();
        try
        {
            connection.ConnectionString = connectionString;
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}
