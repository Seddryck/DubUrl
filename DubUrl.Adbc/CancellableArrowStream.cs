using Apache.Arrow;
using Apache.Arrow.Ipc;

namespace DubUrl.Adbc;

internal sealed class CancellableArrowStream(IArrowArrayStream inner, Action cancel) : IArrowArrayStream
{
    public Schema Schema => inner.Schema;

    public async ValueTask<RecordBatch?> ReadNextRecordBatchAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RecordBatch? batch;
        try
        {
            using var registration = AdbcCancellation.Register(cancellationToken, cancel);
            cancellationToken.ThrowIfCancellationRequested();
            batch = await inner.ReadNextRecordBatchAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (AdbcCancellation.IsRequested(error, cancellationToken))
        {
            throw new OperationCanceledException(error.Message, error, cancellationToken);
        }
        // The caller owns a returned batch. Release it if cancellation won the race.
        if (cancellationToken.IsCancellationRequested)
        {
            batch?.Dispose();
            cancellationToken.ThrowIfCancellationRequested();
        }
        return batch;
    }

    public void Dispose() => inner.Dispose();
}
