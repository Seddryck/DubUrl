using System.Text.RegularExpressions;

namespace DubUrl.Querying.Templating;

/// <summary>A column name and its optional table or alias qualifier.</summary>
public sealed record SqlColumn(string Name, string? Qualifier = null);

/// <summary>The portable SQL template predicates understood by DubUrl.</summary>
public enum SqlPredicateKind
{
    NullSafeEquals,
    JsonPathExists,
    WithinLastUnit,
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
    private static readonly Regex SimplePath = new(
        @"\A\$(?:\.[A-Za-z_][A-Za-z_0-9]*|\[(?:0|[1-9][0-9]*)\])*\z", RegexOptions.NonBacktracking);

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
        ArgumentNullException.ThrowIfNull(path);
        if (!SimplePath.IsMatch(path))
            throw new ArgumentException("Expected a JSON path with a root, simple properties, and nonnegative array indexes.", nameof(path));
        return new(SqlPredicateKind.JsonPathExists, column, path);
    }

    /// <summary>Matches the inclusive start and exclusive end of a UTC rolling window.</summary>
    /// <remarks>Days are 24 hours. Months and years use the UTC calendar, clamping to the last valid day.</remarks>
    public static SqlPredicate WithinLastUnit(SqlColumn column, int n, SqlTimeUnit unit, DateTimeOffset asOf)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(n);
        if (!Enum.IsDefined(unit))
            throw new ArgumentOutOfRangeException(nameof(unit));

        var utc = asOf.ToUniversalTime();
        DateTimeOffset start;
        try
        {
            start = unit switch
            {
                SqlTimeUnit.Seconds => utc.AddTicks(-n * TimeSpan.TicksPerSecond),
                SqlTimeUnit.Minutes => utc.AddTicks(-n * TimeSpan.TicksPerMinute),
                SqlTimeUnit.Hours => utc.AddTicks(checked(-n * TimeSpan.TicksPerHour)),
                SqlTimeUnit.Days => utc.AddDays(-n),
                SqlTimeUnit.Months => utc.AddMonths(-n),
                SqlTimeUnit.Years => utc.AddYears(-n),
                _ => throw new ArgumentOutOfRangeException(nameof(unit))
            };
        }
        catch (OverflowException)
        {
            throw new ArgumentOutOfRangeException(nameof(n), n, "The start of the window precedes the minimum timestamp.");
        }
        catch (ArgumentOutOfRangeException)
        {
            throw new ArgumentOutOfRangeException(nameof(n), n, "The start of the window precedes the minimum timestamp.");
        }
        return new(SqlPredicateKind.WithinLastUnit, column, amount: n, unit: unit, start: start, asOf: utc);
    }

    /// <summary>Matches a SQL pattern with % and _ wildcards and ! as the escape character.</summary>
    public static SqlPredicate LikeIgnoreCase(SqlColumn column, string? pattern)
    {
        if (pattern is not null)
        {
            for (var index = 0; index < pattern.Length; index++)
            {
                if (pattern[index] == '!' &&
                    (++index == pattern.Length || pattern[index] is not ('!' or '%' or '_')))
                    throw new ArgumentException("The ! escape must precede !, %, or _.", nameof(pattern));
            }
        }
        return new(SqlPredicateKind.LikeIgnoreCase, column, pattern);
    }
}
