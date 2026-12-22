using Microsoft.CodeAnalysis.CSharp;
using System.Data;
using YamlDotNet.RepresentationModel;

namespace DubUrl.Analyzers;

internal sealed class QueryContract
{
    internal sealed class Parameter
    {
        public string Name { get; set; } = "";
        public string ClrType { get; set; } = "";
        public string ParameterClass { get; set; } = "";
        public bool Nullable { get; set; }
        public string Direction { get; set; } = "Input";
        public string ConstructorMetadata { get; set; } = "";
        public bool HasInput => Direction is "Input" or "InputOutput";
        public string ArgumentName => "@" + Name;
    }

    private static readonly Dictionary<string, (string ClrType, string ParameterClass)> Types =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["Boolean"] = ("bool", "Boolean"),
            ["SByte"] = ("sbyte", "TinyInt"),
            ["Int16"] = ("short", "SmallInt"),
            ["Int32"] = ("int", "Int"),
            ["Int64"] = ("long", "BigInt"),
            ["Single"] = ("float", "Single"),
            ["Double"] = ("double", "Double"),
            ["Decimal"] = ("decimal", "Decimal"),
            ["Currency"] = ("decimal", "Currency"),
            ["Guid"] = ("global::System.Guid", "Guid"),
            ["AnsiString"] = ("string", "StringAnsi"),
            ["AnsiStringFixedLength"] = ("string", "StringAnsiFixedLength"),
            ["String"] = ("string", "StringUnicode"),
            ["StringFixedLength"] = ("string", "StringUnicodeFixedLength"),
            ["DateTime"] = ("global::System.DateTime", "DateTime"),
            ["DateTime2"] = ("global::System.DateTime", "DateTimeHighPrecision"),
            ["DateTimeOffset"] = ("global::System.DateTimeOffset", "DateTimeOffset"),
            ["Date"] = ("global::System.DateOnly", "Date"),
            ["Time"] = ("global::System.TimeOnly", "Time"),
            ["Binary"] = ("byte[]", "Binary"),
            ["Object"] = ("object", "Object")
        };

    public static List<Parameter> Parse(string content)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(content));
        if (stream.Documents.Count != 1)
            throw new FormatException("Expected one YAML document.");
        var root = Mapping(stream.Documents[0].RootNode, "query contract");
        var fields = Fields(root, "parameters");
        if (!fields.TryGetValue("parameters", out var parameters))
            throw new FormatException("Expected a parameters mapping.");

        var result = new List<Parameter>();
        foreach (var entry in Mapping(parameters, "parameters").Children)
        {
            var name = Scalar(entry.Key);
            if (!IsIdentifier(name))
                throw new FormatException($"Invalid parameter name '{name}'.");
            result.Add(ParseParameter(name, Mapping(entry.Value, name)));
        }
        return result;
    }

    internal static bool IsIdentifier(string name)
        => !name.StartsWith("@", StringComparison.Ordinal) && (SyntaxFacts.IsValidIdentifier(name) || SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None);

    private static Parameter ParseParameter(string name, YamlMappingNode node)
    {
        var fields = Fields(node, "type", "nullable", "size", "precision", "scale", "direction");
        var type = Read(fields, "type") ?? throw new FormatException($"Parameter '{name}' requires a type.");
        if (!Types.TryGetValue(type, out var mapping))
            throw new FormatException($"Parameter '{name}' has unsupported DbType '{type}'.");

        var parameter = new Parameter { Name = name, ClrType = mapping.ClrType, ParameterClass = mapping.ParameterClass };
        var nullable = Read(fields, "nullable");
        if (nullable is not null)
        {
            if (!bool.TryParse(nullable, out var parsed))
                throw new FormatException($"Parameter '{name}' has invalid nullability.");
            parameter.Nullable = parsed;
        }

        var direction = Read(fields, "direction") ?? "Input";
        if (!Enum.TryParse<ParameterDirection>(direction, true, out var parsedDirection)
            || !Enum.IsDefined(typeof(ParameterDirection), parsedDirection)
            || !string.Equals(direction, parsedDirection.ToString(), StringComparison.OrdinalIgnoreCase))
            throw new FormatException($"Parameter '{name}' has invalid direction '{direction}'.");
        parameter.Direction = parsedDirection.ToString();

        var size = Integer(fields, "size", 1, int.MaxValue);
        var precision = Integer(fields, "precision", 1, byte.MaxValue);
        var scale = Integer(fields, "scale", 0, byte.MaxValue);
        var fixedSize = mapping.ParameterClass.EndsWith("FixedLength", StringComparison.Ordinal);
        var sizable = mapping.ParameterClass.StartsWith("String", StringComparison.Ordinal) || mapping.ParameterClass == "Binary";
        if (fixedSize && !size.HasValue)
            throw new FormatException($"Parameter '{name}' requires a size.");
        if (size.HasValue && !sizable)
            throw new FormatException($"Parameter '{name}' cannot declare a size for '{type}'.");
        if ((precision.HasValue || scale.HasValue) && mapping.ParameterClass != "Decimal")
            throw new FormatException($"Parameter '{name}' cannot declare precision or scale for '{type}'.");
        if (mapping.ParameterClass == "Decimal")
        {
            var p = precision ?? 30;
            var s = scale ?? (precision.HasValue ? 0 : 15);
            if (s > p) throw new FormatException($"Parameter '{name}' has scale larger than precision.");
            parameter.ConstructorMetadata = $", {p}, {s}";
        }
        else if (size.HasValue)
        {
            parameter.ConstructorMetadata = $", {size.Value}";
            if (!fixedSize) parameter.ParameterClass += "Sized";
        }
        return parameter;
    }

    private static YamlMappingNode Mapping(YamlNode node, string name)
        => node as YamlMappingNode ?? throw new FormatException($"Expected a mapping for '{name}'.");

    private static string Scalar(YamlNode node)
        => node is YamlScalarNode { Value: string value } ? value : throw new FormatException("Expected a scalar value.");

    private static Dictionary<string, YamlNode> Fields(YamlMappingNode node, params string[] allowed)
    {
        var result = new Dictionary<string, YamlNode>(StringComparer.Ordinal);
        foreach (var entry in node.Children)
        {
            var key = Scalar(entry.Key);
            if (!allowed.Contains(key))
                throw new FormatException($"Unknown metadata field '{key}'.");
            result.Add(key, entry.Value);
        }
        return result;
    }

    private static string? Read(Dictionary<string, YamlNode> fields, string name)
        => fields.TryGetValue(name, out var node) ? Scalar(node) : null;

    private static int? Integer(Dictionary<string, YamlNode> fields, string name, int min, int max)
    {
        var value = Read(fields, name);
        if (value is null) return null;
        if (!int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
            || parsed < min || parsed > max)
            throw new FormatException($"'{name}' must be an integer between {min} and {max}.");
        return parsed;
    }
}
