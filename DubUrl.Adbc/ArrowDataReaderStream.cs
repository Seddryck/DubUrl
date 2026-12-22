using System.Data;
using System.Data.Common;
using System.Data.SqlTypes;
using Apache.Arrow;
using Apache.Arrow.Ipc;
using Apache.Arrow.Types;

namespace DubUrl.Adbc;

/// <summary>Converts a caller-owned reader to bounded Arrow batches using an explicit scalar schema.</summary>
/// <remarks>
/// Schema fields must correspond to the reader columns by ordinal and name. The provider chooses the
/// schema, including decimal precision and scale and temporal units. Values must have compatible CLR
/// types. Calls must be sequential. Unsupported Arrow types are rejected before reading rows. The stream never disposes the
/// reader and the consumer owns each returned batch. A failure during batch consumption prevents further reads.
/// </remarks>
public sealed class ArrowDataReaderStream : IArrowArrayStream
{
    private readonly IDataReader reader;
    private readonly int batchSize;
    private readonly Func<ColumnWriter>[] createWriters;
    private bool finished;
    private bool faulted;
    private bool disposed;

    public ArrowDataReaderStream(IDataReader reader, Schema schema, int batchSize = 4096)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        if (reader.FieldCount != schema.FieldsList.Count || reader.FieldCount == 0)
            throw new ArgumentException("The Arrow schema must describe all reader columns.", nameof(schema));

        this.reader = reader;
        this.batchSize = batchSize;
        Schema = schema;
        createWriters = new Func<ColumnWriter>[reader.FieldCount];
        for (var index = 0; index < createWriters.Length; index++)
        {
            var field = schema.GetFieldByIndex(index);
            if (!string.Equals(field.Name, reader.GetName(index), StringComparison.Ordinal))
                throw new ArgumentException($"The Arrow field at ordinal {index} must match the reader column name.", nameof(schema));
            createWriters[index] = GetWriterFactory(field.DataType);
        }
    }

    public Schema Schema { get; }

    public async ValueTask<RecordBatch?> ReadNextRecordBatchAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (faulted)
            throw new InvalidOperationException("The Arrow reader stream cannot continue after a failed batch read.");
        if (finished)
            return null;

        var writers = createWriters.Select(create => create()).ToArray();
        try
        {
            var count = await ReadRowsAsync(writers, cancellationToken).ConfigureAwait(false);
            return count == 0 ? null : BuildBatch(writers, count, cancellationToken);
        }
        catch
        {
            faulted = true;
            throw;
        }
    }

    private async ValueTask<int> ReadRowsAsync(ColumnWriter[] writers, CancellationToken cancellationToken)
    {
        var count = 0;
        while (count < batchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var hasRow = reader is DbDataReader dbReader
                ? await dbReader.ReadAsync(cancellationToken).ConfigureAwait(false)
                : reader.Read();
            cancellationToken.ThrowIfCancellationRequested();
            if (!hasRow)
            {
                finished = true;
                break;
            }

            AppendRow(writers);
            count++;
        }
        return count;
    }

    private void AppendRow(ColumnWriter[] writers)
    {
        for (var index = 0; index < writers.Length; index++)
        {
            var value = reader.GetValue(index);
            if (value is null or DBNull || value is INullable { IsNull: true })
            {
                if (!Schema.GetFieldByIndex(index).IsNullable)
                    throw new InvalidOperationException($"Reader column '{reader.GetName(index)}' contains null in a non-nullable Arrow field.");
                writers[index].AppendNull();
            }
            else
                writers[index].Append(value);
        }
    }

    private RecordBatch BuildBatch(ColumnWriter[] writers, int count, CancellationToken cancellationToken)
    {
        var arrays = new List<IArrowArray>(writers.Length);
        try
        {
            foreach (var writer in writers)
                arrays.Add(writer.Build());
            cancellationToken.ThrowIfCancellationRequested();
            return new RecordBatch(Schema, arrays, count);
        }
        catch
        {
            foreach (var array in arrays)
                array.Dispose();
            throw;
        }
    }

    public void Dispose() => disposed = true;

    private sealed record ColumnWriter(Action<object> Append, Action AppendNull, Func<IArrowArray> Build);

    private static ColumnWriter Create<T, TArray, TBuilder>(IArrowArrayBuilder<T, TArray, TBuilder> builder)
        where TArray : IArrowArray
        where TBuilder : IArrowArrayBuilder<TArray>
        => Create(builder, value => builder.Append((T)value));

    private static ColumnWriter Create<TArray, TBuilder>(IArrowArrayBuilder<TArray, TBuilder> builder, Action<object> append)
        where TArray : IArrowArray
        where TBuilder : IArrowArrayBuilder<TArray>
        => new(append, () => builder.AppendNull(), () => builder.Build(Apache.Arrow.Memory.MemoryAllocator.Default.Value));

    private static Func<ColumnWriter> GetWriterFactory(IArrowType type) => type switch
    {
        BooleanType => () => Create(new BooleanArray.Builder()),
        Int8Type => () => Create(new Int8Array.Builder()),
        UInt8Type => () => Create(new UInt8Array.Builder()),
        Int16Type => () => Create(new Int16Array.Builder()),
        UInt16Type => () => Create(new UInt16Array.Builder()),
        Int32Type => () => Create(new Int32Array.Builder()),
        UInt32Type => () => Create(new UInt32Array.Builder()),
        Int64Type => () => Create(new Int64Array.Builder()),
        UInt64Type => () => Create(new UInt64Array.Builder()),
        FloatType => () => Create(new FloatArray.Builder()),
        DoubleType => () => Create(new DoubleArray.Builder()),
        StringType => () =>
        {
            var builder = new StringArray.Builder();
            return Create(builder, value => builder.Append((string)value));
        },
        BinaryType => () =>
        {
            var builder = new BinaryArray.Builder();
            return Create(builder, value => builder.Append(((byte[])value).AsSpan()));
        },
        Decimal128Type decimalType => () =>
        {
            var builder = new Decimal128Array.Builder(decimalType);
            return Create(builder, value =>
            {
                if (value is SqlDecimal sqlDecimal)
                    builder.Append(sqlDecimal);
                else
                    builder.Append((decimal)value);
            });
        },
        Date32Type => () =>
        {
            var builder = new Date32Array.Builder();
            return Create(builder, value =>
            {
                if (value is DateOnly date)
                    builder.Append(date);
                else
                    builder.Append((DateTime)value);
            });
        },
        TimestampType timestampType => () =>
        {
            var builder = new TimestampArray.Builder(timestampType);
            return Create(builder, value =>
            {
                var timestamp = value switch
                {
                    DateTimeOffset offset => offset,
                    DateTime { Kind: DateTimeKind.Unspecified } time when string.IsNullOrEmpty(timestampType.Timezone)
                        => new DateTimeOffset(time, TimeSpan.Zero),
                    DateTime { Kind: DateTimeKind.Utc } time => new DateTimeOffset(time),
                    _ => throw new InvalidCastException("Use a UTC DateTime or DateTimeOffset for a zoned Arrow timestamp; an unzoned DateTime is supported for a timezone-free timestamp.")
                };
                builder.Append(timestamp);
            });
        },
        Time32Type timeType => () => Create<TimeOnly, Time32Array, Time32Array.Builder>(new Time32Array.Builder(timeType)),
        Time64Type timeType => () => Create<TimeOnly, Time64Array, Time64Array.Builder>(new Time64Array.Builder(timeType)),
        _ => throw new NotSupportedException($"Arrow reader conversion does not support the type '{type.Name}'.")
    };
}
