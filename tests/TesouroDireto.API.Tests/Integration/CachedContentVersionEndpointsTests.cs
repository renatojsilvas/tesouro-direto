extern alias WebApp;

using System.Net;
using System.Net.Http.Json;
using System.Text;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TesouroDireto.API.Contracts;
using TesouroDireto.Application.Tributos;
using TesouroDireto.Domain.Titulos;
using TesouroDireto.Domain.Tributos;
using TesouroDireto.Infrastructure.Caching;
using TesouroDireto.Infrastructure.Persistence;
using WebApp::TesouroDireto.Web.Contracts;
using WebApp::TesouroDireto.Web.Services;

namespace TesouroDireto.API.Tests.Integration;

[Collection("api-content-version-cache")]
public sealed class CachedContentVersionEndpointsTests(CachedContentVersionApiTestFactory factory) : IAsyncLifetime
{
    private const string TributosPath = "/v1/configuracoes/tributos";
    private const string CsvHeader = "TipoTitulo;DataVencimento;DataBase;TaxaCompra;TaxaVenda;PuCompra;PuVenda;PuBase";
    private const string PrimeiraLinha = "Tesouro Prefixado 2027;01/01/2027;02/01/2023;13,12;13,18;756,43;755,39;756,43";
    private const string SegundaLinha = "Tesouro Prefixado 2027;01/01/2027;03/01/2023;13,20;13,26;757,43;756,39;757,43";
    private const string LinhaNoMesmoDia = "Tesouro Prefixado 2029;01/01/2029;02/01/2023;13,30;13,36;600,43;599,39;600,43";

    private readonly HttpClient _client = factory.CreateAuthenticatedClient();

    public Task InitializeAsync() => factory.ResetAsync();

    public Task DisposeAsync()
    {
        factory.ClearCsvSource();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task ContentVersionCache_InThisFactory_ShouldHideDirectInsertUntilTtlElapses()
    {
        var etag = await GetEtagAsync("/v1/titulos");

        await factory.SeedAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var titulo = Titulo.Create(
                TipoTitulo.TesouroSelic, DataVencimento.Create(new DateOnly(2029, 3, 1)).Value).Value;
            await db.Titulos.AddAsync(titulo);
            await db.SaveChangesAsync();
        });

        (await ConditionalGetAsync("/v1/titulos", etag)).StatusCode.Should().Be(HttpStatusCode.NotModified);

        factory.AdvanceTime(CachedContentVersionApiTestFactory.ContentVersionTtl + TimeSpan.FromSeconds(1));

        (await ConditionalGetAsync("/v1/titulos", etag)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Put_WithContentVersionCache_ShouldBeVisibleOnTheNextConditionalReadOfListAndById()
    {
        var admin = await ActingUserSeed.SeedAdminAsync(factory);
        var id = await SeedTributoAsync("IR Cache Put");
        var byId = $"{TributosPath}/{id}";
        var listEtag = await GetEtagAsync(TributosPath);
        var byIdEtag = await GetEtagAsync(byId);
        await AssertNotModifiedAsync(TributosPath, listEtag);
        await AssertNotModifiedAsync(byId, byIdEtag);

        var update = await ActingUserSeed.SendAsync(
            _client, HttpMethod.Put, byId,
            new { Ativo = true, Faixas = new[] { new FaixaDto(0, 180, null, 15m) } }, admin.GoogleSub);
        update.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var list = await AssertModifiedAsync(TributosPath, listEtag);
        (await list.Content.ReadFromJsonAsync<List<TributoDto>>())
            .Should().ContainSingle().Which.Faixas.Should().ContainSingle().Which.Aliquota.Should().Be(15m);

        var single = await AssertModifiedAsync(byId, byIdEtag);
        (await single.Content.ReadFromJsonAsync<TributoDto>())!
            .Faixas.Should().ContainSingle().Which.Aliquota.Should().Be(15m);
    }

    [Fact]
    public async Task Post_WithContentVersionCache_ShouldBeVisibleOnTheNextConditionalReadOfListAndById()
    {
        var admin = await ActingUserSeed.SeedAdminAsync(factory);
        var existingId = await SeedTributoAsync("IR Cache Post");
        var existingById = $"{TributosPath}/{existingId}";
        var listEtag = await GetEtagAsync(TributosPath);
        var byIdEtag = await GetEtagAsync(existingById);
        await AssertNotModifiedAsync(TributosPath, listEtag);
        await AssertNotModifiedAsync(existingById, byIdEtag);

        var create = await ActingUserSeed.SendAsync(
            _client, HttpMethod.Post, TributosPath,
            new CreateTributoRequest(
                "Tributo Novo", BaseCalculo.Rendimento, TipoCalculo.FaixaPorDias,
                [new FaixaDto(0, 30, null, 5m)], 2, false),
            admin.GoogleSub);
        create.StatusCode.Should().Be(HttpStatusCode.Created);

        var list = await AssertModifiedAsync(TributosPath, listEtag);
        (await list.Content.ReadFromJsonAsync<List<TributoDto>>())!
            .Select(t => t.Nome).Should().Equal("IR Cache Post", "Tributo Novo");

        await AssertModifiedAsync(existingById, byIdEtag);

        var created = await _client.GetAsync(create.Headers.Location, CancellationToken.None);
        created.StatusCode.Should().Be(HttpStatusCode.OK);
        (await created.Content.ReadFromJsonAsync<TributoDto>())!.Nome.Should().Be("Tributo Novo");
    }

    [Fact]
    public async Task Get_BetweenCommitAndInvalidation_ShouldNotLeaveClientHoldingStaleBodyWithCurrentEtag()
    {
        await SeedTributoAsync("IR Corrida");
        await AssertAliquotaAsync(await _client.GetAsync(TributosPath, CancellationToken.None), 22.5m);

        await UpdateAliquotaDirectlyAsync(15);

        var inWindow = await _client.GetAsync(TributosPath, CancellationToken.None);
        await AssertAliquotaAsync(inWindow, 22.5m);
        var etagFromWindow = inWindow.Headers.ETag!.Tag;

        factory.Services.GetRequiredService<MemoryCacheInvalidator>().InvalidateTributos();

        var afterInvalidation = await AssertModifiedAsync(TributosPath, etagFromWindow);
        await AssertAliquotaAsync(afterInvalidation, 15m);
    }

    [Fact]
    public async Task PostImportacao_WithContentVersionCache_ShouldChangeEtagOfTituloAndPrecoRoutes()
    {
        await ImportAsync(PrimeiraLinha);
        factory.AdvanceTime(CachedContentVersionApiTestFactory.ContentVersionTtl + TimeSpan.FromSeconds(1));

        var titulos = await _client.GetFromJsonAsync<List<TituloCodigoResponse>>("/v1/titulos");
        var codigo = titulos.Should().ContainSingle().Which.Codigo;
        string[] routes =
        [
            "/v1/titulos",
            $"/v1/titulos/{codigo}",
            $"/v1/titulos/{codigo}/precos",
            $"/v1/titulos/{codigo}/preco-atual",
            "/v1/precos?dataBase=2023-01-02"
        ];

        var etags = new Dictionary<string, string>();
        foreach (var route in routes)
        {
            etags[route] = await GetEtagAsync(route);
            await AssertNotModifiedAsync(route, etags[route]);
        }

        await ImportAsync(PrimeiraLinha, SegundaLinha, LinhaNoMesmoDia);
        factory.AdvanceTime(CachedContentVersionApiTestFactory.ContentVersionTtl + TimeSpan.FromSeconds(1));

        foreach (var route in routes)
        {
            var response = await AssertModifiedAsync(route, etags[route]);
            response.Headers.ETag!.Tag.Should().NotBe(etags[route], route);
        }
    }

    [Fact]
    public async Task WebApiClient_AfterPutOfTributo_ShouldReadTheNewValue()
    {
        var admin = await ActingUserSeed.SeedAdminAsync(factory);
        var id = await SeedTributoAsync("IR Site");
        var recorder = new StatusRecorder();
        using var httpClient = factory.CreateDefaultClient(recorder);
        httpClient.DefaultRequestHeaders.Add(ApiTestFactory.ApiKeyHeader, ApiTestFactory.ValidApiKey);
        var webClient = new TesouroApiClient(httpClient, new BoundedConditionalGetStore());
        const string uri = "v1/configuracoes/tributos";

        var first = await webClient.GetAsync<List<TributoItem>>(uri);
        var cached = await webClient.GetAsync<List<TributoItem>>(uri);

        first.Should().ContainSingle().Which.Faixas.Should().ContainSingle().Which.Aliquota.Should().Be(22.5m);
        cached.Should().ContainSingle().Which.Faixas.Should().ContainSingle().Which.Aliquota.Should().Be(22.5m);
        recorder.Statuses.Should().Equal(HttpStatusCode.OK, HttpStatusCode.NotModified);

        var update = await webClient.PutAsync<object>(
            $"{uri}/{id}",
            new { ativo = true, faixas = new[] { new FaixaDto(0, 180, null, 15m) } },
            admin.GoogleSub);
        update.StatusCode.Should().Be((int)HttpStatusCode.NoContent);

        var afterPut = await webClient.GetAsync<List<TributoItem>>(uri);

        afterPut.Should().ContainSingle().Which.Faixas.Should().ContainSingle().Which.Aliquota.Should().Be(15m);
        recorder.Statuses.Should().Equal(
            HttpStatusCode.OK, HttpStatusCode.NotModified, HttpStatusCode.NoContent, HttpStatusCode.OK);
    }

    private async Task<Guid> SeedTributoAsync(string nome)
    {
        var id = Guid.Empty;

        await factory.SeedAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var faixas = new[] { Faixa.Create(0, 180, null, 22.5m).Value };
            var tributo = Tributo.Create(nome, BaseCalculo.Rendimento, TipoCalculo.FaixaPorDias, faixas, 1, false).Value;
            await db.Tributos.AddAsync(tributo);
            await db.SaveChangesAsync();
            id = tributo.Id;
        });

        return id;
    }

    private Task UpdateAliquotaDirectlyAsync(int aliquota) =>
        factory.SeedAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var affected = await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE tributo_faixas SET aliquota = {aliquota}");
            affected.Should().Be(1);
        });

    private async Task ImportAsync(params string[] rows)
    {
        var csv = string.Join('\n', rows.Prepend(CsvHeader)) + "\n";
        factory.UseCsvSource(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(csv, Encoding.UTF8, "text/csv")
        });

        var response = await _client.PostAsync("/v1/importacao", null, CancellationToken.None);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private async Task<string> GetEtagAsync(string uri)
    {
        var response = await _client.GetAsync(uri, CancellationToken.None);
        response.StatusCode.Should().Be(HttpStatusCode.OK, uri);
        return response.Headers.ETag!.Tag;
    }

    private async Task<HttpResponseMessage> ConditionalGetAsync(string uri, string etag)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.TryAddWithoutValidation("If-None-Match", etag);
        return await _client.SendAsync(request, CancellationToken.None);
    }

    private async Task AssertNotModifiedAsync(string uri, string etag)
    {
        var response = await ConditionalGetAsync(uri, etag);
        response.StatusCode.Should().Be(HttpStatusCode.NotModified, uri);
    }

    private async Task<HttpResponseMessage> AssertModifiedAsync(string uri, string etag)
    {
        var response = await ConditionalGetAsync(uri, etag);
        response.StatusCode.Should().Be(HttpStatusCode.OK, uri);
        response.Headers.ETag!.Tag.Should().NotBe(etag, uri);
        return response;
    }

    private static async Task AssertAliquotaAsync(HttpResponseMessage response, decimal aliquota)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var tributos = await response.Content.ReadFromJsonAsync<List<TributoDto>>();
        tributos.Should().ContainSingle().Which.Faixas.Should().ContainSingle().Which.Aliquota.Should().Be(aliquota);
    }

    private sealed record TituloCodigoResponse(string Codigo);

    private sealed class StatusRecorder : DelegatingHandler
    {
        public List<HttpStatusCode> Statuses { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            Statuses.Add(response.StatusCode);
            return response;
        }
    }
}
