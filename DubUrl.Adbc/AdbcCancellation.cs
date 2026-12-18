using Apache.Arrow.Adbc;

namespace DubUrl.Adbc;

internal static class AdbcCancellation
{
    public static CancellationTokenRegistration Register(CancellationToken token, Action cancel)
        => token.UnsafeRegister(static callback =>
        {
            // Cancel is best-effort. ADBC drivers can decline cancellation, and a
            // token callback must not throw into the caller of CancellationTokenSource.Cancel.
            try { ((Action)callback!).Invoke(); }
            catch (Exception) { }
        }, cancel);

    // The Arrow C stream importer can surface cancellation as a plain Exception.
    // Prefer a requested token cancellation over that untyped stream error.
    public static bool IsRequested(Exception error, CancellationToken token)
        => token.IsCancellationRequested && (error is AdbcException { Status: AdbcStatusCode.Cancelled }
            || error.GetType() == typeof(Exception));
}
