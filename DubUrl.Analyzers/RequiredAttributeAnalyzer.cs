using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace DubUrl.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class RequiredAttributeAnalyzer : DiagnosticAnalyzer
{
    private static readonly ImmutableArray<Rule> Rules = ImmutableArray.Create<Rule>(
        new("DUB001", "DubUrl.Mapping.IDatabase", "DubUrl.Mapping.DatabaseAttribute"),
        new("DUB002", "DubUrl.Mapping.BaseMapper", "DubUrl.Mapping.BaseMapperAttribute"),
        new("DUB003", "DubUrl.Locating.OdbcDriver.BaseDriverLocator", "DubUrl.Locating.OdbcDriver.DriverAttribute"),
        new("DUB004", "DubUrl.OleDb.BaseProviderLocator", "DubUrl.Locating.BaseLocatorAttribute")
    );

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics
        => Rules.Select(rule => rule.Descriptor).ToImmutableArray();

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            foreach (var rule in Rules)
            {
                var target = start.Compilation.GetTypeByMetadataName(rule.TargetName);
                var attribute = start.Compilation.GetTypeByMetadataName(rule.AttributeName);
                if (target is null || attribute is null)
                    continue;

                start.RegisterSymbolAction(symbol => Analyze(symbol, rule.Descriptor, target, attribute), SymbolKind.NamedType);
            }
        });
    }

    private static void Analyze(SymbolAnalysisContext context, DiagnosticDescriptor descriptor,
        INamedTypeSymbol target, INamedTypeSymbol requiredAttribute)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (type.TypeKind != TypeKind.Class || type.IsAbstract || !IsPublic(type))
            return;

        var matches = target.TypeKind == TypeKind.Interface
            ? type.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, target))
            : DerivesFrom(type.BaseType, target);
        if (!matches)
            return;

        if (type.GetAttributes().Any(attribute => DerivesFrom(attribute.AttributeClass, requiredAttribute)))
            return;

        context.ReportDiagnostic(Diagnostic.Create(descriptor, type.Locations[0], type.Name, requiredAttribute.Name));
    }

    private static bool IsPublic(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.ContainingType)
            if (current.DeclaredAccessibility != Accessibility.Public)
                return false;

        return true;
    }

    private static bool DerivesFrom(INamedTypeSymbol? type, INamedTypeSymbol expected)
    {
        for (var current = type; current is not null; current = current.BaseType)
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, expected))
                return true;

        return false;
    }

    private sealed class Rule
    {
        public Rule(string id, string targetName, string attributeName)
        {
            TargetName = targetName;
            AttributeName = attributeName;
            Descriptor = new DiagnosticDescriptor(id, "Required DubUrl attribute is missing",
                "Class '{0}' must declare an attribute derived from '{1}'",
                "DubUrl", DiagnosticSeverity.Warning, isEnabledByDefault: true);
        }

        public string TargetName { get; }
        public string AttributeName { get; }
        public DiagnosticDescriptor Descriptor { get; }
    }
}
