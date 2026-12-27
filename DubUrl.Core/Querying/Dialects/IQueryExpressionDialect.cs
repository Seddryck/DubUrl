using Q = DubUrl.QueryModel;

namespace DubUrl.Querying.Dialects;

/// <summary>
/// Optional SQL operations for dialects that implement the portable scalar model.
/// Invoke operand callbacks once per occurrence, in textual order. Each invocation
/// can allocate a new positional parameter. Throw for unsupported semantics.
/// </summary>
public interface IQueryExpressionDialect : IQueryDialect
{
    /// <summary>Dialect-specific syntax for portable scalar expressions.</summary>
    IQueryExpressionSql Expressions { get; }
}

/// <summary>Only the renderer supplies SQL fragments. All operator choices come from typed model nodes.</summary>
public interface IQueryExpressionSql
{
    /// <summary>Preserve the scalar type when a driver sends a parameter in a different storage class.</summary>
    string Placeholder(string placeholder, Type? valueType) => placeholder;

    /// <summary>Return a fractional quotient, or null for a zero divisor.</summary>
    string Divide(Func<string> left, Func<string> right);

    /// <summary>Render a portable unary function, including trim and character length.</summary>
    string TextFunction(Q.Function function, Func<string> operand);

    /// <summary>Produce a condition comparing literal text, without interpreting a search pattern.</summary>
    string Match(Q.TextMatchOperator operation, Q.TextComparison comparison, Func<string> operand, Func<string> search);

    /// <summary>Return a numeric component from a calendar or clock value.</summary>
    string Extract(Q.DatePart part, Q.ScalarType source, Func<string> operand);

    /// <summary>Convert a scalar, yielding null for invalid input or rejecting an unsupported pair.</summary>
    string ConvertScalar(Q.ScalarType source, Q.ScalarType target, Func<string> operand);
}
