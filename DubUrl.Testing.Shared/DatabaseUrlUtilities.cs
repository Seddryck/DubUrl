using System.Data;
using System.Linq.Expressions;
using DubUrl.Querying;
using DubUrl.Querying.Reading;
using Moq;

namespace DubUrl.Testing;

public abstract class DatabaseUrlUtilities
{
    protected static Mock<IDbCommand> DefineExpr(
        Expression<Func<IDbCommand, object?>> expression
        , object? returnValue = null
    )
    {
        var commandMock = new Mock<IDbCommand>();
        if (returnValue == null)
            commandMock.Setup(expression);
        else
            commandMock.Setup(expression).Returns(returnValue);
        return commandMock;
    }

    protected static Mock<IDataReader> DefineDataReader()
    {
        var dataReaderMock = new Mock<IDataReader>();
        dataReaderMock.SetupGet(x => x.FieldCount).Returns(3);
        dataReaderMock.SetupSequence(x => x.Read()).Returns(true).Returns(false);
        dataReaderMock.SetupSequence(x => x.GetName(It.IsAny<int>())).Returns("CustomerId").Returns("FullName").Returns("BirthDate");
        dataReaderMock.SetupSequence(x => x.GetValue(It.IsAny<int>())).Returns(5).Returns("Linus Torvalds").Returns(new DateTime(1969, 12, 28));
        return dataReaderMock;
    }

    protected virtual DatabaseUrl CreateDbUrl(ConnectionUrl connectionUrl, CommandProvisionerFactory cpf)
        => new(connectionUrl, cpf, NullQueryLogger.Instance);

    protected static Mock<IDataReader> DefineTwoRows()
    {
        var dataReaderMock = new Mock<IDataReader>();
        dataReaderMock.SetupGet(x => x.FieldCount).Returns(3);
        dataReaderMock.SetupSequence(x => x.Read()).Returns(true).Returns(true).Returns(false);
        dataReaderMock.SetupSequence(x => x.GetName(It.IsAny<int>()))
            .Returns("CustomerId").Returns("FullName").Returns("BirthDate")
            .Returns("CustomerId").Returns("FullName").Returns("BirthDate");
        dataReaderMock.SetupSequence(x => x.GetValue(It.IsAny<int>()))
            .Returns(5).Returns("Linus Torvalds").Returns(new DateTime(1969, 12, 28))
            .Returns(4).Returns("Alan Turing").Returns(new DateTime(1912, 6, 23));
        dataReaderMock.SetupSequence(x => x["CustomerId"])
            .Returns(5).Returns(4);
        dataReaderMock.SetupSequence(x => x["FullName"])
            .Returns("Linus Torvalds").Returns("Alan Turing");
        dataReaderMock.SetupSequence(x => x["BirthDate"])
            .Returns(new DateTime(1969, 12, 28)).Returns(new DateTime(1912, 6, 23));

        return dataReaderMock;
    }

    protected static Mock<IDataReader> DefineSingleRow()
    {
        var dataReaderMock = new Mock<IDataReader>();
        dataReaderMock.SetupGet(x => x.FieldCount).Returns(3);
        dataReaderMock.SetupSequence(x => x.Read()).Returns(true).Returns(false);
        dataReaderMock.SetupSequence(x => x.GetName(It.IsAny<int>()))
            .Returns("CustomerId").Returns("FullName").Returns("BirthDate");
        dataReaderMock.SetupSequence(x => x.GetValue(It.IsAny<int>()))
            .Returns(5).Returns("Linus Torvalds").Returns(new DateTime(1969, 12, 28));
        dataReaderMock.SetupSequence(x => x["CustomerId"])
            .Returns(5);
        dataReaderMock.SetupSequence(x => x["FullName"])
            .Returns("Linus Torvalds");
        dataReaderMock.SetupSequence(x => x["BirthDate"])
            .Returns(new DateTime(1969, 12, 28));

        return dataReaderMock;
    }

    protected static Mock<IDataReader> DefineNoRow()
    {
        var dataReaderMock = new Mock<IDataReader>();
        dataReaderMock.SetupGet(x => x.FieldCount).Returns(3);
        dataReaderMock.SetupSequence(x => x.Read()).Returns(false);

        return dataReaderMock;
    }

    protected virtual DatabaseUrl GetDatabaseUrl(Mock<IDataReader> dataReaderMock)
    {
        var commandMock = DefineExpr(x => x.ExecuteReader(), dataReaderMock.Object);

        var connectionMock = new Mock<IDbConnection>();
        connectionMock.Setup(x => x.CreateCommand()).Returns(commandMock.Object);

        var connectionUrlMock = new Mock<ConnectionUrl>(It.IsAny<string>());
        connectionUrlMock.Setup(x => x.Open()).Returns(connectionMock.Object);

        var cpfMock = new Mock<CommandProvisionerFactory>();
        cpfMock.Setup(x => x.Instantiate(It.IsAny<ICommandProvider>(), It.IsAny<ConnectionUrl>()))
            .Returns([]);

        return CreateDbUrl(connectionUrlMock.Object, cpfMock.Object);
    }

    protected static Mock<IDataReader> DefineZeroRows()
    {
        var dataReaderMock = new Mock<IDataReader>();
        dataReaderMock.SetupGet(x => x.FieldCount).Returns(3);
        dataReaderMock.SetupSequence(x => x.Read()).Returns(false);
        return dataReaderMock;
    }
}
