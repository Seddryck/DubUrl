using System.Text.RegularExpressions;

namespace DubUrl.Querying.Templating;

/// <summary>A column name and its optional table or alias qualifier.</summary>
public sealed record SqlColumn(string Name, string? Qualifier = null);

/// <summary>The portable SQL template predicates understood by DubUrl.</summary>
public enum SqlPredicateKind
{
    NullSafeEquals,
    JsonPathExists,
    WithinLastHours,
    LikeIgnoreCase
}

/// <summary>A predicate to supply to a SQL template's predicate formatter.</summary>
public sealed class SqlPredicate
{
    private static readonly Regex SimplePath = new(
        @"\A\$(?:\.[A-Za-z_][A-Za-z_0-9]*|\[(?:0|[1-9][0-9]*)\])*\z", RegexOptions.NonBacktracking);

    public SqlPredicateKind Kind { get; }
    public SqlColumn Column { get; }
    public object? Value { get; }
    public int Hours { get; }
    public DateTimeOffset AsOf { get; }

    private SqlPredicate(SqlPredicateKind kind, SqlColumn column, object? value = null,
        int hours = 0, DateTimeOffset asOf = default)
    {
        ArgumentNullException.ThrowIfNull(column);
        ArgumentException.ThrowIfNullOrWhiteSpace(column.Name);
        if (column.Qualifier is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(column.Qualifier);
        (Kind, Column, Value, Hours, AsOf) = (kind, column, value, hours, asOf);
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

    /// <summary>Matches the inclusive start and exclusive end of a UTC elapsed-hours window.</summary>
    public static SqlPredicate WithinLastHours(SqlColumn column, int hours, DateTimeOffset asOf)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(hours);
        var utc = asOf.ToUniversalTime();
        if (hours > utc.Ticks / TimeSpan.TicksPerHour)
            throw new ArgumentOutOfRangeException(nameof(hours), "The start of the window precedes the minimum timestamp.");
        return new(SqlPredicateKind.WithinLastHours, column, hours: hours, asOf: utc);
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
