using DubUrl.Querying;
using DubUrl.Querying.Reading;
using DubUrl.Querying.Templating;

namespace DubUrl;

public partial class DatabaseUrl
{
    public IQueryResult Query(string query, QueryRepresentation? representation = null)
        => Query(new InlineCommand(query, QueryLogger), representation);

    public IQueryResult Query(ICommandProvider commandProvider, QueryRepresentation? representation = null)
        => _executor.Query(commandProvider, representation);

    public IQueryResult Query(string template, IDictionary<string, object?> parameters, QueryRepresentation? representation = null)
        => Query(CreateTemplate(template), parameters, representation);

    public IQueryResult Query(InlineTemplateCommand template, IDictionary<string, object?> parameters, QueryRepresentation? representation = null)
        => Query(template.RenderCommand(parameters, ConnectionUrl.Parametrizer), representation);

    public IQueryResult Query<TParameters>(TypedCommandTemplate<TParameters> template, TParameters parameters, QueryRepresentation? representation = null)
        => Query(template.Bind(parameters), representation);

    public Task<IQueryResult> QueryAsync(string query, CancellationToken cancellationToken = default, QueryRepresentation? representation = null)
        => QueryAsync(new InlineCommand(query, QueryLogger), cancellationToken, representation);

    public Task<IQueryResult> QueryAsync(ICommandProvider commandProvider, CancellationToken cancellationToken = default, QueryRepresentation? representation = null)
        => _executor.QueryAsync(commandProvider, representation, cancellationToken);

    public Task<IQueryResult> QueryAsync(string template, IDictionary<string, object?> parameters, CancellationToken cancellationToken = default, QueryRepresentation? representation = null)
        => QueryAsync(CreateTemplate(template), parameters, cancellationToken, representation);

    public Task<IQueryResult> QueryAsync(InlineTemplateCommand template, IDictionary<string, object?> parameters, CancellationToken cancellationToken = default, QueryRepresentation? representation = null)
        => QueryAsync(template.RenderCommand(parameters, ConnectionUrl.Parametrizer), cancellationToken, representation);

    public Task<IQueryResult> QueryAsync<TParameters>(TypedCommandTemplate<TParameters> template, TParameters parameters, CancellationToken cancellationToken = default, QueryRepresentation? representation = null)
        => QueryAsync(template.Bind(parameters), cancellationToken, representation);
}
