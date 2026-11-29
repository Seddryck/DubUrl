using DubUrl.Querying.Dialects;

namespace DubUrl.Querying.Templating;

/// <summary>Quotes predicate identifiers and allocates connector-specific parameter occurrences.</summary>
public sealed class SqlPredicateContext
{
    private readonly IDialect _dialect;
    private readonly Func<object?, string> _bind;

    public SqlPredicate Predicate { get; }

    internal SqlPredicateContext(IDialect dialect, SqlPredicate predicate, Func<object?, string> bind)
        => (_dialect, Predicate, _bind) = (dialect, predicate, bind);

    public string Column => RenderColumn(Predicate.Column);

    /// <summary>Renders a second column or creates a fresh parameter for the predicate value.</summary>
    public string Operand() => Predicate.Value is SqlColumn column ? RenderColumn(column) : Bind(Predicate.Value);

    /// <summary>Creates one parameter occurrence. Call in the order placeholders appear in SQL.</summary>
    public string Bind(object? value) => _bind(value);

    public NotSupportedException Unsupported()
        => new($"SQL predicate '{Predicate.Kind}' is not supported by dialect '{_dialect.GetType().Name}'.");

    private string RenderColumn(SqlColumn column)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(column.Name);
        var name = _dialect.Renderer.Render(column.Name, "identity");
        if (column.Qualifier is null)
            return name;
        ArgumentException.ThrowIfNullOrWhiteSpace(column.Qualifier);
        return $"{_dialect.Renderer.Render(column.Qualifier, "identity")}.{name}";
    }
}
