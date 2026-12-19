using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using NUnit.Framework;

namespace DubUrl.Analyzers.Testing;

public class RequiredAttributeAnalyzerTest
{
    private const string Contracts = """
        namespace DubUrl.Mapping
        {
            public interface IDatabase { }
            public class DatabaseAttribute : System.Attribute { }
            public class DatabaseAttribute<T> : DatabaseAttribute { }
            public abstract class BaseMapper { }
            public class BaseMapperAttribute : System.Attribute { }
            public class WrapperMapperAttribute<T> : BaseMapperAttribute { }
        }
        namespace DubUrl.Locating.OdbcDriver
        {
            public abstract class BaseDriverLocator { }
            public class DriverAttribute : System.Attribute { }
            public class DriverAttribute<T> : DriverAttribute { }
        }
        namespace DubUrl.Locating
        {
            public class BaseLocatorAttribute : System.Attribute { }
        }
        namespace DubUrl.Provider.Odbc.Drivers.Discovery
        {
            public abstract class BaseDriverLocator { }
            public class DriverAttribute : System.Attribute { }
            public class DriverAttribute<T> : DriverAttribute { }
        }
        namespace DubUrl.OleDb
        {
            public abstract class BaseProviderLocator { }
            public class AlternativeProviderAttribute<T> : DubUrl.Locating.BaseLocatorAttribute { }
        }
        """;

    [TestCase("public class Missing : DubUrl.Mapping.IDatabase {}", "DUB001")]
    [TestCase("public class Missing : DubUrl.Mapping.BaseMapper {}", "DUB002")]
    [TestCase("public class Missing : DubUrl.Locating.OdbcDriver.BaseDriverLocator {}", "DUB003")]
    [TestCase("public class Missing : DubUrl.Provider.Odbc.Drivers.Discovery.BaseDriverLocator {}", "DUB003")]
    [TestCase("public class Missing : DubUrl.OleDb.BaseProviderLocator {}", "DUB004")]
    [TestCase("public abstract class Parent : DubUrl.Mapping.IDatabase {} public class Missing : Parent {}", "DUB001")]
    [TestCase("[DubUrl.Mapping.Database<int>] public abstract class Parent : DubUrl.Mapping.IDatabase {} public class Missing : Parent {}", "DUB001")]
    [TestCase("public class Outer { public class Missing : DubUrl.Mapping.IDatabase {} }", "DUB001")]
    [TestCase("[System.Obsolete] public class Missing : DubUrl.Mapping.IDatabase {}", "DUB001")]
    [TestCase("public class DatabaseAttribute : System.Attribute {} [Database] public class Missing : DubUrl.Mapping.IDatabase {}", "DUB001")]
    public async Task MissingAttributeReportsWarning(string declaration, string expectedId)
    {
        var diagnostics = await Analyze(declaration);
        Assert.That(diagnostics, Has.Length.EqualTo(1));
        Assert.That(diagnostics[0].Id, Is.EqualTo(expectedId));
        Assert.That(diagnostics[0].Severity, Is.EqualTo(DiagnosticSeverity.Warning));
        Assert.That(diagnostics[0].Location.SourceTree!.GetText().ToString(diagnostics[0].Location.SourceSpan), Is.EqualTo("Missing"));
    }

    [TestCase("[DubUrl.Mapping.Database] public class Valid : DubUrl.Mapping.IDatabase {}")]
    [TestCase("[DubUrl.Mapping.Database<int>] public class Valid : DubUrl.Mapping.IDatabase {}")]
    [TestCase("public partial class Valid : DubUrl.Mapping.IDatabase {} [DubUrl.Mapping.Database<int>] public partial class Valid {}")]
    [TestCase("public interface IChild : DubUrl.Mapping.IDatabase {} [DubUrl.Mapping.Database<int>] public class Valid : IChild {}")]
    [TestCase("[DubUrl.Mapping.WrapperMapper<int>] public class Valid : DubUrl.Mapping.BaseMapper {}")]
    [TestCase("[DubUrl.Locating.OdbcDriver.Driver<int>] public class Valid : DubUrl.Locating.OdbcDriver.BaseDriverLocator {}")]
    [TestCase("[DubUrl.Provider.Odbc.Drivers.Discovery.Driver<int>] public class Valid : DubUrl.Provider.Odbc.Drivers.Discovery.BaseDriverLocator {}")]
    [TestCase("[DubUrl.OleDb.AlternativeProvider<int>] public class Valid : DubUrl.OleDb.BaseProviderLocator {}")]
    [TestCase("public abstract class Valid : DubUrl.Mapping.IDatabase {}")]
    [TestCase("internal class Valid : DubUrl.Mapping.BaseMapper {}")]
    [TestCase("internal class Outer { public class Valid : DubUrl.Mapping.IDatabase {} }")]
    [TestCase("public class Outer { private class Valid : DubUrl.Mapping.IDatabase {} }")]
    [TestCase("public class IDatabase {} public class Valid : IDatabase {}")]
    [TestCase("public class Valid {}")]
    public async Task ValidDeclarationDoesNotReportWarning(string declaration)
        => Assert.That(await Analyze(declaration), Is.Empty);

    [Test]
    public async Task MissingContractTypesDoNotReportWarning()
        => Assert.That(await Analyze("public class Unrelated {}", includeContracts: false), Is.Empty);

    private static async Task<ImmutableArray<Diagnostic>> Analyze(string declaration, bool includeContracts = true)
    {
        var options = new CSharpParseOptions(LanguageVersion.CSharp12);
        var trees = new[] { CSharpSyntaxTree.ParseText(includeContracts ? Contracts : "", options),
            CSharpSyntaxTree.ParseText(declaration, options) };
        var compilation = CSharpCompilation.Create("Test", trees,
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.That(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error), Is.Empty);
        return await compilation.WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new RequiredAttributeAnalyzer()))
            .GetAnalyzerDiagnosticsAsync();
    }
}
