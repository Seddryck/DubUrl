using System.Data;
using Apache.Arrow;
using Apache.Arrow.Types;
using Moq;
using NUnit.Framework;

namespace DubUrl.Adbc.Testing;

public sealed class ArrowDataReaderStreamTests
{
    [Test]
    public async Task ConvertsScalarValuesAndNullsUsingExplicitSchema()
    {
        using var table = new DataTable();
        table.Columns.Add("id", typeof(int));
        table.Columns.Add("name", typeof(string));
        table.Columns.Add("amount", typeof(decimal));
        table.Columns.Add("payload", typeof(byte[]));
        table.Columns.Add("occurred", typeof(DateTimeOffset));
        var timestamp = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(2));
        table.Rows.Add(42, "first", 12.34m, new byte[] { 0, 255 }, timestamp);
        table.Rows.Add(43, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value);
        table.Rows.Add(44, "last", -5.67m, System.Array.Empty<byte>(), timestamp);

        var schema = new Apache.Arrow.Schema.Builder()
            .Field(new Field("id", Int32Type.Default, false))
            .Field(new Field("name", StringType.Default, true))
            .Field(new Field("amount", new Decimal128Type(12, 2), true))
            .Field(new Field("payload", BinaryType.Default, true))
            .Field(new Field("occurred", new TimestampType(TimeUnit.Microsecond, "UTC"), true))
            .Build();

        using var reader = table.CreateDataReader();
        using var stream = new ArrowDataReaderStream(reader, schema, batchSize: 2);
        Assert.That(stream.Schema, Is.SameAs(schema));
        using var first = await stream.ReadNextRecordBatchAsync();
        Assert.That(first!.Length, Is.EqualTo(2));
        Assert.That(((Int32Array)first.Column(0)).GetValue(0), Is.EqualTo(42));
        Assert.That(((StringArray)first.Column(1)).GetString(0), Is.EqualTo("first"));
        Assert.That(((Decimal128Array)first.Column(2)).GetValue(0), Is.EqualTo(12.34m));
        Assert.That(((BinaryArray)first.Column(3)).GetBytes(0).ToArray(), Is.EqualTo(new byte[] { 0, 255 }));
        Assert.That(((TimestampArray)first.Column(4)).GetTimestamp(0), Is.EqualTo(timestamp));
        for (var index = 1; index < schema.FieldsList.Count; index++)
            Assert.That(first.Column(index).IsNull(1), Is.True);

        using var second = await stream.ReadNextRecordBatchAsync();
        Assert.That(second!.Length, Is.EqualTo(1));
        Assert.That(((Int32Array)second.Column(0)).GetValue(0), Is.EqualTo(44));
        Assert.That(await stream.ReadNextRecordBatchAsync(), Is.Null);
        stream.Dispose();
        Assert.That(reader.IsClosed, Is.False);
    }

    [Test]
    public async Task ReadsOnlyOneBoundedBatchAtATime()
    {
        var reader = CreateReader();
        reader.SetupSequence(x => x.Read()).Returns(true).Returns(true).Returns(true).Returns(false);
        reader.SetupSequence(x => x.GetValue(0)).Returns(1).Returns(2).Returns(3);

        using var stream = new ArrowDataReaderStream(reader.Object, IntSchema(), 2);
        reader.Verify(x => x.Read(), Times.Never);
        using var first = await stream.ReadNextRecordBatchAsync();
        Assert.That(first!.Length, Is.EqualTo(2));
        reader.Verify(x => x.Read(), Times.Exactly(2));
        using var second = await stream.ReadNextRecordBatchAsync();
        Assert.That(second!.Length, Is.EqualTo(1));
        reader.Verify(x => x.Read(), Times.Exactly(4));
        Assert.That(await stream.ReadNextRecordBatchAsync(), Is.Null);
        reader.Verify(x => x.Read(), Times.Exactly(4));
        stream.Dispose();
        reader.Verify(x => x.Dispose(), Times.Never);
    }

    [Test]
    public async Task EmptyReaderProducesNoBatches()
    {
        var reader = CreateReader();
        reader.Setup(x => x.Read()).Returns(false);
        using var stream = new ArrowDataReaderStream(reader.Object, IntSchema());
        Assert.That(await stream.ReadNextRecordBatchAsync(), Is.Null);
        Assert.That(await stream.ReadNextRecordBatchAsync(), Is.Null);
        reader.Verify(x => x.Read(), Times.Once);
    }

    [Test]
    public void UnsupportedSchemaRejectedBeforeReading()
    {
        var reader = CreateReader();
        var schema = new Apache.Arrow.Schema.Builder().Field(new Field("id", new ListType(Int32Type.Default), true)).Build();
        Assert.Throws<NotSupportedException>(() => new ArrowDataReaderStream(reader.Object, schema));
        Assert.Throws<ArgumentException>(() => new ArrowDataReaderStream(reader.Object,
            new Apache.Arrow.Schema.Builder().Field(new Field("renamed", Int32Type.Default, true)).Build()));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ArrowDataReaderStream(reader.Object, IntSchema(), 0));
        reader.Verify(x => x.Read(), Times.Never);
    }

    [Test]
    public async Task FailureAfterConsumptionCannotBeRetried()
    {
        var reader = CreateReader();
        reader.Setup(x => x.Read()).Returns(true);
        reader.Setup(x => x.GetValue(0)).Returns(DBNull.Value);
        using var stream = new ArrowDataReaderStream(reader.Object, IntSchema());

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await stream.ReadNextRecordBatchAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await stream.ReadNextRecordBatchAsync());
        reader.Verify(x => x.Read(), Times.Once);
        stream.Dispose();
        reader.Verify(x => x.Dispose(), Times.Never);
    }

    [Test]
    public async Task CancellationAfterAdvancingReaderDoesNotRetry()
    {
        using var cts = new CancellationTokenSource();
        var reader = CreateReader();
        reader.Setup(x => x.Read()).Callback(cts.Cancel).Returns(true);
        using var stream = new ArrowDataReaderStream(reader.Object, IntSchema());

        await Assert.CatchAsync<OperationCanceledException>(async () => await stream.ReadNextRecordBatchAsync(cts.Token));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await stream.ReadNextRecordBatchAsync());
        reader.Verify(x => x.Read(), Times.Once);
        reader.Verify(x => x.GetValue(0), Times.Never);
    }

    private static Apache.Arrow.Schema IntSchema()
        => new Apache.Arrow.Schema.Builder().Field(new Field("id", Int32Type.Default, false)).Build();

    private static Mock<IDataReader> CreateReader()
    {
        var reader = new Mock<IDataReader>(MockBehavior.Strict);
        reader.SetupGet(x => x.FieldCount).Returns(1);
        reader.Setup(x => x.GetName(0)).Returns("id");
        return reader;
    }
}
