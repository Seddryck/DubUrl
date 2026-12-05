using DubUrl.Querying.Dialects;
using NUnit.Framework;

namespace DubUrl.Testing;

public class ColumnTypeResolutionTests
{
    private static IDialect CreateDialect()
    {
        var builder = new DialectRegistryBuilder();
        builder.AddDialect<AnsiDialect>(["test"]);
        return builder.Build().Get<AnsiDialect>();
    }

    [Test]
    public void LegacyRendererAndStandardWrapperPreserveRenderingAndReportUnknown()
    {
        var dialect = CreateDialect();
        ISchemaSqlRenderer legacy = new LegacyRenderer();
        ISchemaSqlRenderer wrapper = new StandardSchemaSqlRenderer(legacy);

        foreach (var renderer in new[] { legacy, wrapper })
        {
            var resolution = renderer.ResolveColumnType(dialect, "CUSTOM", 12, 0, 0, true);
            Assert.That(resolution.SqlType, Is.EqualTo("CUSTOM(12)"));
            Assert.That(resolution.StringLength, Is.EqualTo(StringLengthEnforcement.Unknown));
            Assert.That(resolution.StringLength.GuaranteesMaximum(12, StringLengthUnit.Characters), Is.False);

            var renderingError = Assert.Throws<ArgumentException>(() => renderer.RenderColumnType(dialect, "CUSTOM", 0, 0, 0, true));
            var resolutionError = Assert.Throws<ArgumentException>(() => renderer.ResolveColumnType(dialect, "CUSTOM", 0, 0, 0, true));
            Assert.That(resolutionError!.Message, Is.EqualTo(renderingError!.Message));
        }
    }

    [Test]
    public void StandardRendererPreservesUnsupportedDimensionError()
    {
        var dialect = CreateDialect();
        var renderer = dialect.SchemaSqlRenderer;
        var renderingError = Assert.Throws<NotSupportedException>(() => renderer.RenderColumnType(dialect, "CHAR", -1, 0, 0, false));
        var resolutionError = Assert.Throws<NotSupportedException>(() => renderer.ResolveColumnType(dialect, "CHAR", -1, 0, 0, false));
        Assert.That(resolutionError!.Message, Is.EqualTo(renderingError!.Message));
    }

    [TestCase("NATIVE_TEXT", true, StringLengthUnit.Utf16CodeUnits)]
    [TestCase("VARCHAR", false, StringLengthUnit.Characters)]
    public void OptedInRendererUsesTheSelectedTypeAndReportsItsResolvedBound(string type, bool nativeType, StringLengthUnit unit)
    {
        var dialect = CreateDialect();
        ISchemaSqlRenderer renderer = new ReportingRenderer();

        // The second case represents a logical type selected after native type fallback.
        var resolution = renderer.ResolveColumnType(dialect, type, 12, 0, 0, nativeType);
        Assert.That(resolution.SqlType, Is.EqualTo($"{type}(8)"));
        Assert.That(resolution.SqlType, Is.EqualTo(renderer.RenderColumnType(dialect, type, 12, 0, 0, nativeType)));
        Assert.That(resolution.StringLength, Is.EqualTo(StringLengthEnforcement.Enforced(8, unit)));
        Assert.That(resolution.StringLength.GuaranteesMaximum(8, unit), Is.True);
        Assert.That(resolution.StringLength.GuaranteesMaximum(12, unit), Is.True);
        Assert.That(resolution.StringLength.GuaranteesMaximum(7, unit), Is.False);
        Assert.That(resolution.StringLength.GuaranteesMaximum(12, StringLengthUnit.Bytes), Is.False);
    }

    [Test]
    public void OtherOutcomesAndUnknownUnitsDoNotGuaranteeAMaximum()
    {
        Assert.That(StringLengthEnforcement.Unbounded.GuaranteesMaximum(12, StringLengthUnit.Characters), Is.False);
        var unenforced = StringLengthEnforcement.DeclaredButUnenforced(12, StringLengthUnit.Characters);
        Assert.That(unenforced.Kind, Is.EqualTo(StringLengthEnforcementKind.DeclaredButUnenforced));
        Assert.That(unenforced.Length, Is.EqualTo(12));
        Assert.That(unenforced.GuaranteesMaximum(12, StringLengthUnit.Characters), Is.False);
        Assert.That(StringLengthEnforcement.Enforced(8, StringLengthUnit.Unknown).GuaranteesMaximum(12, StringLengthUnit.Unknown), Is.False);
        const long byteLimit = 4_294_967_295;
        Assert.That(StringLengthEnforcement.Enforced(byteLimit, StringLengthUnit.Bytes)
            .GuaranteesMaximum(byteLimit, StringLengthUnit.Bytes), Is.True);
    }

    private sealed class LegacyRenderer : ISchemaSqlRenderer
    {
        public string RenderColumnType(IDialect dialect, string type, int? length, int precision, int scale, bool nativeType)
            => length <= 0 ? throw new ArgumentException("The length must be positive.", nameof(length)) : $"{type}({length})";

        public string RenderIdentity(IDialect dialect, string type, long seed, long increment) => throw new NotSupportedException();
        public string RenderGenerated(IDialect dialect, string type, string expression, bool stored) => throw new NotSupportedException();
        public string RenderRegex(IDialect dialect, string expression, string pattern) => throw new NotSupportedException();
        public string RenderObjectName(IDialect dialect, string? catalog, string? database, string? schema, string name) => throw new NotSupportedException();
        public bool RenderForeignKeysInline(IDialect dialect) => false;
    }

    private sealed class ReportingRenderer : StandardSchemaSqlRenderer
    {
        public override string RenderColumnType(IDialect dialect, string type, int? length, int precision, int scale, bool nativeType)
            => ResolveColumnType(dialect, type, length, precision, scale, nativeType).SqlType;

        public override ColumnTypeResolution ResolveColumnType(IDialect dialect, string type, int? length, int precision, int scale, bool nativeType)
        {
            var maximum = Math.Min(length ?? 8, 8);
            var sql = base.RenderColumnType(dialect, type, maximum, precision, scale, nativeType);
            var unit = nativeType ? StringLengthUnit.Utf16CodeUnits : StringLengthUnit.Characters;
            return new(sql, StringLengthEnforcement.Enforced(maximum, unit));
        }
    }
}
