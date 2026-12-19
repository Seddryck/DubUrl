using DubUrl.Mapping;
using DubUrl.Parsing;
using DubUrl.Querying.Dialects;
using DubUrl.Querying.Parametrizing;
using Moq;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;

namespace DubUrl.Testing;

internal static class ConnectionSourceFixture
{
    internal sealed class TestConnection : DbConnection
    {
        private ConnectionState _state;
        public int Opens { get; private set; }
        public int Disposals { get; private set; }
        public bool FailOpen { get; set; }
        public bool FailDispose { get; set; }
        [AllowNull] public override string ConnectionString { get; set; } = "";
        public override string Database => "test";
        public override string DataSource => "test";
        public override string ServerVersion => "1";
        public override ConnectionState State => _state;
        public void Break() => _state = ConnectionState.Broken;
        public override void ChangeDatabase(string databaseName) { }
        public override void Close() => _state = ConnectionState.Closed;
        public override void Open()
        {
            Opens++;
            if (FailOpen) throw new InvalidOperationException("Open failed.");
            _state = ConnectionState.Open;
        }
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();
        protected override DbCommand CreateDbCommand() => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (!disposing) return;
            Disposals++;
            Close();
            if (FailDispose) throw new InvalidOperationException("Dispose failed.");
        }
    }

    internal static ConnectionSourceUrl CreateUrl(Func<DbConnection> create, bool nativeDataSource = true)
    {
        var factory = new Mock<DbProviderFactory> { CallBase = true };
        factory.Setup(x => x.CreateConnection()).Returns(create);
        if (!nativeDataSource)
            factory.Setup(x => x.CreateDataSource(It.IsAny<string>())).Throws<NotSupportedException>();
        var registry = new Mock<ISchemeRegistry>();
        registry.Setup(x => x.Resolve(It.IsAny<ConnectionUri>())).Returns(new ResolvedConnection(
            "", Mock.Of<IDialect>(), Mock.Of<IConnectivity>(), Mock.Of<IParametrizer>(), factory.Object));
        return new ConnectionSourceUrl("test://localhost", registry.Object);
    }
}
