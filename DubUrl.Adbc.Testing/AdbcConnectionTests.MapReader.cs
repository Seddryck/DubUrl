using Apache.Arrow;
using Apache.Arrow.Adbc;
using Apache.Arrow.Ipc;
using Apache.Arrow.Types;
using DubUrl.Querying;
using Moq;
using NUnit.Framework;
using System.Data.Common;

namespace DubUrl.Adbc.Testing;

public partial class AdbcConnectionTests
{
    private static readonly MapType MapType = new(StringType.Default, Int32Type.Default);

    [Test]
    public async Task QueryAsync_MapRowsPreserveOrderDuplicatesAndNullsAcrossBatches()
    {
        var schema = new Apache.Arrow.Schema.Builder().Field(new Field("payload", MapType, true))
            .Field(new Field("id", Int64Type.Default, false)).Build();
        var maps = new MapArray.Builder(MapType);
        var keys = (StringArray.Builder)maps.KeyBuilder;
        var values = (Int32Array.Builder)maps.ValueBuilder;
        maps.Append();
        keys.Append("duplicate").Append("duplicate").Append("last");
        values.Append(1).AppendNull().Append(3);
        maps.Append(); // empty and non-null
        maps.AppendNull();
        var first = new RecordBatch(schema, [maps.Build(), new Int64Array.Builder().Append(1).Append(2).Append(3).Build()], 3);
        var next = new MapArray.Builder(MapType);
        next.Append();
        ((StringArray.Builder)next.KeyBuilder).Append("next");
        ((Int32Array.Builder)next.ValueBuilder).Append(4);
        var second = new RecordBatch(schema, [next.Build(), new Int64Array.Builder().Append(4).Build()], 1);
        var stream = ReturnTrackedStream();
        stream.SetupGet(x => x.Schema).Returns(schema);
        stream.SetupSequence(x => x.ReadNextRecordBatchAsync(It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<RecordBatch?>(first)).Returns(new ValueTask<RecordBatch?>(second))
            .Returns(new ValueTask<RecordBatch?>((RecordBatch?)null));

        IReadOnlyList<KeyValuePair<object, object?>> retained;
        await using var url = new DatabaseUrl("adbc+duckdb://");
        await using (var result = await url.QueryAsync("SELECT payload, id", representation: QueryRepresentation.DataReader))
        {
            Assert.That(result.Columns, Is.EqualTo(new[] { new QueryColumn("payload", "map"), new QueryColumn("id", "int64") }));
            using var reader = (DbDataReader)result.AsDataReader();
            Assert.That(reader.GetFieldType(0), Is.EqualTo(typeof(IReadOnlyList<KeyValuePair<object, object?>>)));
            Assert.That(reader.GetColumnSchema()[0].DataTypeName, Is.EqualTo("map"));
            stream.Verify(x => x.ReadNextRecordBatchAsync(It.IsAny<CancellationToken>()), Times.Never);
            Assert.That(await reader.ReadAsync(), Is.True);
            retained = reader.GetFieldValue<IReadOnlyList<KeyValuePair<object, object?>>>(0);
            Assert.That(reader.GetInt64(1), Is.EqualTo(1));
            Assert.That(retained, Is.EqualTo(new KeyValuePair<object, object?>[] { new("duplicate", 1), new("duplicate", null), new("last", 3) }));
            Assert.That(reader.Read(), Is.True);
            Assert.That(reader.IsDBNull(0), Is.False);
            Assert.That((IReadOnlyList<KeyValuePair<object, object?>>)reader.GetValue(0), Is.Empty);
            Assert.That(reader.Read(), Is.True);
            Assert.That(reader.IsDBNull(0), Is.True);
            Assert.That(reader.GetValue(0), Is.EqualTo(DBNull.Value));
            stream.Verify(x => x.ReadNextRecordBatchAsync(It.IsAny<CancellationToken>()), Times.Once);
            Assert.That(reader.Read(), Is.True);
            Assert.That(reader.GetValue(0), Is.EqualTo(new KeyValuePair<object, object?>[] { new("next", 4) }));
            Assert.That(reader.Read(), Is.False);
        }
        // A map value is materialized independently of the underlying Arrow batch.
        Assert.That(retained[0].Value, Is.EqualTo(1));
        Assert.That(retained[1].Value, Is.Null);
        Assert.That(disposed, Is.EqualTo(new[] { "stream", "statement", "connection", "database", "driver" }));
        statement.Verify(x => x.ExecuteQuery(), Times.Once);
    }

    [Test]
    public async Task QueryAsync_MapWithLargeListValuesMaterializesChildNulls()
    {
        var type = new MapType(StringType.Default, new LargeListType(Int32Type.Default));
        var maps = new MapArray.Builder(type);
        maps.Append();
        ((StringArray.Builder)maps.KeyBuilder).Append("items");
        var lists = (LargeListArray.Builder)maps.ValueBuilder;
        lists.Append();
        ((Int32Array.Builder)lists.ValueBuilder).Append(1).AppendNull().Append(3);
        var schema = new Apache.Arrow.Schema.Builder().Field(new Field("payload", type, true)).Build();
        var batch = new RecordBatch(schema, [maps.Build()], 1);
        var stream = ReturnTrackedStream();
        stream.SetupGet(x => x.Schema).Returns(schema);
        stream.SetupSequence(x => x.ReadNextRecordBatchAsync(It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<RecordBatch?>(batch)).Returns(new ValueTask<RecordBatch?>((RecordBatch?)null));
        await using var url = new DatabaseUrl("adbc+duckdb://");
        await using var result = await url.QueryAsync("SELECT payload", representation: QueryRepresentation.DataReader);
        using var reader = (DbDataReader)result.AsDataReader();
        Assert.That(reader.Read(), Is.True);
        var entries = reader.GetFieldValue<IReadOnlyList<KeyValuePair<object, object?>>>(0);
        reader.Close();
        Assert.That(entries[0].Value, Is.EqualTo(new object?[] { 1, null, 3 }));
        Assert.That(disposed, Is.EqualTo(new[] { "stream", "statement", "connection", "database", "driver" }));
    }

    [Test]
    public async Task QueryAsync_MapReaderPreparationFailureDisposesStreamAndConnection()
    {
        var unsupportedMap = new MapType(StringType.Default, new DictionaryType(Int32Type.Default, StringType.Default, false));
        var stream = ReturnTrackedStream();
        stream.SetupGet(x => x.Schema).Returns(new Apache.Arrow.Schema.Builder()
            .Field(new Field("payload", unsupportedMap, true)).Build());
        await using var url = new DatabaseUrl("adbc+duckdb://");
        var error = await Assert.ThrowsAsync<NotSupportedException>(async () =>
            await url.QueryAsync("SELECT payload", representation: QueryRepresentation.DataReader));
        Assert.That(error!.Message, Does.Contain("Dictionary"));
        Assert.That(disposed, Is.EqualTo(new[] { "stream", "statement", "connection", "database", "driver" }));
        stream.Verify(x => x.ReadNextRecordBatchAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public async Task QueryAsync_NativeArrowMapRemainsUnadapted()
    {
        var schema = new Apache.Arrow.Schema.Builder().Field(new Field("payload", MapType, true)).Build();
        var maps = new MapArray.Builder(MapType);
        maps.Append();
        ((StringArray.Builder)maps.KeyBuilder).Append("key");
        ((Int32Array.Builder)maps.ValueBuilder).Append(123);
        var batch = new RecordBatch(schema, [maps.Build()], 1);
        var stream = ReturnTrackedStream();
        stream.SetupGet(x => x.Schema).Returns(schema);
        stream.SetupSequence(x => x.ReadNextRecordBatchAsync(It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<RecordBatch?>(batch)).Returns(new ValueTask<RecordBatch?>((RecordBatch?)null));
        await using var url = new DatabaseUrl("adbc+duckdb://");
        await using var result = await url.QueryAsync("SELECT payload", representation: QueryRepresentation.ArrowStream);
        Assert.That(result.GetArrowSchema(), Is.SameAs(schema));
        using var arrow = result.AsArrowStream();
        using var returned = await arrow.ReadNextRecordBatchAsync();
        Assert.That(returned, Is.SameAs(batch));
        Assert.That(returned!.Column(0), Is.TypeOf<MapArray>());
    }
}
