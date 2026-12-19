using System.Data.Common;
using System.Data.SqlTypes;
using System.Runtime.InteropServices;
using DubUrl.Mapping;
using DubUrl.Querying;
using NUnit.Framework;

namespace DubUrl.Adbc.Testing;

[NonParallelizable]
public class AdbcReaderAccessorTests
{
    private const string Provider = "DubUrl.Provider.DuckDb.Adbc";
    private const string TypedQuery = "SELECT CAST(1.23 AS DECIMAL(8,2)) AS amount, TIMESTAMPTZ '2026-01-01 05:00:00+02:00' AS moment, from_hex('00FF1020') AS payload, 'abcde' AS label";
    private static readonly DateTime ExpectedUtc = new(2026, 1, 1, 3, 0, 0, DateTimeKind.Utc);

    [SetUp]
    public void RegisterDriver()
    {
        var name = OperatingSystem.IsWindows() ? "duckdb.dll" : OperatingSystem.IsMacOS() ? "libduckdb.dylib" : "libduckdb.so";
        var path = Path.Combine(AppContext.BaseDirectory, "runtimes", RuntimeInformation.RuntimeIdentifier, "native", name);
        DbProviderFactories.RegisterFactory(Provider, AdbcProviderFactory.FromNative(path, "duckdb_adbc_init"));
        DefaultRegistry.Refresh();
    }

    [TearDown]
    public void UnregisterDriver()
    {
        DbProviderFactories.UnregisterFactory(Provider);
        DefaultRegistry.Refresh();
    }

    [Test]
    public void ExecuteReader_TypedAccessorsPreserveExactValues()
    {
        using var connection = new ConnectionUrl("adbc+duckdb://").Open();
        using var command = connection.CreateCommand();
        command.CommandText = TypedQuery;
        using var reader = (DbDataReader)command.ExecuteReader();
        Assert.That(reader.Read(), Is.True);
        AssertTypedValues(reader);
    }

    [Test]
    public async Task QueryAsync_ReaderRepresentationSupportsTypedAndGenericAccessors()
    {
        await using var database = new DatabaseUrl("adbc+duckdb://");
        await using var result = await database.QueryAsync(TypedQuery, representation: QueryRepresentation.DataReader);
        using var reader = (DbDataReader)result.AsDataReader();
        Assert.That(await reader.ReadAsync(), Is.True);
        AssertTypedValues(reader);
        Assert.That(await reader.GetFieldValueAsync<decimal>(0), Is.EqualTo(1.23m));
        Assert.That(await reader.GetFieldValueAsync<DateTime>(1), Is.EqualTo(ExpectedUtc));
    }

    private static void AssertTypedValues(DbDataReader reader)
    {
        Assert.Multiple(() =>
        {
            Assert.That(reader.GetValue(0), Is.EqualTo(new SqlDecimal(1.23m)));
            Assert.That(reader.GetFieldType(0), Is.EqualTo(typeof(SqlDecimal)));
            Assert.That(reader.GetDecimal(0), Is.EqualTo(1.23m));
            Assert.That(reader.GetFieldValue<decimal>(0), Is.EqualTo(1.23m));
            Assert.That(reader.GetValue(1), Is.EqualTo(new DateTimeOffset(ExpectedUtc)));
            Assert.That(reader.GetDateTime(1), Is.EqualTo(ExpectedUtc));
            Assert.That(reader.GetDateTime(1).Kind, Is.EqualTo(DateTimeKind.Utc));
            Assert.That(reader.GetFieldValue<DateTime>(1), Is.EqualTo(ExpectedUtc));
            Assert.That(reader.GetFieldValue<DateTimeOffset>(1), Is.EqualTo(new DateTimeOffset(ExpectedUtc)));
            Assert.That(reader.GetValue(2), Is.EqualTo(new byte[] { 0, 0xff, 0x10, 0x20 }));
            Assert.That(reader.GetBytes(2, 0, null, 0, 0), Is.EqualTo(4));
            Assert.That(reader.GetChars(3, 0, null, 0, 0), Is.EqualTo(5));
        });
        var bytes = new byte[4];
        Assert.That(reader.GetBytes(2, 1, bytes, 1, 2), Is.EqualTo(2));
        Assert.That(bytes, Is.EqualTo(new byte[] { 0, 0xff, 0x10, 0 }));
        Assert.That(reader.GetBytes(2, 3, bytes, 0, 3), Is.EqualTo(1));
        Assert.That(bytes[0], Is.EqualTo(0x20));
        Assert.That(reader.GetBytes(2, long.MaxValue, bytes, 0, bytes.Length), Is.Zero);
        var chars = new char[4];
        Assert.That(reader.GetChars(3, 2, chars, 1, 2), Is.EqualTo(2));
        Assert.That(chars, Is.EqualTo(new[] { '\0', 'c', 'd', '\0' }));
        Assert.That(reader.GetChars(3, 4, chars, 0, 4), Is.EqualTo(1));
        Assert.That(chars[0], Is.EqualTo('e'));
        Assert.That(reader.GetChars(3, 5, chars, 0, chars.Length), Is.Zero);
    }

    [Test]
    public void ExecuteReader_NativeMapWithNestedValuesAndPrimitiveColumns()
    {
        using var connection = new ConnectionUrl("adbc+duckdb://").Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT map(['x','y'],[1,NULL]) AS m, 42::BIGINT AS n, [1,NULL,3] AS items, struct_pack(s := 'value') AS composite, map(['nested'],[map(['key'],[4])]) AS nested, map(['list'],[[1,NULL,3]]) AS lists, map(['struct'],[struct_pack(n := 5, s := NULL::VARCHAR)]) AS structs, struct_pack(m := map(['key'],[6])) AS struct_map";
        using var reader = (DbDataReader)command.ExecuteReader();
        Assert.That(reader.GetDataTypeName(0), Is.EqualTo("map"));
        Assert.That(reader.Read(), Is.True);
        Assert.That(reader.GetInt64(1), Is.EqualTo(42L));
        Assert.That(reader.GetValue(2), Is.TypeOf<Apache.Arrow.Int32Array>());
        Assert.That(reader.GetString(3), Is.EqualTo("{\"s\":\"value\"}"));
        var entries = reader.GetFieldValue<IReadOnlyList<KeyValuePair<object, object?>>>(0);
        Assert.That(entries, Is.EqualTo(new KeyValuePair<object, object?>[] { new("x", 1), new("y", null) }));
        var nested = reader.GetFieldValue<IReadOnlyList<KeyValuePair<object, object?>>>(4);
        Assert.That(nested[0].Value, Is.EqualTo(new KeyValuePair<object, object?>[] { new("key", 4) }));
        var lists = reader.GetFieldValue<IReadOnlyList<KeyValuePair<object, object?>>>(5);
        Assert.That(lists[0].Value, Is.EqualTo(new object?[] { 1, null, 3 }));
        var structs = reader.GetFieldValue<IReadOnlyList<KeyValuePair<object, object?>>>(6);
        Assert.That(structs[0].Value, Is.EqualTo(new KeyValuePair<string, object?>[] { new("n", 5), new("s", null) }));
        var structMap = reader.GetFieldValue<IReadOnlyList<KeyValuePair<string, object?>>>(7);
        Assert.That(structMap[0].Value, Is.EqualTo(new KeyValuePair<object, object?>[] { new("key", 6) }));
        reader.Close();
        Assert.That(entries[0].Value, Is.EqualTo(1));
    }

    [Test]
    public void ExecuteReader_NestedNullsRemainDatabaseNulls()
    {
        using var connection = new ConnectionUrl("adbc+duckdb://").Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT NULL::STRUCT(n INTEGER, s VARCHAR) AS missing, struct_pack(n := NULL::INTEGER, s := 'value') AS present, [1, NULL, 3] AS items";
        using var reader = (DbDataReader)command.ExecuteReader();
        Assert.That(reader.GetDataTypeName(0), Is.EqualTo("struct"));
        Assert.That(reader.GetDataTypeName(2), Is.EqualTo("list"));
        Assert.That(reader.Read(), Is.True);
        Assert.That(reader.GetValue(0), Is.EqualTo(DBNull.Value));
        Assert.That(reader.IsDBNull(0), Is.True);
        Assert.That(reader.IsDBNull(1), Is.False);
        Assert.That(reader.GetValue(1), Is.TypeOf<string>());
        var list = (Apache.Arrow.Int32Array)reader.GetValue(2);
        Assert.That(list.IsNull(1), Is.True);
    }

    [Test]
    public void ExecuteReader_NullsAndOutOfRangeDecimalRemainExplicit()
    {
        using var connection = new ConnectionUrl("adbc+duckdb://").Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT NULL::DECIMAL(8,2), NULL::TIMESTAMPTZ, NULL::BLOB, NULL::VARCHAR, CAST('12345678901234567890123456789012345678' AS DECIMAL(38,0))";
        using var reader = (DbDataReader)command.ExecuteReader();
        Assert.That(reader.Read(), Is.True);
        Assert.Multiple(() =>
        {
            for (var ordinal = 0; ordinal < 4; ordinal++)
                Assert.That(reader.IsDBNull(ordinal), Is.True);
            Assert.Throws<InvalidCastException>(() => reader.GetDecimal(0));
            Assert.Throws<InvalidCastException>(() => reader.GetDateTime(1));
            Assert.Throws<InvalidCastException>(() => reader.GetBytes(2, 0, null, 0, 0));
            Assert.Throws<InvalidCastException>(() => reader.GetChars(3, 0, null, 0, 0));
            Assert.That(reader.GetValue(4), Is.EqualTo(SqlDecimal.Parse("12345678901234567890123456789012345678")));
            Assert.Throws<OverflowException>(() => reader.GetDecimal(4));
        });
    }

    [Test]
    public void ExecuteReader_PartialAccessRejectsInvalidOffsetsAndLengths()
    {
        using var connection = new ConnectionUrl("adbc+duckdb://").Open();
        using var command = connection.CreateCommand();
        command.CommandText = TypedQuery;
        using var reader = (DbDataReader)command.ExecuteReader();
        Assert.That(reader.Read(), Is.True);
        Assert.Multiple(() =>
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => reader.GetBytes(2, -1, new byte[4], 0, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => reader.GetBytes(2, 0, new byte[4], -1, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => reader.GetChars(3, 0, new char[4], 0, -1));
            Assert.Throws<ArgumentException>(() => reader.GetBytes(2, 0, new byte[4], 3, 2));
            Assert.Throws<ArgumentException>(() => reader.GetChars(3, 0, new char[4], 5, 0));
            Assert.Throws<InvalidCastException>(() => reader.GetBytes(3, 0, null, 0, 0));
            Assert.Throws<InvalidCastException>(() => reader.GetChars(2, 0, null, 0, 0));
        });
    }
}
