namespace DubUrl.Adomd.Querying.Mdx;

/// <summary>A sequence of raw MDX identifier segments for the template <c>identity</c> format.</summary>
public sealed class MdxQualifiedIdentifier
{
    internal IReadOnlyList<string> Segments { get; }

    public MdxQualifiedIdentifier(IEnumerable<string> segments)
    {
        ArgumentNullException.ThrowIfNull(segments);
        var names = segments.ToArray();
        if (names.Length == 0 || names.Any(string.IsNullOrEmpty))
            throw new ArgumentException("Supply at least one segment, with no null or empty segments.", nameof(segments));

        Segments = names;
    }
}
