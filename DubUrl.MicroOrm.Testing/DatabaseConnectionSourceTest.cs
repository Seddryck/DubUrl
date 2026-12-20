using System.Data.Common;
using DubUrl.Querying;
using DubUrl.Testing;
using Moq;
using Moq.Protected;
using NUnit.Framework;

namespace DubUrl.MicroOrm.Testing;

public class DatabaseConnectionSourceTest
{
    public sealed class Row { public int Value { get; set; } }

    [Test]
    public void ExistingConstructor_KeepsProviderManagedBehaviorForDuckDb()
    {
        DbProviderFactories.RegisterFactory("DuckDB.NET.Data", DuckDB.NET.Data.DuckDBClientFactory.Instance);
        var factory = new ConnectionUrlFactory(DubUrl.Mapping.DefaultRegistry.Get());
        using var database = new DatabaseUrl(factory.Instantiate("duckdb://memory"), new(), new ReflectionCache(), NullQueryLogger.Instance);
        using (database.ExecuteReader("CREATE TABLE connection_default_test (value INTEGER)")) { }
        var tables = database.ReadScalar("SELECT COUNT(*) FROM information_schema.tables WHERE table_name = 'connection_default_test'");
        Assert.That(Convert.ToInt32(tables), Is.Zero);
    }

    [Test]
    public async Task MicroOrm_SyncAndAsyncStreamingReleaseLeasesOnEarlyExit()
    {
        using var rig = new QueryConnectionRig();
        using var database = new DubUrl.MicroOrm.DatabaseUrl(rig.Source, rig.Provisioners.Object, new ReflectionCache(), NullQueryLogger.Instance);
        foreach (var _ in database.ReadMultiple<Row>("SELECT 42")) break;
        await foreach (var _ in database.ReadMultipleAsync<Row>("SELECT 42")) break;
        Assert.That(rig.Opens, Is.EqualTo(1));
        await using var lease = await rig.Source.AcquireAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        rig.Readers[0].Protected().Verify("Dispose", Times.Once(), ItExpr.IsAny<bool>());
        rig.Readers[1].Verify(r => r.DisposeAsync(), Times.Once);
    }
}
