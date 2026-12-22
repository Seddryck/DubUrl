using DubUrl.Provider.Odbc.Drivers.Discovery;
using DubUrl.Locating.OdbcDriver;
using DubUrl.Locating.Options;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;

namespace DubUrl.Core.Testing.Locating.OdbcDriver;

public class DriverLocatorFactoryTest
{
    [Test]
    [TestCase("mssql", typeof(MssqlDriverLocator))]
    [TestCase("pgsql", typeof(PostgresqlDriverLocator))]
    [TestCase("mysql", typeof(MySqlConnectorDriverLocator))]
    [TestCase("maria", typeof(MariaDbDriverLocator))]
    [TestCase("xlsx", typeof(MsExcelDriverLocator))]
    [TestCase("ts", typeof(TimescaleDriverLocator))]
    [TestCase("txt", typeof(TextDriverLocator))]
    [TestCase("csv", typeof(TextDriverLocator))]
    [TestCase("tsv", typeof(TextDriverLocator))]
    public void Instantiate_SchemeWithoutOptions_CorrectType(string scheme, Type expected)
    {
        var factory = new BuiltInDriverLocatorFactory();
        var result = factory.Instantiate(scheme);

        Assert.That(result, Is.Not.Null);
        Assert.That(result, Is.InstanceOf<IDriverLocator>());
        Assert.That(result, Is.TypeOf(expected));
    }

    [Test]
    [TestCase(EncodingOption.Unicode)]
    [TestCase(EncodingOption.ANSI)]
    public void Instantiate_MysqlWithEncoding_CorrectType(EncodingOption encoding)
    {
        var options = new Dictionary<Type, object>
        {
            { typeof(EncodingOption), encoding }
        };

        var factory = new BuiltInDriverLocatorFactory();
        var result = factory.Instantiate("mysql", options);

        Assert.That(result, Is.Not.Null);
        Assert.That(result, Is.InstanceOf<IDriverLocator>());
        Assert.Multiple(() =>
        {
            Assert.That(result, Is.TypeOf<MySqlConnectorDriverLocator>());
            Assert.That(result.GetType().GetProperty("Encoding", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(result), Is.EqualTo(encoding));
        });
    }

    [Test]
    [TestCase(EncodingOption.Unicode, ArchitectureOption.x86)]
    [TestCase(EncodingOption.ANSI, ArchitectureOption.x64)]
    public void Instantiate_PostgresqlWithEncodingArchitecture_CorrectType(EncodingOption encoding, ArchitectureOption architecture)
    {
        var options = new Dictionary<Type, object>
        {
            { typeof(ArchitectureOption), architecture },
            { typeof(EncodingOption), encoding },
        };

        var factory = new BuiltInDriverLocatorFactory();
        var result = factory.Instantiate("pgsql", options);

        Assert.That(result, Is.Not.Null);
        Assert.That(result, Is.InstanceOf<IDriverLocator>());
        Assert.Multiple(() =>
        {
            Assert.That(result, Is.TypeOf<PostgresqlDriverLocator>());
            Assert.That(result.GetType().GetProperty("Encoding", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(result), Is.EqualTo(encoding));
            Assert.That(result.GetType().GetProperty("Architecture", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(result), Is.EqualTo(architecture));
        });
    }
}
