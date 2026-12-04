using DubUrl.Querying;
using DubUrl.Querying.Templating;

namespace DubUrl;

public partial interface IDatabaseUrl
{
    /// <summary>Executes a query once, selecting the native representation by default.</summary>
    IQueryResult Query(string query, QueryRepresentation? representation = null)
    {
        QueryResult.RequireReader(representation);
        return QueryResult.FromReader(ExecuteReader(query));
    }

    /// <inheritdoc cref="Query(string, QueryRepresentation?)"/>
    IQueryResult Query(ICommandProvider commandProvider, QueryRepresentation? representation = null)
    {
        QueryResult.RequireReader(representation);
        return QueryResult.FromReader(ExecuteReader(commandProvider));
    }

    IQueryResult Query<TParameters>(TypedCommandTemplate<TParameters> template, TParameters parameters, QueryRepresentation? representation = null)
        => Query(template.Bind(parameters), representation);
}

public partial interface IAsyncDatabaseUrl
{
    /// <summary>Executes a query once, selecting the native representation by default.</summary>
    async Task<IQueryResult> QueryAsync(string query, CancellationToken cancellationToken = default, QueryRepresentation? representation = null)
    {
        QueryResult.RequireReader(representation);
        return QueryResult.FromReader(await ExecuteReaderAsync(query, cancellationToken).ConfigureAwait(false));
    }

    /// <inheritdoc cref="QueryAsync(string, CancellationToken, QueryRepresentation?)"/>
    async Task<IQueryResult> QueryAsync(ICommandProvider commandProvider, CancellationToken cancellationToken = default, QueryRepresentation? representation = null)
    {
        QueryResult.RequireReader(representation);
        return QueryResult.FromReader(await ExecuteReaderAsync(commandProvider, cancellationToken).ConfigureAwait(false));
    }

    Task<IQueryResult> QueryAsync<TParameters>(TypedCommandTemplate<TParameters> template, TParameters parameters, CancellationToken cancellationToken = default, QueryRepresentation? representation = null)
        => QueryAsync(template.Bind(parameters), cancellationToken, representation);
}
