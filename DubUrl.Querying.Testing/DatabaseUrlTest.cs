using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DubUrl;
using DubUrl.Mapping;
using DubUrl.Parsing;
using DubUrl.Querying;
using DubUrl.Querying.Dialects;
using DubUrl.Querying.Reading;
using Moq;
using NUnit.Framework;
using System.Linq.Expressions;
using DubUrl.Testing;

namespace DubUrl.Querying.Testing;

public class DatabaseUrlTest : DatabaseUrlUtilities
{
    protected static readonly object[] Actions =
    [
        new object[] {
            (Action<DatabaseUrl>) ((DatabaseUrl db) => db.ExecuteReader("QueryId"))
            , DefineExpr(x => x.ExecuteReader()) },
        new object[] {
            (Action<DatabaseUrl>) ((DatabaseUrl db) => db.ReadScalar("QueryId"))
            , DefineExpr(x => x.ExecuteScalar(), "Value") },
        new object[] {
            (Action<DatabaseUrl>) ((DatabaseUrl db) => db.ReadScalarNonNull("QueryId"))
            , DefineExpr(x => x.ExecuteScalar(), "Value") },
        new object[] {
            (Action<DatabaseUrl>) ((DatabaseUrl db) => db.ReadSingle("QueryId"))
            , DefineExpr(x => x.ExecuteReader(), DefineDataReader().Object) },
        new object[] {
            (Action<DatabaseUrl>) ((DatabaseUrl db) => db.ReadSingleNonNull("QueryId"))
            , DefineExpr(x => x.ExecuteReader(), DefineDataReader().Object) },
        new object[] {
            (Action<DatabaseUrl>) ((DatabaseUrl db) => db.ReadFirst("QueryId"))
            , DefineExpr(x => x.ExecuteReader(), DefineDataReader().Object) },
        new object[] {
            (Action<DatabaseUrl>) ((DatabaseUrl db) => db.ReadFirstNonNull("QueryId"))
            , DefineExpr(x => x.ExecuteReader(), DefineDataReader().Object) }
    ];

    [TestCaseSource(nameof(Actions))]
    public void DbAction_AnyQuery_MocksVerified(Action<DatabaseUrl> dbAction, Mock<IDbCommand> commandMock)
    {
        var connectionMock = new Mock<IDbConnection>();
        connectionMock.Setup(x => x.CreateCommand()).Returns(commandMock.Object);

        var connectionUrlMock = new Mock<ConnectionUrl>(It.IsAny<string>());
        connectionUrlMock.Setup(x => x.Open()).Returns(connectionMock.Object);

        var cpfMock = new Mock<CommandProvisionerFactory>();
        cpfMock.Setup(x => x.Instantiate(It.IsAny<ICommandProvider>(), It.IsAny<ConnectionUrl>()))
            .Returns([]);

        var db = CreateDbUrl(connectionUrlMock.Object, cpfMock.Object);
        dbAction.Invoke(db);

        connectionUrlMock.VerifyAll();
        connectionMock.VerifyAll();
        commandMock.VerifyAll();
        cpfMock.VerifyAll();
    }

    [Test]
    public void ReadFirst_TwoRowsReturned_OneRowReturned()
    {
        var db = GetDatabaseUrl(DefineTwoRows());
        var result = db.ReadFirst("QueryId");
        Assert.That(result, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(((dynamic)result).CustomerId, Is.EqualTo(5));
            Assert.That(((dynamic)result).FullName, Is.EqualTo("Linus Torvalds"));
            Assert.That(((dynamic)result).BirthDate, Is.EqualTo(new DateTime(1969, 12, 28)));
        });
    }

    [Test]
    public void ReadSingle_TwoRowsReturned_ThrowException()
    {
        var db = GetDatabaseUrl(DefineTwoRows());
        Assert.That(() => db.ReadSingle("QueryId"), Throws.InvalidOperationException);
    }

    [Test]
    public void ReadMultiple_TwoRowsReturned_ReturnsTwoElements()
    {
        var db = GetDatabaseUrl(DefineTwoRows());
        var result = db.ReadMultiple("QueryId").ToList();
        Assert.That(result, Is.Not.Null);
        Assert.That(result, Has.Count.EqualTo(2));
        Assert.Multiple(() =>
        {
            Assert.That(((dynamic)result.ElementAt(0)).CustomerId, Is.EqualTo(5));
            Assert.That(((dynamic)result.ElementAt(0)).FullName, Is.EqualTo("Linus Torvalds"));
            Assert.That(((dynamic)result.ElementAt(0)).BirthDate, Is.EqualTo(new DateTime(1969, 12, 28)));

            Assert.That(((dynamic)result.ElementAt(1)).CustomerId, Is.EqualTo(4));
            Assert.That(((dynamic)result.ElementAt(1)).FullName, Is.EqualTo("Alan Turing"));
            Assert.That(((dynamic)result.ElementAt(1)).BirthDate, Is.EqualTo(new DateTime(1912, 6, 23)));
        });
    }

    [Test]
    public void ReadFirstNonNull_ZeroRowsReturned_ThrowsException()
    {
        var db = GetDatabaseUrl(DefineZeroRows());
        Assert.That(() => db.ReadFirstNonNull("QueryId"), Throws.InvalidOperationException);
    }

    [Test]
    public void ReadSingleNonNull_ZeroRowsReturned_ThrowsException()
    {
        var db = GetDatabaseUrl(DefineZeroRows());
        Assert.That(() => db.ReadSingleNonNull("QueryId"), Throws.InvalidOperationException);
    }

    [Test]
    public void ReadFirst_ZeroRowsReturned_ReturnsNull()
    {
        var db = GetDatabaseUrl(DefineZeroRows());
        Assert.That(db.ReadFirst("QueryId"), Is.Null);
    }

    [Test]
    public void ReadSingle_ZeroRowsReturned_ReturnsNull()
    {
        var db = GetDatabaseUrl(DefineZeroRows());
        Assert.That(db.ReadSingle("QueryId"), Is.Null);
    }

    [Test]
    public void ReadMultiple_ZeroRowsReturned_ReturnsEmpty()
    {
        var db = GetDatabaseUrl(DefineZeroRows());
        Assert.That(db.ReadMultiple("QueryId"), Is.Empty);
    }
}
