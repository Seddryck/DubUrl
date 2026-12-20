using DubUrl.Querying;

namespace DubUrl.MicroOrm;

/// <summary>Typed row mapping for a composed querying session.</summary>
public sealed class RowMapper(QuerySession session, IReflectionCache? cache = null)
{
    private readonly IReflectionCache _cache = cache ?? new ReflectionCache();

    public T? First<T>(CommandSpec command) where T : class, new()
        => session.First(command, reader => reader.ToEntity<T>(_cache));

    public Task<T?> FirstAsync<T>(CommandSpec command, CancellationToken cancellationToken = default) where T : class, new()
        => session.FirstAsync(command, reader => reader.ToEntity<T>(_cache), cancellationToken);

    public T? Single<T>(CommandSpec command) where T : class, new()
        => session.Single(command, reader => reader.ToEntity<T>(_cache));

    public Task<T?> SingleAsync<T>(CommandSpec command, CancellationToken cancellationToken = default) where T : class, new()
        => session.SingleAsync(command, reader => reader.ToEntity<T>(_cache), cancellationToken);

    public IEnumerable<T> Many<T>(CommandSpec command) where T : new()
        => session.Many(command, reader => reader.ToEntity<T>(_cache));

    public IAsyncEnumerable<T> ManyAsync<T>(CommandSpec command, CancellationToken cancellationToken = default) where T : new()
        => session.ManyAsync(command, reader => reader.ToEntity<T>(_cache), cancellationToken);
}
