using System.Data;

namespace DubUrl.Querying;

public enum QueryRepresentation
{
    DataReader,
    ArrowStream
}

public enum QueryRepresentationSupport
{
    Unsupported,
    Native,
    Adapted
}

/// <summary>A column of the current result set in ordinal order.</summary>
/// <param name="Name">The provider's column name.</param>
/// <param name="TypeName">The provider's type name for the selected representation.</param>
public sealed record QueryColumn(string Name, string TypeName);

/// <summary>Owns one execution and its result, command, and connection lease.</summary>
/// <remarks>Dispose the result or its claimed reader or stream. Consumption is one-shot. Do not read and dispose concurrently.</remarks>
public interface IQueryResult : IDisposable, IAsyncDisposable
{
    /// <summary>The selected representation's schema, without advancing the result.</summary>
    IReadOnlyList<QueryColumn> Columns { get; }

    /// <summary>Reports how the representation is available from this execution.</summary>
    QueryRepresentationSupport GetSupport(QueryRepresentation representation);

    /// <summary>Claims the result as a reader. Closing the reader releases the execution.</summary>
    /// <exception cref="NotSupportedException">This execution does not provide a reader.</exception>
    /// <exception cref="InvalidOperationException">The result has already been claimed.</exception>
    IDataReader AsDataReader();
}
