using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TesouroDireto.API.Contracts;
using TesouroDireto.Application.ApiKeys;
using TesouroDireto.Application.Tributos;
using TesouroDireto.Domain.Tributos;
using TesouroDireto.Domain.Usuarios;
using TesouroDireto.Infrastructure.Persistence;

namespace TesouroDireto.API.Tests.Integration;

[Collection("api")]
public sealed class TributosAdminOnlyEndpointsTests(ApiTestFactory factory) : IAsyncLifetime
{
    private const string Path = "/v1/configuracoes/tributos";

    private readonly HttpClient _serviceClient = factory.CreateAuthenticatedClient();

    public Task InitializeAsync() => factory.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private static CreateTributoCommand NovoTributo(string nome) => new(
        nome,
        BaseCalculo.Rendimento,
        TipoCalculo.TabelaDiaria,
        [new FaixaDto(0, 29, null, 96m), new FaixaDto(null, null, 29, 0m)],
        1,
        false);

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

    private async Task<HttpClient> CriarClienteComChaveTdAsync(Usuario dono)
    {
        var response = await ActingUserSeed.SendAsync(
            _serviceClient, HttpMethod.Post, "/v1/me/keys", new CreateApiKeyRequest("Chave Tributos"), dono.GoogleSub);
        response.StatusCode.Should().Be(HttpStatusCode.Created);

        var gerada = await response.Content.ReadFromJsonAsync<GeneratedApiKeyDto>(cancellationToken: CancellationToken.None);
        gerada!.Chave.Should().StartWith("td_");

        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(ApiTestFactory.ApiKeyHeader, gerada.Chave);
        return client;
    }

    private async Task<List<TributoDto>> ListarAsync()
    {
        var response = await _serviceClient.GetAsync(Path, CancellationToken.None);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<List<TributoDto>>(cancellationToken: CancellationToken.None))!;
    }

    [Fact]
    public async Task Post_WithClientKeyAndValidAdminSub_ShouldReturn403AndNotCreate()
    {
        var admin = await ActingUserSeed.SeedAdminAsync(factory);
        using var clientKey = await CriarClienteComChaveTdAsync(admin);

        var response = await ActingUserSeed.SendAsync(clientKey, HttpMethod.Post, Path, NovoTributo("Tributo Cliente"), admin.GoogleSub);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ListarAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Post_WithServiceKeyWithoutActingSub_ShouldReturn403AndNotCreate()
    {
        await ActingUserSeed.SeedAdminAsync(factory);

        var response = await ActingUserSeed.SendAsync(_serviceClient, HttpMethod.Post, Path, NovoTributo("Tributo Sem Sub"), null);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ListarAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Post_WithServiceKeyAndCommonUserSub_ShouldReturn403AndNotCreate()
    {
        var comum = await ActingUserSeed.SeedUsuarioAsync(factory, "comum-tributos@exemplo.com", "sub-comum-tributos", PapelUsuario.User);

        var response = await ActingUserSeed.SendAsync(_serviceClient, HttpMethod.Post, Path, NovoTributo("Tributo Comum"), comum.GoogleSub);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ListarAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Post_WithServiceKeyAndAdminSub_ShouldReturn201AndTributoExists()
    {
        var admin = await ActingUserSeed.SeedAdminAsync(factory);

        var response = await ActingUserSeed.SendAsync(_serviceClient, HttpMethod.Post, Path, NovoTributo("Tributo Admin"), admin.GoogleSub);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await ListarAsync()).Select(t => t.Nome).Should().Equal("Tributo Admin");
    }

    [Fact]
    public async Task Put_WithClientKeyAndValidAdminSub_ShouldReturn403AndNotChange()
    {
        var admin = await ActingUserSeed.SeedAdminAsync(factory);
        var id = await SeedTributoAsync("IR Put Cliente");
        using var clientKey = await CriarClienteComChaveTdAsync(admin);

        var response = await ActingUserSeed.SendAsync(
            clientKey, HttpMethod.Put, $"{Path}/{id}", new { Ativo = false, Faixas = new[] { new FaixaDto(0, 360, null, 15m) } }, admin.GoogleSub);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await AssertTributoInalteradoAsync(id);
    }

    [Fact]
    public async Task Put_WithServiceKeyWithoutActingSub_ShouldReturn403AndNotChange()
    {
        await ActingUserSeed.SeedAdminAsync(factory);
        var id = await SeedTributoAsync("IR Put Sem Sub");

        var response = await ActingUserSeed.SendAsync(
            _serviceClient, HttpMethod.Put, $"{Path}/{id}", new { Ativo = false, Faixas = new[] { new FaixaDto(0, 360, null, 15m) } }, null);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await AssertTributoInalteradoAsync(id);
    }

    [Fact]
    public async Task Put_WithServiceKeyAndCommonUserSub_ShouldReturn403AndNotChange()
    {
        var comum = await ActingUserSeed.SeedUsuarioAsync(factory, "comum-put@exemplo.com", "sub-comum-put", PapelUsuario.User);
        var id = await SeedTributoAsync("IR Put Comum");

        var response = await ActingUserSeed.SendAsync(
            _serviceClient, HttpMethod.Put, $"{Path}/{id}", new { Ativo = false, Faixas = new[] { new FaixaDto(0, 360, null, 15m) } }, comum.GoogleSub);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await AssertTributoInalteradoAsync(id);
    }

    [Fact]
    public async Task Put_WithServiceKeyAndAdminSub_ShouldReturn204AndTributoChanged()
    {
        var admin = await ActingUserSeed.SeedAdminAsync(factory);
        var id = await SeedTributoAsync("IR Put Admin");

        var response = await ActingUserSeed.SendAsync(
            _serviceClient, HttpMethod.Put, $"{Path}/{id}", new { Ativo = false, Faixas = new[] { new FaixaDto(0, 360, null, 15m) } }, admin.GoogleSub);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var dto = (await ListarAsync()).Single(t => t.Id == id);
        dto.Ativo.Should().BeFalse();
        dto.Faixas.Should().ContainSingle().Which.Aliquota.Should().Be(15m);
    }

    [Fact]
    public async Task Get_WithClientKey_ShouldStillReturn200()
    {
        var dono = await ActingUserSeed.SeedUsuarioAsync(factory, "dono-get@exemplo.com", "sub-dono-get", PapelUsuario.User);
        using var clientKey = await CriarClienteComChaveTdAsync(dono);
        var id = await SeedTributoAsync("IR Get Cliente");

        (await clientKey.GetAsync(Path, CancellationToken.None)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await clientKey.GetAsync($"{Path}/{id}", CancellationToken.None)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private async Task AssertTributoInalteradoAsync(Guid id)
    {
        var dto = (await ListarAsync()).Single(t => t.Id == id);
        dto.Ativo.Should().BeTrue();
        dto.Faixas.Should().ContainSingle().Which.Aliquota.Should().Be(22.5m);
    }
}
