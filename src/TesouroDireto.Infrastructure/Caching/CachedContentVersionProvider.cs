using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Primitives;
using TesouroDireto.Infrastructure.Http;

namespace TesouroDireto.Infrastructure.Caching;

public sealed class CachedContentVersionProvider(
    IContentVersionProvider inner,
    IMemoryCache cache,
    MemoryCacheInvalidator invalidator,
    IConfiguration configuration) : IContentVersionProvider
{
    private const string CacheKey = "content-version";
    private static readonly TimeSpan DefaultTtl = TimeSpan.FromSeconds(10);

    public async Task<string> GetVersionAsync(CancellationToken cancellationToken)
    {
        var ttl = GetTtl();

        if (ttl <= TimeSpan.Zero)
        {
            return await ComposeVersionAsync(invalidator.GetTributosGeneration(), cancellationToken);
        }

        var version = await cache.GetOrCreateAsync(CacheKey, async entry =>
        {
            var generation = invalidator.GetTributosGeneration();
            entry.AbsoluteExpirationRelativeToNow = ttl;
            entry.AddExpirationToken(new CancellationChangeToken(generation.ExpirationToken));
            entry.Size = 1;
            return await ComposeVersionAsync(generation, cancellationToken);
        });

        return version ?? await ComposeVersionAsync(invalidator.GetTributosGeneration(), cancellationToken);
    }

    private async Task<string> ComposeVersionAsync(TributosGeneration generation, CancellationToken cancellationToken)
    {
        var contentVersion = await inner.GetVersionAsync(cancellationToken);

        return $"{contentVersion}-{generation.Id}";
    }

    private TimeSpan GetTtl() =>
        configuration.GetValue<TimeSpan?>("Caching:ContentVersion") ?? DefaultTtl;
}
