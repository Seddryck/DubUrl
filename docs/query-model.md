# QueryModel adapters

Use `SqlParserAdapter.ParseCheckExpression(sql, dialect)` to retain the parsed syntax. Call `ToExpression()` on a supported scalar or `ToPredicate()` on a condition. Comparison and logical operators, null tests, grouping, decoded identifier components, Boolean values, nulls and decoded text preserve their value and operand order. National string prefixes, quote styles, numeric spelling and the original SQL type names stay on the syntax tree.

The converter compares the exact significand and exponent with the parsed decimal, rejecting rounding, underflow and overflow. DATE accepts yyyy-MM-dd. TIME and TIMESTAMP accept HH:mm:ss with up to seven fractional digits and a space-separated date for TIMESTAMP. Unsupported types, operations, non-predicate logical operands and unrepresentable values throw NotSupportedException. No branch is discarded. Use the original syntax for exact schema document round trips.

Discovery records retain their constructors and deconstruction. Use ToExpression, ToProjection, ToSelectQuery and ToPredicate to obtain immutable snapshots. Schema maps bound columns by name and retains schema validation. Template callers can keep using SqlPredicate factories and RenderPredicate(SqlPredicateContext). For a bound null-safe equality, ToPredicate("key") maps the operand to a logical parameter. Supply the original Value, including any TemplateParameter metadata, as the binding for key.

QueryRenderer accepts an IQueryDialect and an IParametrizer. RenderPredicate, RenderValue and Render return SQL and ordered bindings without opening a connection. Parameter positions are one-based and each textual occurrence gets a binding, including occurrences introduced by Boolean projection. A binding with a null name came from a literal or a template formatter. JSON and pattern templates require a column with at most one qualifier. Unsupported operations and missing bindings fail before execution.

## Portable calculations

QueryRenderer groups each arithmetic operation and renders conditional branches as CASE expressions. Dialects that implement IQueryExpressionDialect supply an IQueryExpressionSql for fractional division, unary text functions, literal text searches, date parts and scalar conversions. Each operand callback allocates its bindings in SQL order. Invoke it again for every repeated occurrence. Existing dialects keep their function mappings and reject unsupported new nodes before execution.

For example, a comparison of Length(Trim(name)) with a Parameter("minimum") takes the threshold from the values dictionary. A TextMatch search is a literal substring, even if its value contains SQL wildcard characters. The dialect controls the matching syntax. ScalarConversion uses declared scalar types and never accepts raw type names.

A dialect can implement `IQueryExpressionSql.Placeholder` to add a type cast when the driver would otherwise change how the database compares a bound value. The callback receives the placeholder and CLR type. It must keep that placeholder exactly once. The original value stays in the ordered bindings.
