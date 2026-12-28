using DubUrl.Querying.Parametrizing;
using DubUrl.Querying.Templating;
using Q = DubUrl.QueryModel;

namespace DubUrl.Querying.Dialects;

/// <summary>Opt-in provider support for Boolean expressions in conditions and value positions.</summary>
public interface IQueryDialect : IDialect
{
    string TestTrue(string condition);
    string NullSafeEquals(Func<string> left, Func<string> right);

    /// <summary>Invoke once per textual occurrence, in SQL order, to allocate fresh placeholders.</summary>
    string ProjectBoolean(Func<string> condition);
}

public sealed record QueryBinding(string? Name, object? Value, Type? LiteralType = null);
public sealed record RenderedQuery(string Sql, IReadOnlyList<QueryBinding> Bindings);

/// <summary>Offline lowering. Each render uses independent, ordered parameter occurrences.</summary>
public sealed class QueryRenderer(IQueryDialect dialect, IParametrizer parametrizer)
{
    public RenderedQuery Render(Q.SelectQuery query, IReadOnlyDictionary<string, object?>? values = null)
        => new Writer(dialect, parametrizer, values).Select(query);

    public RenderedQuery RenderPredicate(Q.Predicate predicate, IReadOnlyDictionary<string, object?>? values = null)
        => new Writer(dialect, parametrizer, values).Predicate(predicate);

    public RenderedQuery RenderValue(Q.Expression expression, IReadOnlyDictionary<string, object?>? values = null)
        => new Writer(dialect, parametrizer, values).Value(expression);

    private sealed class Writer(IQueryDialect dialect, IParametrizer parametrizer, IReadOnlyDictionary<string, object?>? values)
    {
        private readonly List<QueryBinding> _bindings = [];

        public RenderedQuery Select(Q.SelectQuery query)
        {
            var projections = string.Join(", ", query.Projections.Select(p => Scalar(p.Expression) + ProjectionAlias(p.Alias)));
            var name = query.Source.Identity;
            var table = dialect.RenderTableName(new(name.Name, name.Schema, name.Database, name.Catalog));
            var filter = query.Filter is null ? "" : " WHERE " + Condition(query.Filter);
            // Oracle accepts AS for projections only. All supported engines accept a bare table alias.
            var alias = query.Source.Alias is null ? "" : " " + Identifier(query.Source.Alias);
            return Result($"SELECT {projections} FROM {table}{alias}{filter}");
        }

        public RenderedQuery Predicate(Q.Predicate predicate) => Result(Condition(predicate));
        public RenderedQuery Value(Q.Expression expression) => Result(Scalar(expression));
        private RenderedQuery Result(string sql) => new(sql, _bindings.AsReadOnly());
        private string Identifier(string name) => dialect.Renderer.Render(name, "identity");
        private string ProjectionAlias(string? alias) => alias is null ? "" : " AS " + Identifier(alias);

        private string Bind(QueryBinding binding)
        {
            _bindings.Add(binding);
            var placeholder = parametrizer.GetPlaceholder(_bindings.Count);
            return dialect is IQueryExpressionDialect extended
                ? extended.Expressions.Placeholder(placeholder, binding.LiteralType ?? binding.Value?.GetType())
                : placeholder;
        }

        private string Scalar(Q.Expression expression) => expression switch
        {
            Q.Column column => string.Join(".", column.Parts.Select(Identifier)),
            Q.Parameter parameter => Parameter(parameter),
            Q.Literal literal => Bind(new(null, literal.Value, literal.Type)),
            Q.Arithmetic arithmetic => Arithmetic(arithmetic),
            Q.Conditional conditional => $"(CASE WHEN {Condition(conditional.Test)} THEN {Scalar(conditional.WhenTrue)} ELSE {Scalar(conditional.Otherwise)} END)",
            Q.Extract extract => Expressions.Extract(extract.Part, extract.Source, () => Scalar(extract.Operand)),
            Q.ScalarConversion conversion => Expressions.ConvertScalar(conversion.Source, conversion.Target, () => Scalar(conversion.Operand)),
            Q.Call call => Function(call),
            Q.Predicate predicate => dialect.ProjectBoolean(() => Condition(predicate)),
            _ => throw Unsupported(expression.GetType().Name),
        };

        private string Parameter(Q.Parameter parameter)
        {
            if (values is null || !values.TryGetValue(parameter.Name, out var value))
                throw new ArgumentException($"Missing binding for parameter '{parameter.Name}'.");
            return Bind(new(parameter.Name, value));
        }

        private string Function(Q.Call call)
        {
            if (call.Function.Provider is null)
            {
                if (dialect is IQueryExpressionDialect)
                    return Expressions.TextFunction(call.Function, () => Scalar(call.Arguments[0]));
                if (dialect.SqlFunctionMapper.ToDictionary().TryGetValue(call.Function.Name, out var name))
                    return $"{name}({string.Join(", ", call.Arguments.Select(Scalar))})";
            }
            throw Unsupported($"function '{call.Function.Provider}.{call.Function.Name}'");
        }

        private IQueryExpressionSql Expressions => dialect is IQueryExpressionDialect extended
            ? extended.Expressions
            : throw Unsupported("portable scalar operation");

        private string Arithmetic(Q.Arithmetic arithmetic)
        {
            if (arithmetic.Operator == Q.ArithmeticOperator.Divide)
                return Expressions.Divide(() => Scalar(arithmetic.Left), () => Scalar(arithmetic.Right));

            var op = arithmetic.Operator switch
            {
                Q.ArithmeticOperator.Add => "+",
                Q.ArithmeticOperator.Subtract => "-",
                Q.ArithmeticOperator.Multiply => "*",
                _ => throw Unsupported(arithmetic.Operator.ToString()),
            };
            return $"({Scalar(arithmetic.Left)} {op} {Scalar(arithmetic.Right)})";
        }

        private string Condition(Q.Predicate predicate) => predicate switch
        {
            Q.Comparison comparison => $"({Scalar(comparison.Left)} {Operator(comparison.Operator)} {Scalar(comparison.Right)})",
            Q.Logical logical => $"({Condition(logical.Left)} {(logical.Operator == Q.LogicalOperator.And ? "AND" : "OR")} {Condition(logical.Right)})",
            Q.Not not => $"(NOT {Condition(not.Operand)})",
            Q.IsTrue truth => dialect.TestTrue(Condition(truth.Operand)),
            Q.TextMatch match => Expressions.Match(match.Operator, match.Comparison,
                () => Scalar(match.Operand), () => Scalar(match.Search)),
            Q.NullTest test => $"({Scalar(test.Operand)} IS {(test.Operator == Q.NullOperator.IsNull ? "" : "NOT ")}NULL)",
            Q.NullSafeEquals equality => $"({dialect.NullSafeEquals(() => Scalar(equality.Left), () => Scalar(equality.Right))})",
            Q.JsonPathExists json => Template(SqlPredicate.JsonPathExists(TemplateColumn(json.Operand), json.Path)),
            Q.LikeIgnoreCase like => Template(SqlPredicate.LikeIgnoreCase(TemplateColumn(like.Operand), like.Pattern)),
            Q.WithinLast window => $"({Scalar(window.Operand)} >= {Scalar(Q.Literal.From(window.Start))} AND {Scalar(window.Operand)} < {Scalar(Q.Literal.From(window.AsOf))})",
            _ => throw Unsupported(predicate.GetType().Name),
        };

        private SqlColumn TemplateColumn(Q.Expression operand)
            => operand is Q.Column { Parts.Count: <= 2 } column
                ? new(column.Name, column.Qualifier)
                : throw Unsupported($"template operand {operand.GetType().Name} (requires a column with at most one qualifier)");

        private string Template(SqlPredicate predicate)
        {
            var context = new SqlPredicateContext(dialect, predicate, value => Bind(new(null, value)));
            return $"({dialect.RenderPredicate(context)})";
        }

        private static string Operator(Q.ComparisonOperator op) => op switch
        {
            Q.ComparisonOperator.Equal => "=",
            Q.ComparisonOperator.NotEqual => "<>",
            Q.ComparisonOperator.LessThan => "<",
            Q.ComparisonOperator.LessThanOrEqual => "<=",
            Q.ComparisonOperator.GreaterThan => ">",
            Q.ComparisonOperator.GreaterThanOrEqual => ">=",
            _ => throw new ArgumentOutOfRangeException(nameof(op)),
        };

        private NotSupportedException Unsupported(string node)
            => new($"Cannot render {node} with {dialect.GetType().Name}. Supply a supported relational expression.");
    }
}
