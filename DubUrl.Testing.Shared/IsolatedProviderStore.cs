using NUnit.Framework;

/// <summary>Use the provider packages referenced by the test project instead of machine-installed packs.</summary>
[SetUpFixture]
public sealed class IsolatedProviderStore
{
    private string? _previous;

    [OneTimeSetUp]
    public void Isolate()
    {
        _previous = Environment.GetEnvironmentVariable("DUBURL_PROVIDER_STORE");
        Environment.SetEnvironmentVariable("DUBURL_PROVIDER_STORE",
            Path.Combine(Path.GetTempPath(), $"duburl-tests-{Guid.NewGuid():N}"));
    }

    [OneTimeTearDown]
    public void Restore()
        => Environment.SetEnvironmentVariable("DUBURL_PROVIDER_STORE", _previous);
}
