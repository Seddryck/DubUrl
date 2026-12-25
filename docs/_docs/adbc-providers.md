---
title: ADBC providers
subtitle: Use Arrow-native batches or ADO.NET rows through Arrow Database Connectivity
tags: [connection, adbc, duckdb]
---

Install the optional integration package:

```bash
dotnet add package DubUrl.Provider.DuckDb.Adbc
```

Install a native DuckDB library for your operating system and process architecture
and make it discoverable through an ADBC driver manifest, the ADBC registry on
Windows, or `ADBC_DRIVER_PATH`. The package includes the DuckDB family mapping and
reusable `DubUrl.Adbc` adapter. The default catalog discovers its singleton factory
automatically from application dependencies; native loading waits until Open.
Explicit registration is also supported, before creating a URL or registry:

```csharp
using System.Data.Common;
using DubUrl;
using DubUrl.Adbc;
using DubUrl.Provider.DuckDb.Adbc;

DbProviderFactories.RegisterFactory(
    "DubUrl.Provider.DuckDb.Adbc",
    DuckdbAdbcFactory.Instance);

using var connection = new ConnectionUrl("adbc+duckdb:///customer.db").Open();
using var command = connection.CreateCommand();
command.CommandText = "SELECT * FROM Customer";
using var reader = command.ExecuteReader();
while (reader.Read())
{
    // Consume ordinary ADO.NET rows.
}
```

The ADO.NET reader supports Dapper's `SequentialAccess` and `SingleResult` hints.
It reads one Arrow batch at a time and allows access to any column in the current
row. `SingleRow` returns at most one row, `SchemaOnly` exposes the result schema
without reading batches, and `CloseConnection` closes the connection when the
reader closes. `KeyInfo` is unsupported.

Existing query methods work with the same URL:

```csharp
var database = new DatabaseUrl("adbc+duckdb:///customer.db");
var count = database.ReadScalar<long>("SELECT COUNT(*) FROM Customer");
var countAsync = await database.ReadScalarAsync<long>("SELECT COUNT(*) FROM Customer");
```

DuckDB is the first supported ADBC URL mapping. `adbc+duck` is also accepted,
as is the reversed order `duckdb+adbc`; schemes are case insensitive.
`adbc+duckdb://` and `adbc+duckdb://memory` open an in-memory database.
File paths follow the existing DuckDB URL and configured root-path rules.
The resolved connection string uses ADBC's `path` option; query options such as
`?access_mode=read_only` are passed as database options. Driver paths and entry
points come from discovery or explicit registration, not from URL options.

### Binding parameters

Add parameters in placeholder order and assign their types and values before
executing the command. DubUrl prepares the underlying statement before binding
and reuses it when values change. Drivers that report preparation as unsupported
can bind directly. Parameterless queries skip this step.

If you call `Prepare()` explicitly, the Apache client populates the parameter
collection from the driver's schema. Assign values to those parameters before
executing the command.

### Selecting an ADBC driver implementation

Providers that register multiple ADBC driver implementations can expose driver
identifiers as scheme hints. A registered `adbc+database+driver-id` alias
selects that implementation, and `adbc+database` selects the provider's default.
Identifiers are case-insensitive. Unknown or unavailable explicit selections
raise an error. The `+tls` modifier uses the selected implementation's verified
TLS capability.

When authoring a provider module, register each implementation with its own
`ProviderRegistration` and factory, mapper, and capabilities. Include the
unqualified alias on the default driver's registration.

### Automatic driver discovery

`DuckdbAdbcFactory.Instance` performs discovery when a connection or Arrow-native
session opens. Registering the singleton, constructing URLs, and calling
`ConnectionUrl.Connect()` do not load a driver. Each open receives its own driver
with the same ownership and cleanup behavior as an explicitly configured factory.
The platform loader retains successfully loaded native modules for the lifetime
of the process. This keeps runtime threads in drivers such as Go Flight SQL safe
between discovery and use. A failed lookup can be retried on the next open.

Discovery uses the standard ADBC locations in this order:

1. Directories in `ADBC_DRIVER_PATH`, in list order (`;` on Windows, `:` on Unix).
   Use fully qualified directories; empty and relative entries are ignored.
2. User configuration. On Windows, the read-only lookup checks
   `HKEY_CURRENT_USER\SOFTWARE\ADBC\Drivers\duckdb`, then
   `%LOCALAPPDATA%\ADBC\Drivers`. On Linux it checks
   `$XDG_CONFIG_HOME/adbc/drivers`, falling back to `~/.config/adbc/drivers` when
   `XDG_CONFIG_HOME` is unset or not absolute. On macOS it checks
   `~/Library/Application Support/ADBC/Drivers`.
3. System configuration. On Windows it checks
   `HKEY_LOCAL_MACHINE\SOFTWARE\ADBC\Drivers\duckdb` in the current process's
   registry view. On Linux it checks `/etc/adbc/drivers`; on macOS,
   `/Library/Application Support/ADBC/Drivers`.
4. Native-library directories in `PATH` on Windows, `LD_LIBRARY_PATH` on Linux,
   or `DYLD_LIBRARY_PATH` on macOS, followed by the .NET native loader's lookup
   for application native assets and operating-system library locations. Empty
   and relative path entries are ignored.

Within a directory, `duckdb.toml` takes precedence over a bare DuckDB library
(`duckdb.dll` on Windows, `libduckdb.so` on Linux, `libduckdb.dylib` on macOS).
Manifest loading uses Apache's C# ADBC driver manager. DubUrl supplies the standard
lookup steps that its current C# implementation does not cover, including Windows
registry entries and Linux's `XDG_CONFIG_HOME`.

An installer can provide `duckdb.toml` in one of these directories. For example:

```toml
manifest_version = 1

[Driver]
shared = 'C:\drivers\duckdb.dll'
entrypoint = 'duckdb_adbc_init'
```

Use your platform's library path in `shared`. Apache's manifest loader also
supports platform-specific `[Driver.shared]` entries and manifest-relative paths.
The manifest's `entrypoint`, or the Windows registry's `entrypoint` value, takes
precedence over DuckDB's known default `duckdb_adbc_init`. For a manifest without
an entry point or a bare library, DubUrl supplies that default. Registry entries
use the `driver` value for the fully qualified native library path.

A selected manifest or library that fails to load causes an error; discovery does
not silently choose a lower-priority installation. Errors name the mechanisms
searched, describe configuration steps, and omit raw manifest and loader messages
that might contain sensitive values. ODBC registration and unixODBC are separate
from ADBC discovery. See the [ADBC discovery specification](https://arrow.apache.org/adbc/24/format/driver_manifests.html).

### Reusable discovery for provider authors

`DubUrl.Adbc` exposes `AdbcDriverDiscovery` for provider packages implementing their
own URL mappings and factory. Configure the ADBC driver identifier, ordered native
library filenames for each platform, and an optional default entry point. For example,
a DuckDB provider can create its factory using the shared discovery implementation:

```csharp
using DubUrl.Adbc;

public sealed class DuckdbAdbcFactory : AdbcProviderFactory
{
    public static readonly DuckdbAdbcFactory Instance = new();

    private DuckdbAdbcFactory() : base(new AdbcDriverDiscovery(
        "duckdb",
        windowsLibraryNames: ["duckdb.dll"],
        linuxLibraryNames: ["libduckdb.so", "duckdb.so"],
        macOsLibraryNames: ["libduckdb.dylib", "duckdb.dylib", "libduckdb.so", "duckdb.so"],
        defaultEntryPoint: "duckdb_adbc_init",
        assembly: typeof(DuckdbAdbcFactory).Assembly).Load) { }
}
```

The identifier selects `<driverName>.toml` and the corresponding Windows ADBC
registry key. File names are searched in their configured order after checking the
manifest in each directory. An empty filename list enables manifest discovery on
that platform without bare-library candidates. When `defaultEntryPoint` is null,
Apache's entry-point convention applies if the manifest or registry has no entry
point. Supply the provider assembly so the native loader can also resolve provider
runtime assets.

Each invocation of `Load` discovers a fresh driver using current configuration.
The owning connection or session releases the driver. For direct
use of `AdbcDriverDiscovery.Load()`, the caller owns the returned driver. Explicit
registration using `AdbcProviderFactory.FromNative` remains available.

### Explicit driver override

To select a specific library or initialization symbol, register an explicit
factory instead. This bypasses discovery and preserves the existing API:

```csharp
DbProviderFactories.RegisterFactory(
    "DubUrl.Provider.DuckDb.Adbc",
    AdbcProviderFactory.FromNative(@"C:\drivers\duckdb.dll", "duckdb_adbc_init"));
```

The factory loads a driver when a connection opens. Closing or disposing the
connection releases its native connection, database, and driver. Dispose readers
and commands before their connection. `CommandBehavior.CloseConnection` also
closes the owning connection. `DatabaseUrl` manages these resources for each query.

For a managed driver, construct `AdbcProviderFactory` with a delegate that creates
a fresh `Apache.Arrow.Adbc.AdbcDriver` for each opened connection. The connection
owns and disposes that driver; do not return a shared driver instance.

### Arrow results from DatabaseUrl

Use `QueryAsync` on an ADBC URL when the caller can process Arrow batches. The `DubUrl.Adbc` extensions expose the driver's schema and batches through the common query result.

```csharp
using DubUrl;
using DubUrl.Adbc;

await using var database = new DatabaseUrl("adbc+duckdb:///customer.db");
await using var result = await database.QueryAsync("SELECT id, name FROM Customer", cancellationToken);
var schema = result.GetArrowSchema();
using var stream = result.AsArrowStream();
while (await stream.ReadNextRecordBatchAsync(cancellationToken) is { } batch)
{
    using (batch)
    {
        // Process the Arrow columns.
    }
}
```

If the caller always needs Arrow, use `using var stream = await database.ExecuteArrowStreamAsync(sql, cancellationToken);` to transfer ownership directly to the stream. Disposing either the result or the stream releases the execution, including after an early exit. A batch read that fails or observes cancellation also releases the execution. The caller owns batches already returned.

For a streaming `IDataReader` on the same ADBC URL, request `QueryRepresentation.DataReader` before execution. See [DatabaseUrl API]({{ '/docs/class-databaseUrl/' | relative_url }}) for the capability matrix and row migration example.

### Reading map values with ADO.NET

An Arrow map column is exposed by the ADO.NET reader as an ordered
`IReadOnlyList<KeyValuePair<object, object?>>`. Keys and values retain their
adapted CLR types. Entries with duplicate keys retain their original order.
A null map returns `DBNull.Value`; a present map with no entries returns an
empty list. Null values within a map are represented by `null`.

```csharp
if (!reader.IsDBNull(ordinal))
{
    var entries = (IReadOnlyList<KeyValuePair<object, object?>>)reader.GetValue(ordinal);
    foreach (var entry in entries)
        Console.WriteLine($"{entry.Key}: {entry.Value}");
}
```

Map entries are materialized only for the requested row and remain available
when the reader advances or closes. Nested maps use the same representation,
list values within a map become read-only lists of values, and struct values
within a map become ordered read-only lists of named fields. Struct columns
containing maps use the same ordered field representation so nested maps and
duplicate keys remain accessible. The column's Arrow type name remains `map`
(or `struct` for a containing struct column). The native Arrow representation
continues to expose the original `MapArray` without row adaptation.

### Direct ADBC sessions

Choose `AdbcConnectionUrl` when downstream code processes Arrow columns, buffers,
or batches. It uses the same driver registration, URL mappings, database options,
and configured root paths as the ADO.NET integration. It returns an owning
`AdbcSession` whose `Connection` is an `Apache.Arrow.Adbc.AdbcConnection`.

```csharp
using Apache.Arrow;
using DubUrl.Adbc;
using DubUrl.Provider.DuckDb.Adbc;

using var session = new AdbcConnectionUrl("adbc+duckdb:///customer.db").Open();
using var statement = session.Connection.CreateStatement();
statement.SqlQuery = "SELECT id, name FROM Customer";

var result = statement.ExecuteQuery();
using var stream = result.Stream!;
while (await stream.ReadNextRecordBatchAsync(cancellationToken) is { } batch)
{
    using (batch)
    {
        var ids = (Int64Array)batch.Column(0); // Assumes id is BIGINT.
        var names = (StringArray)batch.Column(1);
        // Process the typed columns or pass the batch to an Arrow consumer.
    }
}
```

`cancellationToken` is a caller-supplied `CancellationToken`. Reads are incremental:
DubUrl does not collect the result or convert it into row objects. The stream's
`Schema` and each `RecordBatch` are Apache Arrow objects returned by the driver.
Empty results still expose their schema; a driver may emit zero-length batches.
Arrow validity bitmaps preserve null values. Zero-copy behavior depends on the
driver and downstream operations; exposing Arrow batches alone does not guarantee it.

The caller owns each statement, result stream, and fetched batch. Dispose each
batch before fetching more when it is no longer needed. Keep the statement and
session alive until consumption finishes. `session.Connection` is borrowed;
do not dispose it separately. Dispose in this order: batches, stream, statement,
then session. Session disposal releases the connection, database, and driver, and
is idempotent. Sessions are not thread safe.

Use `using` scopes as above so query failures, batch-read failures, cancellation,
and an early `break` release all acquired resources. Failed opens clean up the
driver and any database already created. Cancellation is passed directly to the
Apache stream; how promptly it interrupts a read depends on the driver. Opening
a session with `Open()` is synchronous. Disposing a session does not automatically
dispose caller-owned statements, streams, or batches, so do not dispose it early.

For a custom registry, pass it to `new AdbcConnectionUrl(url, registry)`; this
uses the same `ISchemeRegistry` contract as `ConnectionUrl`. Its resolved factory
must be an `AdbcProviderFactory`. Both API paths share the factory's driver
configuration, including `DuckdbAdbcFactory.Instance` discovery or an explicit
`AdbcProviderFactory.FromNative(...)` override.

### Arrow ingestion on an open session

A provider may register Arrow ingestion on the driver selected by the URL. An
open session exposes that registration's `ArrowBulkCopyCapability`. Check
`Support.SupportsOpenSession` and `Support.SupportsMode` before using this API.

The following example assumes a connector that supports session-based create
and a caller-provided Arrow stream named `source`. The table can be queried
through the same session after ingestion, including for embedded databases.

```csharp
using DubUrl.Adbc;

using var session = new AdbcConnectionUrl(destinationUrl).Open();
var capability = session.ArrowBulkCopyCapability;
if (capability?.Support is { SupportsOpenSession: true } support
    && support.SupportsMode(ArrowBulkCopyMode.Create))
{
    await session.BulkCopyArrowAsync(source,
        new ArrowBulkCopyDestination("orders"),
        new ArrowBulkCopyOptions(ArrowBulkCopyMode.Create),
        cancellationToken);

    using var statement = session.Connection.CreateStatement();
    statement.SqlQuery = "SELECT * FROM orders";
    using var results = statement.ExecuteQuery().Stream!;
    // Consume the Arrow results before disposing the session.
}
```

The destination table, optional schema and optional catalog are separate
identifiers. The default mode is `Append` (write to an existing table).
`Create` creates a table, `Replace` replaces its contents and schema according
to the driver's ingestion semantics, and `CreateOrAppend` creates a missing
table or appends to an existing one. The provider reports which modes,
identifiers and explicit column mappings it supports. It validates destination
specific rules, including column names and types, before reading when possible.

Existing `ConnectionUrl.BulkCopyArrowAsync("orders", source)` calls continue
to append using the registered provider. The URL overload accepting an
`ArrowBulkCopyDestination` and `ArrowBulkCopyOptions` also supports explicit
options where qualified. If the registration requires an existing session
(`SupportsUrl == false`), both URL overloads throw before opening a database
or consuming the stream. The existing DuckDB Arrow provider exposes its
original URL-based append capability until it opts into session ingestion.

The caller retains ownership of the session and source stream. The provider
releases each acquired batch and statement, including after cancellation or
failure, before the task completes. The caller must dispose the stream when
finished. Consume batches sequentially and use the session for one operation
at a time. Cancellation is cooperative; the URL-based path opens the native
session synchronously and checks cancellation before and after that open.
A failure can leave partial writes and a partially consumed stream. Transaction
semantics are driver-specific and there is no automatic retry.

For an existing `IDataReader`, `ArrowDataReaderStream` is a reusable typed
adapter in `DubUrl.Adbc`. Construct it with an explicit Arrow schema whose
fields match the reader's columns by name and ordinal, and a positive batch
size (default 4096 rows). The adapter handles scalar Boolean, signed and
unsigned integer, floating-point, string, binary, Decimal128, Date32,
timestamp, and Time32/Time64 values. The provider chooses compatible schema
types and temporal units. Use UTC DateTime or DateTimeOffset for zoned
timestamps. An unspecified DateTime is accepted for timezone-free timestamps.
Unsupported Arrow types are rejected before reading. Incompatible values or
nulls in non-nullable fields fail during conversion.
The adapter leaves the reader open, produces at most one bounded batch per
read, and the consumer owns returned batches. It reads asynchronously for
`DbDataReader` and cooperatively for synchronous `IDataReader`.

### Choosing an API

Use `DatabaseUrl.QueryAsync` for URL-based query execution with a choice of result
representation. It shares command provisioning and connection ownership with
the row-oriented APIs. Use `AdbcConnectionUrl` when you need direct control over
Apache ADBC statements and sessions. Provider capabilities, including schema
metadata and transactions, depend on the Apache client and selected driver.
The `duckdb://` and `odbc+duckdb://` mappings use their respective row providers.

The `duckdb-adbc` connector archive exposes the same mapping and singleton factory.
It contains managed dependencies only; native DuckDB installation remains a prerequisite.
The factory invariant and assembly are both `DubUrl.Provider.DuckDb.Adbc`. Explicit
registrations take precedence over automatic discovery. Call
`DubUrl.Mapping.DefaultRegistry.Refresh()` after changing a cached factory registration.

Arrow-native applications must use the same `DubUrl.Adbc` and Apache Arrow API
assembly versions as their installed connector. The adapter declares these public
API dependencies to the connector loader so sessions, connections, streams, and
batches retain their host type identities. Driver implementation dependencies
remain isolated; mismatched API versions are not silently substituted.
