using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using NSubstitute;
using TesouroDireto.Infrastructure.Caching;
using TesouroDireto.Infrastructure.Http;

namespace TesouroDireto.Infrastructure.Tests.Caching;

public sealed class CachedContentVersionProviderTests : IDisposable
{
    private readonly IContentVersionProvider _inner = Substitute.For<IContentVersionProvider>();
    private readonly IMemoryCache _cache = new MemoryCache(new MemoryCacheOptions());
    private readonly MemoryCacheInvalidator _invalidator = new();
    private readonly CachedContentVersionProvider _sut;

    public CachedContentVersionProviderTests()
    {
        _sut = new CachedContentVersionProvider(_inner, _cache, _invalidator, new ConfigurationBuilder().Build());
    }

    [Fact]
    public async Task GetVersionAsync_CalledTwice_ShouldCallInnerOnce()
    {
        _inner.GetVersionAsync(Arg.Any<CancellationToken>()).Returns("2026-08-08-10-5");

        var first = await _sut.GetVersionAsync(CancellationToken.None);
        var second = await _sut.GetVersionAsync(CancellationToken.None);

        first.Should().Be(second);
        await _inner.Received(1).GetVersionAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetVersionAsync_CacheMiss_ShouldReturnVersionProducedByInner()
    {
        _inner.GetVersionAsync(Arg.Any<CancellationToken>()).Returns("2026-08-08-10-5");

        var version = await _sut.GetVersionAsync(CancellationToken.None);

        version.Should().Be($"2026-08-08-10-5-{_invalidator.GetTributosGeneration().Id}");
    }

    [Fact]
    public async Task GetVersionAsync_WithZeroTtl_ShouldBypassCacheAndCallInnerEachTime()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Caching:ContentVersion"] = "00:00:00" })
            .Build();
        var sut = new CachedContentVersionProvider(_inner, _cache, _invalidator, config);
        _inner.GetVersionAsync(Arg.Any<CancellationToken>()).Returns("2026-08-08-10-5");

        await sut.GetVersionAsync(CancellationToken.None);
        await sut.GetVersionAsync(CancellationToken.None);

        await _inner.Received(2).GetVersionAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetVersionAsync_WithSizeLimitedCache_ShouldNotThrow_BecauseEntrySpecifiesSize()
    {
        using var sizeLimitedCache = new MemoryCache(new MemoryCacheOptions { SizeLimit = 10 });
        var sut = new CachedContentVersionProvider(_inner, sizeLimitedCache, _invalidator, new ConfigurationBuilder().Build());
        _inner.GetVersionAsync(Arg.Any<CancellationToken>()).Returns("2026-08-08-10-5");

        var act = async () => await sut.GetVersionAsync(CancellationToken.None);

        await act.Should().NotThrowAsync<InvalidOperationException>(
            "a entrada única deste provider precisa declarar Size quando o IMemoryCache " +
            "tem SizeLimit configurado — sem isso o MemoryCache lança InvalidOperationException " +
            "em runtime no primeiro cache miss");
    }

    [Fact]
    public async Task GetVersionAsync_AfterInvalidatingTributos_ShouldCallInnerAgain()
    {
        _inner.GetVersionAsync(Arg.Any<CancellationToken>()).Returns("v1", "v2");

        var before = await _sut.GetVersionAsync(CancellationToken.None);
        _invalidator.InvalidateTributos();
        var after = await _sut.GetVersionAsync(CancellationToken.None);

        before.Should().StartWith("v1-");
        after.Should().StartWith("v2-");
    }

    [Fact]
    public async Task GetVersionAsync_AfterInvalidatingTitulosAndPrecos_ShouldKeepCachedVersion()
    {
        _inner.GetVersionAsync(Arg.Any<CancellationToken>()).Returns("v1", "v2");

        var before = await _sut.GetVersionAsync(CancellationToken.None);
        _invalidator.InvalidateTitulos();
        _invalidator.InvalidatePrecos();
        var after = await _sut.GetVersionAsync(CancellationToken.None);

        after.Should().Be(before);
        await _inner.Received(1).GetVersionAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetVersionAsync_WhenTributosAreInvalidatedWhileInnerRuns_ShouldNotKeepThatVersionCached()
    {
        var generationBefore = _invalidator.GetTributosGeneration().Id;
        var calls = 0;
        _inner.GetVersionAsync(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            if (++calls == 1)
            {
                _invalidator.InvalidateTributos();
                return "antiga";
            }

            return "nova";
        });

        var duringInvalidation = await _sut.GetVersionAsync(CancellationToken.None);
        var next = await _sut.GetVersionAsync(CancellationToken.None);

        duringInvalidation.Should().Be($"antiga-{generationBefore}");
        next.Should().Be($"nova-{_invalidator.GetTributosGeneration().Id}");
    }

    [Theory]
    [InlineData("00:00:00")]
    [InlineData("00:00:10")]
    public async Task GetVersionAsync_AfterInvalidatingTributosWithSameInnerVersion_ShouldChange(string ttl)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Caching:ContentVersion"] = ttl })
            .Build();
        var sut = new CachedContentVersionProvider(_inner, _cache, _invalidator, config);
        _inner.GetVersionAsync(Arg.Any<CancellationToken>()).Returns("v1");

        var before = await sut.GetVersionAsync(CancellationToken.None);
        _invalidator.InvalidateTributos();
        var after = await sut.GetVersionAsync(CancellationToken.None);

        after.Should().NotBe(before);
    }

    [Fact]
    public async Task GetVersionAsync_FromAnotherProcessInstanceWithSameInnerVersion_ShouldDiffer()
    {
        _inner.GetVersionAsync(Arg.Any<CancellationToken>()).Returns("v1");
        using var otherCache = new MemoryCache(new MemoryCacheOptions());
        var restarted = new CachedContentVersionProvider(
            _inner, otherCache, new MemoryCacheInvalidator(), new ConfigurationBuilder().Build());

        var before = await _sut.GetVersionAsync(CancellationToken.None);
        var after = await restarted.GetVersionAsync(CancellationToken.None);

        after.Should().NotBe(before);
    }

    [Fact]
    public void InvalidateTributos_ShouldPublishNewGenerationOnlyAfterCancellingTributosToken()
    {
        var original = _invalidator.GetTributosGeneration();
        TributosGeneration? seenWhileCancelling = null;
        using var registration = _invalidator.GetTributosToken()
            .Register(() => seenWhileCancelling = _invalidator.GetTributosGeneration());

        _invalidator.InvalidateTributos();

        seenWhileCancelling.Should().BeSameAs(original);
        _invalidator.GetTributosGeneration().Should().NotBeSameAs(original);
        original.ExpirationToken.IsCancellationRequested.Should().BeTrue();
        _invalidator.GetTributosGeneration().ExpirationToken.IsCancellationRequested.Should().BeFalse();
    }

    public void Dispose() => _cache.Dispose();
}
