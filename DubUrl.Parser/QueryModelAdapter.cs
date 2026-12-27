using System.Globalization;
using System.Text.RegularExpressions;
using Q = DubUrl.QueryModel;

namespace DubUrl.Parser;

/// <summary>Converts decoded values. Retain the syntax tree for quoting, national prefixes and numeric spelling.</summary>
public static class QueryModelAdapter
{
    private static readonly Regex Number = new(
        @"\A[+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[Ee][+-]?[0-9]+)?\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static Q.Predicate ToPredicate(this SqlExpression expression)
        => expression.ToExpression() as Q.Predicate
            ?? throw new NotSupportedException($"Expected a predicate, found '{expression.GetType().Name}'.");

    public static Q.Expression ToExpression(this SqlExpression expression) => expression switch
    {
        SqlExpression.BinaryOp binary => binary.Operator switch
        {
            SqlBinaryOperator.And => new Q.Logical(binary.Left.ToPredicate(), Q.LogicalOperator.And, binary.Right.ToPredicate()),
            SqlBinaryOperator.Or => new Q.Logical(binary.Left.ToPredicate(), Q.LogicalOperator.Or, binary.Right.ToPredicate()),
            _ => new Q.Comparison(binary.Left.ToExpression(), Comparison(binary.Operator), binary.Right.ToExpression()),
        },
        SqlExpression.IsNull test => new Q.NullTest(test.Operand.ToExpression()),
        SqlExpression.IsNotNull test => new Q.NullTest(test.Operand.ToExpression(), Q.NullOperator.IsNotNull),
        SqlExpression.Identifier identifier => Q.Column.FromParts(identifier.Parts.Select(part => part.Name)),
        SqlExpression.Literal.String text => Q.Literal.From(text.Value),
        SqlExpression.Literal.Boolean boolean => Q.Literal.From(boolean.Value),
        SqlExpression.Literal.Null => Q.Literal.From(null),
        SqlExpression.Literal.Number number => Numeric(number.Text),
        SqlExpression.Literal.TypedString literal => Typed(literal.SqlType, literal.Value),
        null => throw new ArgumentNullException(nameof(expression)),
        _ => throw new NotSupportedException($"Unsupported SQL node '{expression.GetType().Name}'."),
    };

    private static Q.ComparisonOperator Comparison(SqlBinaryOperator op) => op switch
    {
        SqlBinaryOperator.Equal => Q.ComparisonOperator.Equal,
        SqlBinaryOperator.NotEqual => Q.ComparisonOperator.NotEqual,
        SqlBinaryOperator.LessThan => Q.ComparisonOperator.LessThan,
        SqlBinaryOperator.LessThanOrEqual => Q.ComparisonOperator.LessThanOrEqual,
        SqlBinaryOperator.GreaterThan => Q.ComparisonOperator.GreaterThan,
        SqlBinaryOperator.GreaterThanOrEqual => Q.ComparisonOperator.GreaterThanOrEqual,
        _ => throw new NotSupportedException($"Unsupported SQL operator '{op}'."),
    };

    // Decimal.TryParse may round excess digits and underflow to zero. Compare exact significand and scale.
    private static Q.Literal Numeric(string text)
    {
        if (Number.IsMatch(text) && decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && Normalize(text) == Normalize(value.ToString(CultureInfo.InvariantCulture)))
            return Q.Literal.From(value);
        throw new NotSupportedException($"Numeric literal '{text}' cannot be represented exactly as decimal.");
    }

    private static (string Digits, long Power) Normalize(string text)
    {
        var parts = text.TrimStart('+', '-').Split('e', 'E');
        var power = 0;
        if (parts.Length > 1 && !int.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out power))
            throw new NotSupportedException("Numeric exponent is out of range.");
        long exponent = power;
        var point = parts[0].IndexOf('.');
        if (point >= 0)
            exponent -= parts[0].Length - point - 1;
        var digits = parts[0].Replace(".", "").TrimStart('0');
        var significant = digits.TrimEnd('0');
        return significant.Length == 0 ? ("0", 0) : (significant, exponent + digits.Length - significant.Length);
    }

    private static Q.Literal Typed(string type, string text)
    {
        var culture = CultureInfo.InvariantCulture;
        string[] times = ["HH:mm:ss", "HH:mm:ss.FFFFFFF"];
        return type switch
        {
            "DATE" when DateOnly.TryParseExact(text, "yyyy-MM-dd", culture, DateTimeStyles.None, out var date) => Q.Literal.From(date),
            "TIME" when TimeOnly.TryParseExact(text, times, culture, DateTimeStyles.None, out var time) => Q.Literal.From(time),
            "TIMESTAMP" when DateTime.TryParseExact(text, ["yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm:ss.FFFFFFF"],
                culture, DateTimeStyles.None, out var timestamp) => Q.Literal.From(timestamp),
            _ => throw new NotSupportedException($"Unsupported or invalid {type} literal '{text}'."),
        };
    }
}
