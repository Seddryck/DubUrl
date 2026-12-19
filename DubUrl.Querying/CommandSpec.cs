using System.Collections.Immutable;
using DubUrl.Mapping;
using DubUrl.Querying.Dialects;
using DubUrl.Querying.Parametrizing;
using DubUrl.Querying.Reading;
using DubUrl.Querying.Templating;

namespace DubUrl.Querying;

/// <summary>A command source and its bound parameters, independent of connection ownership.</summary>
public sealed class CommandSpec
{
    internal ICommandProvider Provider { get; }

    private CommandSpec(ICommandProvider provider)
        => Provider = provider ?? throw new ArgumentNullException(nameof(provider));

    public static CommandSpec Sql(string sql, params DubUrlParameter[] parameters)
        => new(new ParameterizedSql(sql, [.. parameters]));

    public static CommandSpec Template(string source, IDictionary<string, object?> parameters)
        => new(new TypedTemplateCommand(source, new Dictionary<string, object?>(parameters)));

    public static CommandSpec Template<T>(TypedCommandTemplate<T> template, T parameters)
        => new(template.Bind(parameters));

    /// <summary>Adapts embedded resources, rendered templates and existing command providers.</summary>
    public static CommandSpec From(ICommandProvider provider) => new(provider);

    private sealed class ParameterizedSql(string sql, ImmutableArray<DubUrlParameter> parameters)
        : ICommandProvider, IParametrizedCommand
    {
        public ImmutableArray<DubUrlParameter> Parameters => parameters;
        public string Read(IDialect dialect, IConnectivity connectivity) => sql;
        public bool Exists(IDialect dialect, IConnectivity connectivity, bool includeDefault = false) => true;
    }
}
