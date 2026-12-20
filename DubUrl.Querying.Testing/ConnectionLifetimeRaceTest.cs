using DubUrl.Testing;
using Moq;
using NUnit.Framework;
using System.Data;
using System.Data.Common;

namespace DubUrl.Querying.Testing;

public class ConnectionLifetimeRaceTest
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task RepeatedReaderDisposal_WaitsForReaderCleanupBeforeReturningLease(bool fail)
    {
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inner = new Mock<DbDataReader>();
        inner.Setup(r => r.DisposeAsync()).Returns(() => new ValueTask(finish.Task));
        var command = new Mock<IDbCommand>();
        await using var source = ConnectionSourceFixture.CreateUrl(() => new ConnectionSourceFixture.TestConnection())
            .Create(new() { ReuseMode = ConnectionReuseMode.RetainedExclusive });
        var lease = source.Acquire();
        var reader = new OwnedDataReader(inner.Object, command.Object, lease);
        var first = reader.DisposeAsync().AsTask();
        var second = reader.DisposeAsync().AsTask();
        var next = source.AcquireAsync().AsTask();
        try
        {
            Assert.That(second.IsCompleted, Is.False);
            Assert.That(next.IsCompleted, Is.False);
        }
        finally
        {
            if (fail) finish.SetException(new InvalidOperationException("Reader cleanup failed."));
            else finish.SetResult();
            try
            {
                if (fail)
                {
                    await Assert.ThrowsAsync<InvalidOperationException>(async () => await first);
                    await Assert.ThrowsAsync<InvalidOperationException>(async () => await second);
                }
                else await Task.WhenAll(first, second);
            }
            finally
            {
                await using var acquired = await next.WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
        inner.Verify(r => r.DisposeAsync(), Times.Once);
        command.Verify(c => c.Dispose(), Times.Once);
    }

    [Test]
    public void OwningCommand_CannotExecuteAgainAfterReaderTakesItsLease()
    {
        var inner = new Mock<IDbCommand>();
        var reader = new Mock<IDataReader>();
        inner.Setup(c => c.ExecuteReader(It.IsAny<CommandBehavior>())).Returns(reader.Object);
        var owner = new Mock<IDisposable>();
        using var command = new OwnedDbCommand(inner.Object, Mock.Of<IDbConnection>(), owner.Object);
        using var result = command.ExecuteReader();

        Assert.Throws<InvalidOperationException>(() => command.ExecuteReader());
        Assert.Throws<InvalidOperationException>(() => command.ExecuteScalar());
        Assert.Throws<InvalidOperationException>(() => command.ExecuteNonQuery());
        command.Dispose();
        owner.Verify(o => o.Dispose(), Times.Never);
    }
}
