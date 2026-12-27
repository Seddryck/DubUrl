using DubUrl.Parser;
using Q = DubUrl.QueryModel;

namespace DubUrl.Discovery;

/// <summary>Compatibility boundary for the public string-based discovery records.</summary>
public static class MetadataQueryModel
{
    public static Q.Expression ToExpression(this MetadataExpression expression) => expression.Kind switch
    {
        "column" when expression.Name is not null => new Q.Column(expression.Name),
        "value" => Q.Literal.From(expression.Value),
        "function" when expression.Name is not null => new Q.Call(FunctionIdentity(expression.Name),
            (expression.Arguments ?? []).Select(ToExpression).ToArray()),
        _ => throw new NotSupportedException($"Unsupported metadata expression kind '{expression.Kind}' or missing name."),
    };

    public static Q.Function FunctionIdentity(string name) => name switch
    {
        "Upper" => Q.Function.Upper,
        "Lower" => Q.Function.Lower,
        "Length" => Q.Function.Length,
        _ when name.StartsWith("SqlServerHierarchy", StringComparison.Ordinal) => Q.Function.ForProvider("SqlServer", name),
        _ => Q.Function.ForProvider("Discovery", name),
    };

    public static Q.Projection ToProjection(this MetadataProjection projection)
        => new(projection.Expression.ToExpression(), projection.Alias);

    public static Q.SelectQuery ToSelectQuery(this MetadataView view)
    {
        if (view.Source is not { } source || view.Projections is null)
            throw new NotSupportedException($"View '{view.Identity.Name}' has no portable definition.");
        return new(new(new(source.Name, source.Schema, source.Database, source.Catalog)), view.Projections.Select(ToProjection));
    }

    public static Q.Predicate ToPredicate(this MetadataCheckPredicate check) => check.Expression.ToPredicate();

    public static Q.Comparison ToPredicate(this MetadataCheck check)
        => new(check.Left.ToExpression(), ComparisonOperator(check.Operator), check.Right.ToExpression());

    public static Q.ComparisonOperator ComparisonOperator(string op) => op switch
    {
        "=" => Q.ComparisonOperator.Equal,
        "<>" or "!=" => Q.ComparisonOperator.NotEqual,
        "<" => Q.ComparisonOperator.LessThan,
        "<=" => Q.ComparisonOperator.LessThanOrEqual,
        ">" => Q.ComparisonOperator.GreaterThan,
        ">=" => Q.ComparisonOperator.GreaterThanOrEqual,
        _ => throw new NotSupportedException($"Unsupported comparison operator '{op}'."),
    };
}
