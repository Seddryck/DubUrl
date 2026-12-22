---
title: DatabaseUrl API
parent: Reference
nav_order: 5
permalink: /docs/class-databaseUrl/
---

DatabaseUrl executes SQL from a connection URL or a reusable connection source. Start with [Execute your first query]({{ '/docs/first-query/' | relative_url }}) for a walkthrough.

## Construction and ownership

| Constructor | Connection management | Source ownership |
|---|---|---|
| `DatabaseUrl(string url)` or `DatabaseUrl(factory, url)` | Per-operation `ProviderManaged` | DatabaseUrl owns its lazily created source |
| `DatabaseUrl(connectionUrl, provisionerFactory, logger)` | Per-operation `ProviderManaged` | DatabaseUrl owns its lazily created source |
| `DatabaseUrl(ConnectionSource source)` | Uses the source's selected mode | Caller owns the source |

Dispose DatabaseUrl when finished. A borrowed source remains caller-owned; dispose all readers and finish enumerating rows before disposing the source. See [Reuse connections and transactions]({{ '/docs/connection-source/' | relative_url }}) for examples and policy selection.
## Choose a query method

| What you need | Method | Empty result | More than one row |
| --- | --- | --- | --- |
| One value, such as a count | `ReadScalar<T>` | Read SQL NULL with a suitable nullable/reference type | Uses the first column of the first row |
| A value that must be present | `ReadScalarNonNull<T>` | Throws `InvalidOperationException` for a missing/null value | Uses the first column of the first row |
| The first row, if any | `ReadFirst` | Returns null | Uses the first row |
| The first row, which must exist | `ReadFirstNonNull` | Throws `InvalidOperationException` | Uses the first row |
| At most one row | `ReadSingle` | Returns null | Throws `InvalidOperationException` |
| Exactly one row | `ReadSingleNonNull` | Throws `InvalidOperationException` | Throws `InvalidOperationException` |
| All rows, read one at a time | `ReadMultiple` | Produces no rows | Produces each row |

The corresponding asynchronous methods have an `Async` suffix. Pass a cancellation token as the last argument when needed.

For nullable results and provider-specific CLR types, see [Read scalar values]({{ '/docs/read-scalars/' | relative_url }}).

## Generated query catalog

The `DubUrl.Querying` package generates a static `Queries` class in the project's root namespace for embedded `.sql`, `.dax` and `.mdx` resources. Embed the query files in the project (for example, `<EmbeddedResource Include="Queries/*.sql" />`). Use the same base filename for the default and dialect- or connectivity-specific variants.

```text
Queries/
  SelectFirstCustomer.sql
  SelectCustomerById.sql
  SelectCustomerById.pgsql.sql
  SelectCustomerById.odbc.mssql.sql
  SelectCustomerById.yaml
```

Parameterless queries become properties. For queries with parameters, add a YAML file beside the SQL files with the same base filename.

```yaml
parameters:
  id:
    type: Int32
  country:
    type: AnsiStringFixedLength
    size: 2
    nullable: true
  amount:
    type: Decimal
    precision: 12
    scale: 2
```

```csharp
var first = database.ReadScalarNonNull<string>(Queries.SelectFirstCustomer);
var customer = database.ReadScalarNonNull<string>(
    Queries.SelectCustomerById(42, null, 10.50m));
```

The generated commands use the declared ADO.NET `DbType` and existing dialect selection and parameter binding. The YAML order is the parameter binding order for positional drivers. Each query name must be unique within the generated catalog.

Supported metadata includes `type`, `nullable`, `size`, `precision`, `scale` and `direction`. Size is supported for string and binary types and is required for fixed-length strings. Precision and scale apply to decimals. Direction defaults to `Input`. `InputOutput` parameters receive an initial argument. `Output` and `ReturnValue` parameters are created without an argument. Keep the returned command instance to read the output parameters through its `Parameters` collection after execution. For readers and streams, close or dispose the reader or enumeration first.

Set `<DubUrlGenerateQueries>false</DubUrlGenerateQueries>` in the project file to disable generation. Query templates (`.sql.st`) continue to use the template API.


## Choose a result representation

Use `Query` or `QueryAsync` when a consumer needs to discover which result formats an execution provides. The URL selects the provider. The optional `representation` argument selects the execution path before SQL runs. The default selects the native representation.

| Provider and query preference | `DataReader` | `ArrowStream` |
| --- | --- | --- |
| ADO.NET (including DuckDB) or ODBC, default or `DataReader` | Native | Unsupported |
| DuckDB ADBC, default or `ArrowStream` | Unsupported | Native |
| DuckDB ADBC, explicit `DataReader` | Adapted, streaming Arrow batches as rows | Unsupported |

`IQueryResult.GetSupport` reports capabilities for this execution before you claim it. `Columns` provides the current result set's column names and provider type names. For ADO.NET metadata such as nullability, use the claimed reader's `GetSchemaTable()` when the provider supports it. For the complete Arrow schema, use `GetArrowSchema()` from `DubUrl.Adbc`.

To move from `ExecuteReaderAsync` to a query result while requesting rows on either DuckDB URL, use:

```csharp
using DubUrl;
using DubUrl.Querying;

await using var database = new DatabaseUrl(url);
await using var result = await database.QueryAsync(
    "SELECT id, name FROM Customer",
    cancellationToken,
    representation: QueryRepresentation.DataReader);
using var reader = result.AsDataReader();
while (reader.Read())
{
    // Process the row.
}
```

Omit the preference when the consumer can branch on `GetSupport`. `Query` and `QueryAsync` also accept command providers and SQL templates with bound parameters. Implementations of `IDatabaseUrl` and `IAsyncDatabaseUrl` that rely on the default interface methods expose their existing readers. Existing `ExecuteReader`, scalar, row, and MicroOrm callers can keep using their current APIs. See [ADBC providers]({{ '/docs/adbc-providers/' | relative_url }}) for typed Arrow access.

Each result executes one command and can be claimed once. Requesting an unsupported representation fails with `NotSupportedException`. A second claim throws `InvalidOperationException`, and a disposed result throws `ObjectDisposedException`. An unsupported preference fails before executing SQL. No path runs the query again or buffers all rows to convert them.

Dispose the result even if you inspect it without claiming it. Closing a claimed reader or disposing a claimed Arrow stream releases the command and connection lease. Keep the database and any caller-owned connection source alive until that lease has been released. A retained connection goes back to its source for reuse. Dispose Arrow batches individually as you finish with them. Use scoped disposal for early exits and read failures. ADBC batch reads pass cancellation to the driver, and synchronous ADBC commands observe cancellation at execution boundaries.

## Command timeout exceptions

`DatabaseUrl` throws `DubUrlCommandTimeoutException` when a provider reports a recognized command timeout. It derives from `TimeoutException` and exposes the original provider exception as `InnerException`. This applies to synchronous and asynchronous execution and to reading rows, columns, and subsequent result sets. Existing catches for provider exception types should catch `DubUrlCommandTimeoutException` for these failures.

DubUrl checks these diagnostics only while executing a command or reading its results. Connection acquisition, caller cancellation, and errors with ambiguous diagnostics propagate in their original form. Commands executed directly on a connection returned by `ConnectionUrl.Open()` use the provider's native behavior.

| Provider or transport | Diagnostic used by DatabaseUrl |
| --- | --- |
| Microsoft.Data.SqlClient and System.Data.SqlClient | `SqlException.Number == -2`. [SqlClient timeout errors](https://learn.microsoft.com/en-us/sql/connect/ado-net/configurable-retry-logic?view=sql-server-ver17) |
| Npgsql, including PostgreSQL-compatible databases | `NpgsqlException` with an immediate `TimeoutException` inner exception. PostgreSQL `57014` identifies query cancellation and is ambiguous on its own. [Npgsql command cancellation](https://github.com/npgsql/npgsql/blob/v10.0.3/src/Npgsql/Internal/NpgsqlConnector.cs#L1623-L1635) |
| MySqlConnector | `MySqlException.Number == -1` (`CommandTimeoutExpired`). `QueryInterrupted` also represents ordinary cancellation. [MySqlConnector cancellation behavior](https://mysqlconnector.net/overview/command-cancellation/) |
| SingleStoreConnector | `SingleStoreException.Number == -1` (`CommandTimeoutExpired` in the driver). [SingleStore driver](https://github.com/memsql/SingleStoreNETConnector) |
| ODBC | A diagnostic record has SQLSTATE `HYT00` (query timeout), with no `HYT01` (connection timeout) or `HY008` (cancellation) in the same error. [ODBC fetch diagnostics](https://learn.microsoft.com/en-us/sql/odbc/reference/syntax/sqlfetch-function?view=sql-server-ver17) |
| OLE DB | Same SQLSTATE rule as ODBC when the driver supplies diagnostic records. `DB_E_ABORTLIMITREACHED` alone can indicate other resource limits. [OLE DB execution diagnostics](https://learn.microsoft.com/en-us/previous-versions/windows/desktop/ms718095(v=vs.85)) |
| FirebirdSql.Data.FirebirdClient | A Firebird error record has number `335545127`, `335545128`, or `335545129` (statement timeout set by server configuration, attachment, or statement). [Firebird provider error codes](https://github.com/FirebirdSQL/NETProvider/blob/master/src/FirebirdSql.Data.FirebirdClient/Common/IscErrorMessages.cs) |
| Teradata.Client | A `TdError.Number` of `100038` in the exception's error collection. [Teradata provider error codes](https://teradata-docs.s3.amazonaws.com/doc/connectivity/tdnetdp/17.20/help/ErrorMessages.html) |
| Snowflake.Data | `OperationCanceledException` with an immediate `SnowflakeDbException` whose `ErrorCode` is `270007` (`REQUEST_TIMEOUT`). The driver's caller-cancellation detail is `270005`. [Snowflake statement execution](https://github.com/snowflakedb/snowflake-connector-net/blob/v6.3.0/Snowflake.Data/Core/SFStatement.cs) |
| ADBC, including DuckDB over ADBC | `AdbcException.Status == Timeout` (12). ADBC defines a separate status for cancellation. [ADBC status codes](https://arrow.apache.org/docs/16.0/format/ADBC/C.html) |
| Oracle.ManagedDataAccess | Native exception propagates. `ORA-01013` also represents user cancellation. [ODP.NET timeout behavior](https://docs.oracle.com/en/database/oracle/oracle-database/26/odpnt/CommandCommandTimeout.html) |
| IBM.Data.Db2 | Native exception propagates. `SQL0952N` covers timeout-driven and user-driven interrupts. [Db2 message reference](https://www.ibm.com/docs/en/db2/11.5.x?topic=SSEPGG_11.5.0%2Fcom.ibm.db2.luw.messages.sql.doc%2Fsql0750-sql0999.htm) |
| Microsoft.Data.Sqlite | Native exception propagates. `SQLITE_BUSY` and `SQLITE_LOCKED` identify contention and can also be raised directly while reading. [Microsoft.Data.Sqlite error handling](https://learn.microsoft.com/dotnet/standard/data/sqlite/database-errors) [SQLite reader source](https://github.com/dotnet/efcore/blob/v10.0.12/src/Microsoft.Data.Sqlite.Core/SqliteDataRecord.cs) |
| MySql.Data | Native exception propagates. In live MySQL 8.4 testing, command timeout produced error number `0` with nested I/O and socket errors. That shape alone does not identify the command deadline. |
| DuckDB.NET.Data, NReco.PrestoAdo (Trino), and ADOMD.NET | Native exception propagates. DubUrl has no verified command-specific signal for these routes. |
| Other and custom providers | Native exception propagates unless the provider uses one of the supported transports or exception types above. |

## SQL execution errors

`DatabaseUrl` and its MicroOrm API classify command execution and result-reading failures when a supported driver supplies a specific structured diagnostic.

- `DubUrlSqlSyntaxException` indicates a SQL syntax error.
- `DubUrlTableNotFoundException` indicates a missing table or table-like source, such as an Access query or a text file used as a table.
- `DubUrlConstraintViolationException` indicates an integrity constraint violation.

Each is a `DubUrlException`. Its `InnerException` contains the original provider exception and diagnostics. Ambiguous and unrecognized codes propagate as the original exception. For example, SQL Server error `208`, Oracle error `942`, and Snowflake error `002003` can refer to inaccessible objects. SQLite and DuckDB.NET provide a distinct code for constraint violations, while their generic parsing and preparation errors propagate unchanged.

The same behavior applies to asynchronous reads, streamed rows, and DubUrl's owned reader. Commands created and executed directly through a connection or connection lease follow the provider's exception behavior.

## Task guides

- <span id="read-a-value"></span>[Read scalar values]({{ '/docs/read-scalars/' | relative_url }}).
- <span id="read-rows"></span><span id="read-with-an-adonet-reader"></span>[Read one or many rows]({{ '/docs/read-rows/' | relative_url }}).
- <span id="reuse-a-sql-template"></span>[Use SQL templates]({{ '/docs/sql-templates/' | relative_url }}).
- <span id="when-several-commands-need-one-transaction"></span>[Reuse connections and transactions]({{ '/docs/connection-source/' | relative_url }}).
