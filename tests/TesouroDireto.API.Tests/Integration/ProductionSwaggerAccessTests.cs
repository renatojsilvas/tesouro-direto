using System.Net;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TesouroDireto.Domain.ApiKeys;
using TesouroDireto.Domain.Usuarios;
using TesouroDireto.Infrastructure.Persistence;

namespace TesouroDireto.API.Tests.Integration;

public sealed class ProductionSwaggerAccessTests(ProductionSwaggerEnabledApiTestFactory factory)
    : IClassFixture<ProductionSwaggerEnabledApiTestFactory>, IAsyncLifetime
{
    private const string ComposeIp = "172.18.0.5";
    private const string PublicIp = "203.0.113.60";
    private const string JsonPath = "/swagger/v1/swagger.json";

    private readonly HttpClient _client = factory.CreateClient(
        new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    public Task InitializeAsync() => factory.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Theory]
    [InlineData(JsonPath, "\"openapi\"")]
    [InlineData("/Swagger/v1/swagger.json", "\"openapi\"")]
    [InlineData("/swagger/index.html", "swagger-ui")]
    [InlineData("/swagger/swagger-ui-bundle.js", "SwaggerUIBundle")]
    public async Task Swagger_DirectFromInternalIp_WithoutKey_ShouldBeServed(string path, string marker)
    {
        using var request = Build(path, ComposeIp);

        var response = await _client.SendAsync(request, CancellationToken.None);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(CancellationToken.None)).Should().Contain(marker);
    }

    [Fact]
    public async Task SwaggerRoot_DirectFromInternalIp_WithoutKey_ShouldRedirectToUi()
    {
        using var request = Build("/swagger", "127.0.0.1");

        var response = await _client.SendAsync(request, CancellationToken.None);

        response.StatusCode.Should().Be(HttpStatusCode.MovedPermanently);
        response.Headers.Location!.ToString().Should().Contain("index.html");
    }

    [Theory]
    [InlineData("/swagger")]
    [InlineData("/swagger/")]
    [InlineData("/swagger/index.html")]
    [InlineData("/swagger/swagger-ui-bundle.js")]
    [InlineData(JsonPath)]
    [InlineData("/Swagger/v1/swagger.json")]
    [InlineData("/SWAGGER/index.html")]
    [InlineData("/%53wagger/v1/swagger.json")]
    [InlineData("/%53wagger/index.html")]
    [InlineData("/swaggerindex.html")]
    public async Task Swagger_ThroughNginx_WithoutKey_ShouldReturn401(string path)
    {
        using var request = Build(
            path, ComposeIp,
            ("X-Real-IP", PublicIp), ("X-Forwarded-For", PublicIp),
            ("X-Forwarded-Proto", "https"), ("X-Forwarded-Prefix", "/api"));

        await AssertUnauthorizedAsync(request);
    }

    [Theory]
    [InlineData(PublicIp)]
    [InlineData(null)]
    public async Task Swagger_DirectFromNonInternalIp_WithoutKey_ShouldReturn401(string? ip)
    {
        using var request = Build(JsonPath, ip);

        await AssertUnauthorizedAsync(request);
    }

    [Theory]
    [InlineData(JsonPath)]
    [InlineData("/swagger/index.html")]
    public async Task Swagger_FromOutside_WithValidClientKey_ShouldReturn401(string path)
    {
        const string rawKey = "td_producao_cliente_valido_para_swagger";
        await SeedApiKeyAsync(rawKey);

        using var business = Build("/", PublicIp, (ApiTestFactory.ApiKeyHeader, rawKey));
        var businessResponse = await _client.SendAsync(business, CancellationToken.None);
        businessResponse.StatusCode.Should().Be(HttpStatusCode.OK, "a chave de cliente precisa autenticar de fato");

        using var request = Build(path, PublicIp, (ApiTestFactory.ApiKeyHeader, rawKey));

        await AssertUnauthorizedAsync(request);
    }

    [Fact]
    public async Task SwaggerUiOutsideSwaggerSegment_WithValidClientKey_ShouldNotBeServed()
    {
        const string rawKey = "td_producao_cliente_valido_fora_do_segmento";
        await SeedApiKeyAsync(rawKey);

        using var request = Build("/swaggerindex.html", PublicIp, (ApiTestFactory.ApiKeyHeader, rawKey));

        var response = await _client.SendAsync(request, CancellationToken.None);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync(CancellationToken.None)).Should().NotContain("swagger-ui");
    }

    [Theory]
    [InlineData(JsonPath)]
    [InlineData("/swagger/index.html")]
    public async Task Swagger_ThroughProxy_WithServiceKey_ShouldReturn200(string path)
    {
        using var request = Build(
            path, ComposeIp,
            ("X-Real-IP", PublicIp), ("X-Forwarded-For", PublicIp),
            (ApiTestFactory.ApiKeyHeader, ApiTestFactory.ValidApiKey));

        var response = await _client.SendAsync(request, CancellationToken.None);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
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

    private async Task AssertUnauthorizedAsync(HttpRequestMessage request)
    {
        var response = await _client.SendAsync(request, CancellationToken.None);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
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
