using Apache.Arrow;
using Apache.Arrow.Adbc.Client;
using Apache.Arrow.Adbc.Extensions;
using Apache.Arrow.Scalars;
using Apache.Arrow.Types;
using System.Data.SqlTypes;

namespace DubUrl.Adbc;

// A reader column can describe its CLR representation without reading a batch.
internal sealed record AdbcColumnReader(Type FieldType, Func<IArrowArray, int, object?> Convert)
{
    public static AdbcColumnReader Create(IArrowType type, DecimalBehavior decimals, StructBehavior structs)
    {
        if (type is MapType map)
            return new(typeof(IReadOnlyList<KeyValuePair<object, object?>>), CreateMapConverter(map));
        if (type is StructType structure && ContainsMap(structure))
            return new(typeof(IReadOnlyList<KeyValuePair<string, object?>>), CreateStructConverter(structure));
        if (type is LargeListType largeList)
            return new(GetArrayType(largeList.ValueDataType), (array, index) => ((LargeListArray)array).GetSlicedValues(index));
        if (type is FixedSizeListType fixedList)
            return new(GetArrayType(fixedList.ValueDataType), (array, index) =>
            {
                var list = (FixedSizeListArray)array;
                return ArrowArrayFactory.Slice(list.Values, checked((list.Offset + index) * fixedList.ListSize), fixedList.ListSize);
            });

        var converter = type.GetValueConverter(structs == StructBehavior.JsonString ? StructResultType.JsonString : StructResultType.Object);
        if (type is Decimal128Type && decimals == DecimalBehavior.OverflowDecimalAsString)
            return new(typeof(decimal), (array, index) => DecimalOrString(converter(array, index)));
        return new(GetFieldType(type, structs), converter);
    }

    private static object? DecimalOrString(object? value)
    {
        if (value is not SqlDecimal number)
            return value;
        try { return number.Value; }
        catch (OverflowException) { return number.ToString(); }
    }

    private static Func<IArrowArray, int, object?> CreateMapConverter(MapType type)
    {
        var readKey = CreateNestedConverter(type.KeyField.DataType);
        var readValue = CreateNestedConverter(type.ValueField.DataType);
        return (array, index) =>
        {
            var map = (MapArray)array;
            if (map.IsNull(index))
                return null;
            var start = map.ValueOffsets[index];
            var end = map.ValueOffsets[index + 1];
            var keys = map.Keys;
            var values = map.Values;
            var entries = new KeyValuePair<object, object?>[end - start];
            for (var entry = start; entry < end; entry++)
            {
                var key = readKey(keys, entry) ?? throw new InvalidDataException("Arrow map keys must not be null.");
                entries[entry - start] = new(key, readValue(values, entry));
            }
            return System.Array.AsReadOnly(entries);
        };
    }

    // Materialize nested map entries so the CLR value can outlive the reader's
    // current batch. Keep ordering, duplicate keys and null child values.
    private static Func<IArrowArray, int, object?> CreateNestedConverter(IArrowType type)
    {
        var convert = type switch
        {
            MapType map => CreateMapConverter(map),
            StructType structure => CreateStructConverter(structure),
            ListType list => CreateListConverter(list.ValueDataType),
            LargeListType list => CreateListConverter(list.ValueDataType),
            FixedSizeListType list => CreateListConverter(list.ValueDataType),
            _ => type.GetValueConverter(StructResultType.Object),
        };
        return (array, index) => array.IsNull(index) ? null : convert(array, index);
    }

    private static Func<IArrowArray, int, object?> CreateStructConverter(StructType type)
    {
        var fields = type.Fields.Select(field => (field.Name, Read: CreateNestedConverter(field.DataType))).ToArray();
        return (array, index) =>
        {
            var structure = (StructArray)array;
            var values = new KeyValuePair<string, object?>[fields.Length];
            for (var ordinal = 0; ordinal < fields.Length; ordinal++)
                values[ordinal] = new(fields[ordinal].Name, fields[ordinal].Read(structure.Fields[ordinal], index));
            return System.Array.AsReadOnly(values);
        };
    }

    private static Func<IArrowArray, int, object?> CreateListConverter(IArrowType elementType)
    {
        var readElement = CreateNestedConverter(elementType);
        return (array, index) =>
        {
            var (values, start, end) = array switch
            {
                ListArray list => (list.Values, list.ValueOffsets[index], list.ValueOffsets[index + 1]),
                LargeListArray list => (list.Values, checked((int)list.ValueOffsets[index]), checked((int)list.ValueOffsets[index + 1])),
                FixedSizeListArray list => FixedListRange(list, index),
                _ => throw new InvalidDataException("Expected an Arrow list array."),
            };
            var items = new object?[end - start];
            for (var entry = start; entry < end; entry++)
                items[entry - start] = readElement(values, entry);
            return System.Array.AsReadOnly(items);
        };
    }

    private static (IArrowArray Values, int Start, int End) FixedListRange(FixedSizeListArray array, int index)
    {
        var size = ((FixedSizeListType)array.Data.DataType).ListSize;
        var start = checked((array.Offset + index) * size);
        return (array.Values, start, checked(start + size));
    }

    private static bool ContainsMap(IArrowType type) => type switch
    {
        MapType => true,
        ListType list => ContainsMap(list.ValueDataType),
        LargeListType list => ContainsMap(list.ValueDataType),
        FixedSizeListType list => ContainsMap(list.ValueDataType),
        StructType structure => structure.Fields.Any(field => ContainsMap(field.DataType)),
        _ => false,
    };

    private static Type GetFieldType(IArrowType type, StructBehavior structs) => type.TypeId switch
    {
        ArrowTypeId.Null => typeof(DBNull),
        ArrowTypeId.Boolean => typeof(bool),
        ArrowTypeId.Int8 => typeof(sbyte),
        ArrowTypeId.Int16 => typeof(short),
        ArrowTypeId.Int32 => typeof(int),
        ArrowTypeId.Int64 => typeof(long),
        ArrowTypeId.UInt8 => typeof(byte),
        ArrowTypeId.UInt16 => typeof(ushort),
        ArrowTypeId.UInt32 => typeof(uint),
        ArrowTypeId.UInt64 => typeof(ulong),
        ArrowTypeId.HalfFloat => typeof(Half),
        ArrowTypeId.Float => typeof(float),
        ArrowTypeId.Double => typeof(double),
        ArrowTypeId.Decimal32 or ArrowTypeId.Decimal64 => typeof(decimal),
        ArrowTypeId.Decimal128 => typeof(SqlDecimal),
        ArrowTypeId.Decimal256 or ArrowTypeId.String or ArrowTypeId.LargeString => typeof(string),
        ArrowTypeId.Binary => typeof(byte[]),
        ArrowTypeId.Date32 or ArrowTypeId.Date64 => typeof(DateTime),
        ArrowTypeId.Timestamp => typeof(DateTimeOffset),
        ArrowTypeId.Time32 or ArrowTypeId.Time64 => typeof(TimeOnly),
        ArrowTypeId.Interval when ((IntervalType)type).Unit == IntervalUnit.DayTime => typeof(DayTimeInterval),
        ArrowTypeId.Interval when ((IntervalType)type).Unit == IntervalUnit.YearMonth => typeof(YearMonthInterval),
        ArrowTypeId.Interval => typeof(MonthDayNanosecondInterval),
        ArrowTypeId.Struct => structs == StructBehavior.JsonString ? typeof(string) : typeof(Dictionary<string, object?>),
        ArrowTypeId.List => GetArrayType(((ListType)type).ValueDataType),
        _ => throw new NotSupportedException($"Unsupported Arrow type {type.Name} for an ADO.NET value."),
    };

    private static Type GetArrayType(IArrowType type) => type.TypeId switch
    {
        ArrowTypeId.Null => typeof(NullArray),
        ArrowTypeId.Boolean => typeof(BooleanArray),
        ArrowTypeId.Int8 => typeof(Int8Array),
        ArrowTypeId.Int16 => typeof(Int16Array),
        ArrowTypeId.Int32 => typeof(Int32Array),
        ArrowTypeId.Int64 => typeof(Int64Array),
        ArrowTypeId.UInt8 => typeof(UInt8Array),
        ArrowTypeId.UInt16 => typeof(UInt16Array),
        ArrowTypeId.UInt32 => typeof(UInt32Array),
        ArrowTypeId.UInt64 => typeof(UInt64Array),
        ArrowTypeId.HalfFloat => typeof(HalfFloatArray),
        ArrowTypeId.Float => typeof(FloatArray),
        ArrowTypeId.Double => typeof(DoubleArray),
        ArrowTypeId.Decimal32 => typeof(Decimal32Array),
        ArrowTypeId.Decimal64 => typeof(Decimal64Array),
        ArrowTypeId.Decimal128 => typeof(Decimal128Array),
        ArrowTypeId.Decimal256 => typeof(Decimal256Array),
        ArrowTypeId.String => typeof(StringArray),
        ArrowTypeId.LargeString => typeof(LargeStringArray),
        ArrowTypeId.Binary => typeof(BinaryArray),
        ArrowTypeId.Date32 => typeof(Date32Array),
        ArrowTypeId.Date64 => typeof(Date64Array),
        ArrowTypeId.Timestamp => typeof(TimestampArray),
        ArrowTypeId.Time32 => typeof(Time32Array),
        ArrowTypeId.Time64 => typeof(Time64Array),
        ArrowTypeId.Struct => typeof(StructArray),
        ArrowTypeId.List => typeof(ListArray),
        ArrowTypeId.LargeList => typeof(LargeListArray),
        ArrowTypeId.FixedSizeList => typeof(FixedSizeListArray),
        ArrowTypeId.Map => typeof(MapArray),
        _ => typeof(IArrowArray),
    };
}
