using Apache.Arrow;
using Apache.Arrow.Adbc.Client;
using Apache.Arrow.Ipc;
using Apache.Arrow.Types;
using System.Collections;
using System.Data;
using System.Data.Common;
using System.Data.SqlTypes;
using System.Globalization;

namespace DubUrl.Adbc;

// Owns one Arrow result stream and its current batch. The ADBC command still
// owns native statement execution and parameter binding.
internal sealed class AdbcDataReaderWrapper : DbDataReader
{
    private readonly IArrowArrayStream stream;
    private readonly Schema schema;
    private readonly AdbcColumnReader[] columns;
    private readonly DbConnection? connection;
    private readonly bool singleRow;
    private RecordBatch? batch;
    private int row = -1;
    private bool closed;
    private bool? hasRows;
    private bool prefetched;
    private bool finished;
    private Dictionary<string, int>? ordinals;

    public AdbcDataReaderWrapper(IArrowArrayStream stream, DbConnection connection, CommandBehavior behavior,
        DecimalBehavior decimals, StructBehavior structs)
    {
        this.stream = stream;
        this.connection = behavior.HasFlag(CommandBehavior.CloseConnection) ? connection : null;
        singleRow = behavior.HasFlag(CommandBehavior.SingleRow);
        finished = behavior.HasFlag(CommandBehavior.SchemaOnly);
        schema = stream.Schema ?? throw new InvalidOperationException("The ADBC result did not provide an Arrow schema.");
        columns = schema.FieldsList.Select(field => AdbcColumnReader.Create(field.DataType, decimals, structs)).ToArray();
    }

    public override void Close()
    {
        if (closed)
            return;
        closed = true;
        try { ReleaseBatch(); }
        finally
        {
            try { stream.Dispose(); }
            finally { connection?.Close(); }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            Close();
        base.Dispose(disposing);
    }

    public override object this[int ordinal] => GetValue(ordinal);
    public override object this[string name] => GetValue(GetOrdinal(name));
    public override int Depth => 0;
    public override int FieldCount => columns.Length;
    public override int VisibleFieldCount => FieldCount;
    public override bool HasRows
    {
        get
        {
            if (hasRows is null)
                prefetched = Read();
            return hasRows == true;
        }
    }
    public override bool IsClosed => closed;
    public override int RecordsAffected => -1;
    public override bool Read() => ReadAsync(CancellationToken.None).GetAwaiter().GetResult();

    public override async Task<bool> ReadAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(closed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (prefetched)
        {
            prefetched = false;
            return true;
        }
        if (finished)
            return false;
        if (singleRow && batch is not null)
        {
            ReleaseBatch();
            finished = true;
            return false;
        }
        if (batch is not null && row + 1 < batch.Length)
        {
            row++;
            return true;
        }

        ReleaseBatch();
        // Some drivers return empty batches before the actual rows or end of stream.
        while ((batch = await stream.ReadNextRecordBatchAsync(cancellationToken).ConfigureAwait(false)) is not null)
        {
            if (batch.Length > 0)
            {
                row = 0;
                hasRows = true;
                return true;
            }
            ReleaseBatch();
        }
        hasRows ??= false;
        finished = true;
        return false;
    }

    private void ReleaseBatch()
    {
        var previous = batch;
        batch = null;
        row = -1;
        previous?.Dispose();
    }

    public override bool NextResult() => false;
    public override IEnumerator GetEnumerator() => new DbEnumerator(this, false);
    public override string GetName(int ordinal) => GetField(ordinal).Name;

    public override int GetOrdinal(string name)
    {
        if (ordinals is null)
        {
            ordinals = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var ordinal = 0; ordinal < FieldCount; ordinal++)
                ordinals[GetName(ordinal)] = ordinal;
        }
        return ordinals[name];
    }

    private Field GetField(int ordinal)
    {
        if ((uint)ordinal >= (uint)FieldCount)
            throw new IndexOutOfRangeException();
        return schema.FieldsList[ordinal];
    }

    public override string GetDataTypeName(int ordinal) => GetField(ordinal).DataType.Name;
    public override Type GetFieldType(int ordinal) => columns[ordinal].FieldType;

    private IArrowArray GetArray(int ordinal)
    {
        ObjectDisposedException.ThrowIf(closed, this);
        if (batch is null || row < 0)
            throw new InvalidOperationException("Call Read to position the reader on a row.");
        return batch.Column(ordinal);
    }

    public override object GetValue(int ordinal)
    {
        var array = GetArray(ordinal);
        return array.IsNull(row) ? DBNull.Value : columns[ordinal].Convert(array, row) ?? DBNull.Value;
    }

    public override int GetValues(object[] values)
    {
        var count = Math.Min(values.Length, FieldCount);
        for (var ordinal = 0; ordinal < count; ordinal++)
            values[ordinal] = GetValue(ordinal);
        return count;
    }

    public override bool IsDBNull(int ordinal) => GetArray(ordinal).IsNull(row);
    public override bool GetBoolean(int ordinal) => Convert.ToBoolean(GetValue(ordinal));
    public override byte GetByte(int ordinal) => Convert.ToByte(GetValue(ordinal));
    public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length)
        => CopyField<byte>((byte[])GetValue(ordinal), dataOffset, buffer, bufferOffset, length);
    public override char GetChar(int ordinal) => GetString(ordinal)[0];
    public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length)
        => CopyField<char>(((string)GetValue(ordinal)).AsSpan(), dataOffset, buffer, bufferOffset, length);
    public override DateTime GetDateTime(int ordinal)
    {
        var value = GetValue(ordinal);
        return value is DateTimeOffset timestamp ? timestamp.UtcDateTime : (DateTime)value;
    }
    public override decimal GetDecimal(int ordinal)
    {
        var value = GetValue(ordinal);
        return value is SqlDecimal number ? number.Value : Convert.ToDecimal(value);
    }
    public override double GetDouble(int ordinal) => Convert.ToDouble(GetValue(ordinal));
    public override float GetFloat(int ordinal) => (float)GetValue(ordinal);
    public override Guid GetGuid(int ordinal) => (Guid)GetValue(ordinal);
    public override short GetInt16(int ordinal) => Convert.ToInt16(GetValue(ordinal));
    public override int GetInt32(int ordinal) => Convert.ToInt32(GetValue(ordinal));
    public override long GetInt64(int ordinal) => Convert.ToInt64(GetValue(ordinal));
    public override string GetString(int ordinal) => Convert.ToString(GetValue(ordinal)) ?? throw new InvalidCastException();
    public override T GetFieldValue<T>(int ordinal)
    {
        if (typeof(T) == typeof(decimal))
            return (T)(object)GetDecimal(ordinal);
        if (typeof(T) == typeof(DateTime))
            return (T)(object)GetDateTime(ordinal);
        return (T)GetValue(ordinal);
    }

    public override DataTable GetSchemaTable()
    {
        var table = new DataTable();
        table.Columns.Add(SchemaTableColumn.ColumnName, typeof(string));
        table.Columns.Add(SchemaTableColumn.ColumnOrdinal, typeof(int));
        table.Columns.Add(SchemaTableColumn.DataType, typeof(Type));
        table.Columns.Add(SchemaTableColumn.AllowDBNull, typeof(bool));
        table.Columns.Add(SchemaTableColumn.ProviderType, typeof(IArrowType));
        table.Columns.Add(SchemaTableColumn.NumericPrecision, typeof(int));
        table.Columns.Add(SchemaTableColumn.NumericScale, typeof(int));
        table.Columns.Add("DataTypeName", typeof(string));
        for (var ordinal = 0; ordinal < FieldCount; ordinal++)
        {
            var field = GetField(ordinal);
            var metadata = table.NewRow();
            metadata[SchemaTableColumn.ColumnName] = field.Name;
            metadata[SchemaTableColumn.ColumnOrdinal] = ordinal;
            metadata[SchemaTableColumn.DataType] = GetFieldType(ordinal);
            metadata[SchemaTableColumn.AllowDBNull] = field.IsNullable;
            metadata[SchemaTableColumn.ProviderType] = field.DataType;
            metadata["DataTypeName"] = field.DataType.Name;
            var (precision, scale) = GetPrecision(field);
            metadata[SchemaTableColumn.NumericPrecision] = precision.HasValue ? precision.Value : DBNull.Value;
            metadata[SchemaTableColumn.NumericScale] = scale.HasValue ? scale.Value : DBNull.Value;
            table.Rows.Add(metadata);
        }
        return table;
    }

    private static (int?, int?) GetPrecision(Field field) => field.DataType switch
    {
        Decimal32Type number => (number.Precision, number.Scale),
        Decimal64Type number => (number.Precision, number.Scale),
        Decimal128Type number => (number.Precision, number.Scale),
        Decimal256Type number => (number.Precision, number.Scale),
        _ => (ReadMetadataInt(field, "precision"), ReadMetadataInt(field, "scale")),
    };

    private static int? ReadMetadataInt(Field field, string name)
        => field.HasMetadata && field.Metadata.TryGetValue(name, out var value)
            && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static long CopyField<T>(ReadOnlySpan<T> data, long dataOffset, T[]? buffer, int bufferOffset, int length)
    {
        if (buffer is null)
            return data.Length;
        ArgumentOutOfRangeException.ThrowIfNegative(dataOffset);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfNegative(bufferOffset);
        if (bufferOffset > buffer.Length || length > buffer.Length - bufferOffset)
            throw new ArgumentException("The requested length exceeds the destination buffer.", nameof(length));
        if (dataOffset >= data.Length)
            return 0;
        var count = Math.Min(length, data.Length - (int)dataOffset);
        data.Slice((int)dataOffset, count).CopyTo(buffer.AsSpan(bufferOffset, count));
        return count;
    }
}
