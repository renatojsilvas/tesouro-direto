using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Prometheus;
using TesouroDireto.Domain.ApiKeys;
using TesouroDireto.Domain.Usuarios;
using TesouroDireto.Infrastructure.Persistence;

namespace TesouroDireto.API.Tests.Integration;

public sealed class ProductionMetricsAccessTests(ProductionApiTestFactory factory)
    : IClassFixture<ProductionApiTestFactory>, IAsyncLifetime
{
    private const string ComposeIp = "172.18.0.5";
    private const string PublicIp = "203.0.113.50";
    private const string PrometheusMarker = "process_cpu_seconds_total";

    private static readonly Counter ApiKeyRequestsTotal = Metrics.CreateCounter(
        "api_key_requests_total", "help", new CounterConfiguration { LabelNames = ["cliente", "outcome"] });

    private readonly HttpClient _client = factory.CreateClient();

    public Task InitializeAsync() => factory.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Metrics_FromComposeScraper_WithoutKey_ShouldReturnPrometheusBody()
    {
        using var request = Build("/metrics", ComposeIp);
        request.Headers.Host = "app:8080";

        await AssertServesMetricsAsync(request);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.10.20.30")]
    [InlineData("::1")]
    [InlineData("10.0.0.1")]
    [InlineData("10.255.255.254")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.254")]
    [InlineData("192.168.0.1")]
    [InlineData("fc00::1")]
    [InlineData("fd12:3456:789a::1")]
    [InlineData("::ffff:172.18.0.5")]
    [InlineData("::ffff:127.0.0.1")]
    public async Task Metrics_FromInternalIp_WithoutKey_ShouldReturnPrometheusBody(string ip)
    {
        using var request = Build("/metrics", ip);

        await AssertServesMetricsAsync(request);
    }

    [Theory]
    [InlineData(PublicIp)]
    [InlineData("9.255.255.255")]
    [InlineData("11.0.0.1")]
    [InlineData("172.15.255.254")]
    [InlineData("172.32.0.1")]
    [InlineData("192.167.0.1")]
    [InlineData("192.169.0.1")]
    [InlineData("169.254.1.1")]
    [InlineData("2001:db8::1")]
    [InlineData("fe80::1")]
    [InlineData("fbff::1")]
    [InlineData("fe00::1")]
    [InlineData("::ffff:203.0.113.50")]
    public async Task Metrics_FromNonInternalIp_WithoutKey_ShouldReturn401(string ip)
    {
        using var request = Build("/metrics", ip);

        await AssertUnauthorizedAsync(request);
    }

    [Fact]
    public async Task Metrics_WithNullRemoteIp_WithoutKey_ShouldReturn401()
    {
        using var request = Build("/metrics", remoteIp: null);

        await AssertUnauthorizedAsync(request);
    }

    [Fact]
    public async Task Metrics_ThroughNginx_WithoutKey_ShouldReturn401()
    {
        using var request = Build("/metrics", ComposeIp, ("X-Real-IP", PublicIp), ("X-Forwarded-For", PublicIp));

        await AssertUnauthorizedAsync(request);
    }

    [Theory]
    [InlineData("10.1.2.3")]
    [InlineData("127.0.0.1")]
    public async Task Metrics_WithForgedInternalForwardedFor_WithoutKey_ShouldReturn401(string forged)
    {
        using var request = Build("/metrics", ComposeIp, ("X-Forwarded-For", forged));

        await AssertUnauthorizedAsync(request);
    }

    [Theory]
    [InlineData("X-Forwarded-For", PublicIp)]
    [InlineData("X-Forwarded-For", "nao-e-um-ip")]
    [InlineData("X-Original-For", "127.0.0.1")]
    [InlineData("X-Real-IP", "127.0.0.1")]
    [InlineData("X-Forwarded-Proto", "https")]
    [InlineData("X-Forwarded-Host", "example.test")]
    [InlineData("X-Forwarded-Prefix", "/api")]
    [InlineData("Forwarded", "for=127.0.0.1")]
    [InlineData("x-real-ip", "127.0.0.1")]
    public async Task Metrics_WithSingleProxyHeader_FromInternalIp_WithoutKey_ShouldReturn401(string header, string value)
    {
        using var request = Build("/metrics", ComposeIp, (header, value));

        await AssertUnauthorizedAsync(request);
    }

    [Fact]
    public async Task Metrics_ThroughProxy_WithServiceKey_ShouldReturnPrometheusBody()
    {
        using var request = Build(
            "/metrics", ComposeIp,
            ("X-Real-IP", PublicIp), ("X-Forwarded-For", PublicIp),
            (ApiTestFactory.ApiKeyHeader, ApiTestFactory.ValidApiKey));

        await AssertServesMetricsAsync(request);
    }

    [Fact]
    public async Task Metrics_FromOutside_WithValidClientKey_ShouldReturn401()
    {
        const string rawKey = "td_producao_cliente_valido_para_metrics";
        await SeedApiKeyAsync(rawKey);

        using var business = Build("/", PublicIp, (ApiTestFactory.ApiKeyHeader, rawKey));
        var businessResponse = await _client.SendAsync(business, CancellationToken.None);
        businessResponse.StatusCode.Should().Be(HttpStatusCode.OK, "a chave de cliente precisa autenticar de fato");

        using var request = Build("/metrics", PublicIp, (ApiTestFactory.ApiKeyHeader, rawKey));

        await AssertUnauthorizedAsync(request);
    }

    [Fact]
    public async Task Metrics_Rejected_ShouldIncrementUnauthorizedApiKeyMetric()
    {
        var before = ApiKeyRequestsTotal.WithLabels("unknown", "unauthorized").Value;

        using var request = Build("/metrics", PublicIp);
        await _client.SendAsync(request, CancellationToken.None);

        (ApiKeyRequestsTotal.WithLabels("unknown", "unauthorized").Value - before).Should().Be(1);
    }

    [Theory]
    [InlineData("/METRICS")]
    [InlineData("/Metrics")]
    [InlineData("/metrics/")]
    [InlineData("/%6Detrics")]
    public async Task Metrics_PathVariations_FromOutside_WithoutKey_ShouldReturn401(string path)
    {
        using var request = Build(path, PublicIp);

        await AssertUnauthorizedAsync(request);
    }

    [Theory]
    [InlineData("/health")]
    [InlineData("/health/ready")]
    [InlineData("/health/live")]
    public async Task Health_FromPublicIp_ThroughProxy_WithoutKey_ShouldReturn200(string path)
    {
        using var request = Build(path, ComposeIp, ("X-Real-IP", PublicIp), ("X-Forwarded-For", PublicIp));

        var response = await _client.SendAsync(request, CancellationToken.None);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public void VersionedConfiguration_InProduction_ShouldExcludeOnlyHealthAndLeaveSwaggerUnset()
    {
        var configuration = factory.Services.GetRequiredService<IConfiguration>();

        configuration.GetSection("ApiKey:ExcludedPaths").Get<string[]>().Should().Equal("/health");
        configuration["Swagger:Enabled"].Should().BeNull();
    }

    private static HttpRequestMessage Build(string path, string? remoteIp, params (string Name, string Value)[] headers)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);

        if (remoteIp is not null)
        {
            request.Headers.Add(RemoteIpStartupFilter.Header, remoteIp);
        }

        foreach (var (name, value) in headers)
        {
            request.Headers.TryAddWithoutValidation(name, value).Should().BeTrue();
        }

        return request;
    }

    private async Task AssertServesMetricsAsync(HttpRequestMessage request)
    {
        var response = await _client.SendAsync(request, CancellationToken.None);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync(CancellationToken.None);
        body.Should().Contain(PrometheusMarker);
    }

    private async Task AssertUnauthorizedAsync(HttpRequestMessage request)
    {
        var response = await _client.SendAsync(request, CancellationToken.None);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        var body = await response.Content.ReadAsStringAsync(CancellationToken.None);
        body.Should().NotContain(PrometheusMarker);
    }

    private async Task SeedApiKeyAsync(string rawKey)
    {
        await factory.SeedAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var createdAt = new DateTimeOffset(2026, 8, 6, 12, 0, 0, TimeSpan.Zero);

            var dono = Usuario.Create(
                Email.Create($"dono-{Guid.NewGuid():N}@exemplo.com").Value,
                "Dono das Keys",
                PapelUsuario.User,
                createdAt).Value;
            await db.Usuarios.AddAsync(dono);

            var apiKey = ApiKey.Create(
                "Sistema Parceiro", ApiKeyHash.FromRawKey(rawKey), rawKey[..8], dono.Id, createdAt).Value;
            await db.ApiKeys.AddAsync(apiKey);

            await db.SaveChangesAsync();
        });
    }
}

public sealed class ProductionMetricsAuthFailureLimitTests(ProductionAuthFailureLimitApiTestFactory factory)
    : IClassFixture<ProductionAuthFailureLimitApiTestFactory>
{
    [Fact]
    public async Task Metrics_RepeatedRejections_ShouldBeBlockedBySharedAuthFailureLimiter()
    {
        var client = factory.CreateClient();
        var statuses = new List<HttpStatusCode>();

        for (var i = 0; i < 4; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/metrics");
            request.Headers.Add(RemoteIpStartupFilter.Header, "203.0.113.77");
            var response = await client.SendAsync(request, CancellationToken.None);
            statuses.Add(response.StatusCode);
        }

        statuses.Should().Equal(
            HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized,
            HttpStatusCode.TooManyRequests);
    }
}

public sealed class ProductionLegacyExcludedPathsTests(ProductionLegacyExcludedPathsApiTestFactory factory)
    : IClassFixture<ProductionLegacyExcludedPathsApiTestFactory>
{
    [Theory]
    [InlineData("/metrics")]
    [InlineData("/swagger/v1/swagger.json")]
    [InlineData("/swagger/index.html")]
    public async Task ProtectedPath_ListedInExcludedPaths_FromOutside_WithoutKey_ShouldStillReturn401(string path)
    {
        factory.Services.GetRequiredService<IConfiguration>()
            .GetSection("ApiKey:ExcludedPaths").Get<string[]>().Should().Contain(["/metrics", "/swagger"]);
        var client = factory.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add(RemoteIpStartupFilter.Header, "203.0.113.88");
        var response = await client.SendAsync(request, CancellationToken.None);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}

public sealed class DevelopmentMetricsAccessTests(SwaggerEndpointTests.DevelopmentTests.SwaggerDevFactory factory)
    : IClassFixture<SwaggerEndpointTests.DevelopmentTests.SwaggerDevFactory>
{
    [Fact]
    public async Task Metrics_FromPublicIp_ThroughProxy_WithoutKey_ShouldReturn200()
    {
        var client = factory.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/metrics");
        request.Headers.Add(RemoteIpStartupFilter.Header, "203.0.113.50");
        request.Headers.Add("X-Real-IP", "203.0.113.50");
        request.Headers.Add("X-Forwarded-For", "203.0.113.50");
        var response = await client.SendAsync(request, CancellationToken.None);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(CancellationToken.None)).Should().Contain("process_cpu_seconds_total");
    }
}
