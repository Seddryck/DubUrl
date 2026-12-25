using System.Data;
using System.Data.Common;
using Apache.Arrow;
using Apache.Arrow.Types;
using Moq;
using NUnit.Framework;

namespace DubUrl.Adbc.Testing;

public partial class AdbcConnectionTests
{
    [TestCase(CommandBehavior.SequentialAccess)]
    [TestCase(CommandBehavior.SequentialAccess | CommandBehavior.SingleResult)]
    [TestCase(CommandBehavior.SequentialAccess | CommandBehavior.SingleResult | CommandBehavior.CloseConnection)]
    public void ReaderBehavior_SequentialReadsAllValuesAndHonorsConnectionOwnership(CommandBehavior behavior)
    {
        ReturnRows(42, null, 7);
        using var connection = new ConnectionUrl("adbc+duckdb://").Open();
        using var command = connection.CreateCommand();
        using (var reader = command.ExecuteReader(behavior))
        {
            Assert.That(reader.Read(), Is.True);
            Assert.That(reader.GetInt64(0), Is.EqualTo(42));
            Assert.That(reader.Read(), Is.True);
            Assert.That(reader.IsDBNull(0), Is.True);
            Assert.That(reader.Read(), Is.True);
            Assert.That(reader[0], Is.EqualTo(7L));
            Assert.That(reader.Read(), Is.False);
            Assert.That(reader.NextResult(), Is.False);
            Assert.That(connection.State, Is.EqualTo(ConnectionState.Open));
        }
        Assert.That(connection.State, Is.EqualTo(behavior.HasFlag(CommandBehavior.CloseConnection)
            ? ConnectionState.Closed : ConnectionState.Open));
    }

    [TestCase(CommandBehavior.SingleRow)]
    [TestCase(CommandBehavior.SingleRow | CommandBehavior.SingleResult | CommandBehavior.SequentialAccess)]
    [TestCase(CommandBehavior.SchemaOnly | CommandBehavior.SequentialAccess)]
    public async Task ReaderBehavior_RespectsRowLimitWithoutDrainingStream(CommandBehavior behavior)
    {
        var stream = ReturnTrackedStream();
        var schema = new Apache.Arrow.Schema.Builder().Field(new Field("id", Int32Type.Default, false)).Build();
        stream.SetupGet(x => x.Schema).Returns(schema);
        stream.Setup(x => x.ReadNextRecordBatchAsync(It.IsAny<CancellationToken>()))
            .Returns(() => ValueTask.FromResult<RecordBatch?>(new RecordBatch(schema,
                [new Int32Array.Builder().Append(1).Append(2).Build()], 2)));
        using var connection = new ConnectionUrl("adbc+duckdb://").Open();
        using var command = (DbCommand)connection.CreateCommand();
        var schemaOnly = behavior.HasFlag(CommandBehavior.SchemaOnly);
        await using (var reader = await command.ExecuteReaderAsync(behavior | CommandBehavior.CloseConnection))
        {
            Assert.That(reader.GetName(0), Is.EqualTo("id"));
            Assert.That(reader.HasRows, Is.EqualTo(!schemaOnly));
            if (!schemaOnly)
            {
                Assert.That(await reader.ReadAsync(), Is.True);
                Assert.That(reader.GetInt32(0), Is.EqualTo(1));
            }
            Assert.That(await reader.ReadAsync(), Is.False);
            Assert.That(reader.Read(), Is.False);
            Assert.That(reader.HasRows, Is.EqualTo(!schemaOnly));
            reader.Close();
        }
        stream.Verify(x => x.ReadNextRecordBatchAsync(It.IsAny<CancellationToken>()), schemaOnly ? Times.Never() : Times.Once());
        Assert.That(disposed, Is.EqualTo(new[] { "stream", "connection", "database", "driver" }));
    }

    [TestCase(CommandBehavior.KeyInfo | CommandBehavior.SequentialAccess)]
    [TestCase((CommandBehavior)128)]
    public void ReaderBehavior_RejectsUnsupportedFlagsBeforeExecuting(CommandBehavior behavior)
    {
        using var connection = new ConnectionUrl("adbc+duckdb://").Open();
        using var command = connection.CreateCommand();
        Assert.Throws<InvalidOperationException>(() => command.ExecuteReader(behavior));
        statement.Verify(x => x.ExecuteQuery(), Times.Never);
    }
}
