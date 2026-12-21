using DubUrl.Querying.Parametrizing;
using DubUrl.Querying.Reading;
using DubUrl.Testing;
using Moq;
using NUnit.Framework;
using System.Data;

namespace DubUrl.Querying.Testing;

public class OutputParameterTest
{
    [TestCase(ParameterDirection.Input)]
    [TestCase(ParameterDirection.Output)]
    [TestCase(ParameterDirection.InputOutput)]
    [TestCase(ParameterDirection.ReturnValue)]
    public void Provision_PropagatesDirectionAndCapturesOnlyOutput(ParameterDirection direction)
    {
        var parameter = new DubUrlParameterInt("value", 7) { Direction = direction };
        var bound = new Mock<IDbDataParameter>();
        bound.SetupAllProperties();
        var command = new Mock<IDbCommand>();
        command.Setup(x => x.CreateParameter()).Returns(bound.Object);
        command.Setup(x => x.Parameters).Returns(Mock.Of<IDataParameterCollection>());
        var provider = new Mock<IParametrizedCommand>();
        provider.SetupGet(x => x.Parameters).Returns([parameter]);

        new ParametersCommandProvisioner(provider.Object, new NamedParametrizer()).Execute(command.Object);
        Assert.That(bound.Object.Direction, Is.EqualTo(direction));

        bound.Object.Value = 42;
        OutputParameterBindings.Capture(command.Object);
        Assert.That(parameter.Value, Is.EqualTo(direction == ParameterDirection.Input ? 7 : 42));
    }

    [Test]
    public void Scalar_CapturesOutputAfterExecution()
    {
        using var rig = new QueryConnectionRig();
        var parameter = new DubUrlParameterInt("value") { Direction = ParameterDirection.Output };
        var bound = new Mock<IDbDataParameter>();
        bound.SetupAllProperties();
        var provisioner = new Mock<ICommandProvisioner>();
        provisioner.Setup(x => x.Execute(It.IsAny<IDbCommand>())).Callback<IDbCommand>(command =>
        {
            OutputParameterBindings.Register(command, parameter, bound.Object);
            rig.Commands.Last().Setup(x => x.ExecuteScalar()).Returns(() =>
            {
                bound.Object.Value = 42;
                return 1;
            });
        });
        rig.Provisioners.Setup(x => x.Instantiate(It.IsAny<ICommandProvider>(), It.IsAny<ConnectionUrl>()))
            .Returns([provisioner.Object]);

        using var database = rig.Database();
        Assert.That(database.ReadScalar("SELECT 1"), Is.EqualTo(1));
        Assert.That(parameter.Value, Is.EqualTo(42));
    }

    [Test]
    public async Task OwnedReader_CapturesOutputOnlyAfterClosing()
    {
        using var rig = new QueryConnectionRig();
        var parameter = new DubUrlParameterInt("value") { Direction = ParameterDirection.Output };
        var bound = new Mock<IDbDataParameter>();
        bound.SetupAllProperties();
        var provisioner = new Mock<ICommandProvisioner>();
        provisioner.Setup(x => x.Execute(It.IsAny<IDbCommand>())).Callback<IDbCommand>(command =>
            OutputParameterBindings.Register(command, parameter, bound.Object));
        rig.Provisioners.Setup(x => x.Instantiate(It.IsAny<ICommandProvider>(), It.IsAny<ConnectionUrl>()))
            .Returns([provisioner.Object]);

        using var database = rig.Database();
        var reader = await database.ExecuteReaderAsync("SELECT 1");
        rig.Readers.Last().Setup(x => x.DisposeAsync()).Callback(() => bound.Object.Value = 42)
            .Returns(ValueTask.CompletedTask);
        Assert.That(parameter.Value, Is.Null);
        await reader.DisposeAsync();
        Assert.That(parameter.Value, Is.EqualTo(42));
    }
}
