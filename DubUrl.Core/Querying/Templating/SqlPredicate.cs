using Q = DubUrl.QueryModel;

namespace DubUrl.Querying.Templating;

/// <summary>A column name and its optional table or alias qualifier.</summary>
public sealed record SqlColumn(string Name, string? Qualifier = null)
{
    public Q.Column ToColumn() => new(Name, Qualifier);
}

/// <summary>The portable SQL template predicates understood by DubUrl.</summary>
public enum SqlPredicateKind
{
    NullSafeEquals,
    JsonPathExists,
    WithinLast,
    LikeIgnoreCase
}

/// <summary>Units supported by a rolling SQL template window.</summary>
public enum SqlTimeUnit
{
    Seconds,
    Minutes,
    Hours,
    Days,
    Months,
    Years
}

/// <summary>A predicate to supply to a SQL template's predicate formatter.</summary>
public sealed class SqlPredicate
{
    public SqlPredicateKind Kind { get; }
    public SqlColumn Column { get; }
    public object? Value { get; }
    public int Amount { get; }
    public SqlTimeUnit Unit { get; }
    public DateTimeOffset Start { get; }
    public DateTimeOffset AsOf { get; }

    private SqlPredicate(SqlPredicateKind kind, SqlColumn column, object? value = null,
        int amount = 0, SqlTimeUnit unit = default, DateTimeOffset start = default, DateTimeOffset asOf = default)
    {
        ArgumentNullException.ThrowIfNull(column);
        ArgumentException.ThrowIfNullOrWhiteSpace(column.Name);
        if (column.Qualifier is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(column.Qualifier);
        (Kind, Column, Value, Amount, Unit, Start, AsOf) = (kind, column, value, amount, unit, start, asOf);
    }

    /// <summary>Compares a column with a bound value, typed parameter, or another SqlColumn.</summary>
    public static SqlPredicate NullSafeEquals(SqlColumn column, object? other)
        => new(SqlPredicateKind.NullSafeEquals, column, other);

    /// <summary>Checks for a simple root, property, or zero-based array path.</summary>
    public static SqlPredicate JsonPathExists(SqlColumn column, string path)
    {
        ArgumentNullException.ThrowIfNull(column);
        _ = new Q.JsonPathExists(column.ToColumn(), path);
        return new(SqlPredicateKind.JsonPathExists, column, path);
    }

    /// <summary>Matches the inclusive start and exclusive end of a UTC rolling window.</summary>
    public static SqlPredicate WithinLast(SqlColumn column, int n, SqlTimeUnit unit, DateTimeOffset asOf)
    {
        ArgumentNullException.ThrowIfNull(column);
        var window = new Q.WithinLast(column.ToColumn(), n, ToUnit(unit), asOf);
        return new(SqlPredicateKind.WithinLast, column, amount: n, unit: unit, start: window.Start, asOf: window.AsOf);
    }

    /// <summary>Matches a SQL pattern with % and _ wildcards and ! as the escape character.</summary>
    public static SqlPredicate LikeIgnoreCase(SqlColumn column, string? pattern)
    {
        ArgumentNullException.ThrowIfNull(column);
        _ = new Q.LikeIgnoreCase(column.ToColumn(), pattern);
        return new(SqlPredicateKind.LikeIgnoreCase, column, pattern);
    }

    /// <summary>For a bound equality value, bind the named parameter separately to Value, including its template type.</summary>
    public Q.Predicate ToPredicate(string parameterName = "value") => Kind switch
    {
        SqlPredicateKind.NullSafeEquals => new Q.NullSafeEquals(Column.ToColumn(),
            Value is SqlColumn other ? other.ToColumn() : new Q.Parameter(parameterName)),
        SqlPredicateKind.JsonPathExists => new Q.JsonPathExists(Column.ToColumn(), (string)Value!),
        SqlPredicateKind.LikeIgnoreCase => new Q.LikeIgnoreCase(Column.ToColumn(), (string?)Value),
        SqlPredicateKind.WithinLast => new Q.WithinLast(Column.ToColumn(), Amount, ToUnit(Unit), AsOf),
        _ => throw new NotSupportedException($"Unsupported template predicate '{Kind}'."),
    };

    private static Q.TimeUnit ToUnit(SqlTimeUnit unit) => unit switch
    {
        SqlTimeUnit.Seconds => Q.TimeUnit.Seconds,
        SqlTimeUnit.Minutes => Q.TimeUnit.Minutes,
        SqlTimeUnit.Hours => Q.TimeUnit.Hours,
        SqlTimeUnit.Days => Q.TimeUnit.Days,
        SqlTimeUnit.Months => Q.TimeUnit.Months,
        SqlTimeUnit.Years => Q.TimeUnit.Years,
        _ => throw new ArgumentOutOfRangeException(nameof(unit)),
    };
}
