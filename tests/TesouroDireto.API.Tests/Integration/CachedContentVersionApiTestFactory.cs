namespace TesouroDireto.API.Tests.Integration;

public sealed class CachedContentVersionApiTestFactory : ApiTestFactory
{
    public static readonly TimeSpan ContentVersionTtl = TimeSpan.FromSeconds(10);

    public CachedContentVersionApiTestFactory()
    {
        ConfigOverrides = new Dictionary<string, string?>
        {
            ["Caching:ContentVersion"] = ContentVersionTtl.ToString(),
        };
    }
}

[CollectionDefinition("api-content-version-cache")]
public sealed class CachedContentVersionApiCollection : ICollectionFixture<CachedContentVersionApiTestFactory>;
