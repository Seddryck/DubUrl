using DubUrl.Mapping;
using DubUrl.Querying.Dialects;
using DubUrl.Querying.Parametrizing;
using Moq;
using NUnit.Framework;
using System.Data;

namespace DubUrl.Querying.Testing;

public class GeneratedQueryCatalogTest
{
    [TestCase("mssql", "odbc", "SELECT 3")]
    [TestCase("mssql", "", "SELECT 2")]
    [TestCase("pgsql", "", "SELECT 1")]
    public void VariantsShareOneQuery(string dialectName, string connectivityName, string sql)
    {
        var dialect = Mock.Of<IDialect>(d => d.Aliases == new[] { dialectName } && d.Language == new SqlLanguage());
        var connectivity = Mock.Of<IConnectivity>(c => c.Alias == connectivityName);
        Assert.That(Queries.GeneratedLookup.Read(dialect, connectivity).Trim(), Is.EqualTo(sql));
    }

    [Test]
    public void ContractCreatesTypedParametersIncludingNullAndDirection()
    {
        var command = Queries.GeneratedParameters(42, null, 12.34m);
        Assert.That(command.Parameters, Has.Length.EqualTo(4));
        Assert.That(command.Parameters[0], Is.TypeOf<DubUrlParameterInt>());
        Assert.That(command.Parameters[0].Value, Is.EqualTo(42));
        Assert.That(command.Parameters[1], Is.TypeOf<DubUrlParameterStringUnicodeSized>());
        Assert.That(command.Parameters[1].Value, Is.Null);
        Assert.That(((IParameterSizable)command.Parameters[1]).Size, Is.EqualTo(8));
        Assert.That(((IParameterPrecisionable)command.Parameters[2]).Precision, Is.EqualTo(12));
        Assert.That(((IParameterPrecisionable)command.Parameters[2]).Scale, Is.EqualTo(2));
        Assert.That(command.Parameters[3].Direction, Is.EqualTo(ParameterDirection.Output));
    }

    [Test]
    public void ContractMetadataFlowsToTheUnderlyingParameter()
    {
        var query = Queries.GeneratedParameters(42, null, 12.34m);
        var command = new Mock<IDbCommand>();
        command.Setup(x => x.CreateParameter()).Returns(() =>
        {
            var parameter = new Mock<IDbDataParameter>();
            parameter.SetupAllProperties();
            return parameter.Object;
        });
        var parametrizer = new NamedParametrizer();

        var country = parametrizer.CreateParameter(command.Object, query.Parameters[1]);
        Assert.That(country.DbType, Is.EqualTo(DbType.String));
        Assert.That(country.Size, Is.EqualTo(8));
        Assert.That(country.Value, Is.EqualTo(DBNull.Value));

        var amount = parametrizer.CreateParameter(command.Object, query.Parameters[2]);
        Assert.That(amount.DbType, Is.EqualTo(DbType.Decimal));
        Assert.That(amount.Precision, Is.EqualTo(12));
        Assert.That(amount.Scale, Is.EqualTo(2));

        var total = parametrizer.CreateParameter(command.Object, query.Parameters[3]);
        Assert.That(total.Direction, Is.EqualTo(ParameterDirection.Output));
    }
}
