using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using NUnit.Framework;

namespace DubUrl.Analyzers.Testing;

public class QueryCatalogGeneratorTest
{
    [TestCase("parameters: [broken", "DUB010")]
    [TestCase("parameters: {id: {type: Unsupported}}", "DUB010")]
    [TestCase("parameters: {id: {type: Int32, size: 2}}", "DUB010")]
    [TestCase("parameters: {amount: {type: Decimal, precision: 2, scale: 3}}", "DUB010")]
    [TestCase("parameters: {id: {type: Int32, direction: Invalid}}", "DUB010")]
    [TestCase("parameters: {id: {type: Int32, nullable: maybe}}", "DUB010")]
    [TestCase("parameters: {id: {type: Int32, typo: value}}", "DUB010")]
    public void InvalidMetadataReportsError(string yaml, string id)
    {
        var result = Generate(new File("Queries/Lookup.sql", "Example.Queries.Lookup.sql"),
            new File("Queries/Lookup.yaml", contract: yaml));
        Assert.That(result.Diagnostics.Select(d => d.Id), Is.EqualTo(new[] { id }));
        Assert.That(result.Diagnostics[0].Location.GetLineSpan().Path, Does.EndWith("Lookup.yaml"));
    }

    [Test]
    public void ConflictingCatalogMembersReportError()
    {
        var result = Generate(new File("First/Lookup.sql", "Example.First.Lookup.sql"),
            new File("Second/Lookup.sql", "Example.Second.Lookup.sql"));
        Assert.That(result.Diagnostics.Select(d => d.Id), Is.All.EqualTo("DUB012"));
        Assert.That(result.Diagnostics, Has.Length.EqualTo(2));
    }

    [Test]
    public void ContractUsesOneMethodAcrossVariants()
    {
        var result = Generate(new File("Queries/Lookup.sql", "Example.Queries.Lookup.sql"),
            new File("Queries/Lookup.pgsql.sql", "Example.Queries.Lookup.pgsql.sql"),
            new File("Queries/Lookup.yaml", contract: "parameters: {id: {type: Int32, nullable: true}}"));
        Assert.That(result.Diagnostics, Is.Empty);
        var source = result.GeneratedTrees.Single().GetText().ToString();
        Assert.That(source, Does.Contain("@Lookup(int? @id)"));
        Assert.That(source, Does.Contain("Example.Queries.Lookup"));
        Assert.That(source, Does.Contain("DubUrlParameterInt"));
    }

    private static GeneratorDriverRunResult Generate(params File[] files)
    {
        var compilation = CSharpCompilation.Create("Example");
        var driver = CSharpGeneratorDriver.Create(
            generators: [new QueryCatalogGenerator().AsSourceGenerator()],
            additionalTexts: files,
            optionsProvider: new OptionsProvider());
        return driver.RunGenerators(compilation).GetRunResult();
    }

    private sealed class File(string path, string? resource = null, string? contract = null) : AdditionalText
    {
        public override string Path => path;
        public string? Resource { get; } = resource;
        public string? Contract { get; } = contract;
        public override SourceText GetText(CancellationToken cancellationToken = default)
            => SourceText.From(Contract ?? "");
    }

    private sealed class OptionsProvider : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new Options(new()
        {
            ["build_property.RootNamespace"] = "Example"
        });

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => new Options(new());
        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile)
        {
            var file = (File)textFile;
            var options = new Dictionary<string, string>();
            if (file.Resource is not null) options.Add("build_metadata.AdditionalFiles.DubUrlQueryResourceName", file.Resource);
            if (file.Contract is not null) options.Add("build_metadata.AdditionalFiles.DubUrlQueryContract", "true");
            return new Options(options);
        }
    }

    private sealed class Options(Dictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, out string value) => values.TryGetValue(key, out value!);
    }
}
