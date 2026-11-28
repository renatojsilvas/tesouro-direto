using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using TesouroDireto.API.Contracts;
using TesouroDireto.Application.ApiKeys;
using TesouroDireto.Domain.Feriados;
using TesouroDireto.Domain.Usuarios;
using TesouroDireto.Infrastructure.Persistence;

namespace TesouroDireto.API.Tests.Integration;

[Collection("api")]
public sealed class ImportacaoServiceKeyOnlyEndpointsTests(ApiTestFactory factory) : IAsyncLifetime
{
    private const string ActingUserSubHeader = "X-Acting-User-Sub";

    private readonly HttpClient _serviceClient = factory.CreateAuthenticatedClient();

    public Task InitializeAsync() => factory.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<Usuario> SeedUsuarioAprovadoAsync(string email, string googleSub)
    {
        Usuario? criado = null;

        await factory.SeedAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();

            var usuario = Usuario.Create(
                Email.Create(email).Value,
                "Usuario Teste",
                PapelUsuario.User,
                new DateTimeOffset(2026, 8, 7, 9, 0, 0, TimeSpan.Zero),
                googleSub).Value;

            usuario.Aprovar(usuario.Id, new DateTimeOffset(2026, 8, 7, 10, 0, 0, TimeSpan.Zero));

            await db.Usuarios.AddAsync(usuario);
            await db.SaveChangesAsync();

            criado = usuario;
        });

        return criado!;
    }

    private async Task<string> GerarClientKeyAsync(Usuario dono)
    {
        using var createRequest = new HttpRequestMessage(HttpMethod.Post, "/v1/me/keys")
        {
            Content = JsonContent.Create(new CreateApiKeyRequest("Chave de Cliente Importacao"))
        };
        createRequest.Headers.Add(ActingUserSubHeader, dono.GoogleSub);

        var response = await _serviceClient.SendAsync(createRequest, CancellationToken.None);
        response.StatusCode.Should().Be(HttpStatusCode.Created);

        var gerada = await response.Content.ReadFromJsonAsync<GeneratedApiKeyDto>(cancellationToken: CancellationToken.None);
        return gerada!.Chave;
    }

    private async Task<HttpResponseMessage> AssertClientKeyProibidaAsync(string path, string email, string googleSub)
    {
        var dono = await SeedUsuarioAprovadoAsync(email, googleSub);
        var clientKey = await GerarClientKeyAsync(dono);

        using var clientKeyClient = factory.CreateClient();
        clientKeyClient.DefaultRequestHeaders.Add(ApiTestFactory.ApiKeyHeader, clientKey);

        var leituraResponse = await clientKeyClient.GetAsync("/v1/titulos", CancellationToken.None);
        leituraResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var clientKeyResponse = await clientKeyClient.PostAsync(path, null, CancellationToken.None);
        clientKeyResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        return await _serviceClient.PostAsync(path, null, CancellationToken.None);
    }

    [Fact]
    public async Task PostImportacao_ShouldReturn403ForClientKeyAndReachHandlerForServiceKey()
    {
        var serviceKeyResponse = await AssertClientKeyProibidaAsync(
            "/v1/importacao", "cliente-importacao@exemplo.com", "sub-cliente-importacao");

        serviceKeyResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = await serviceKeyResponse.Content.ReadFromJsonAsync<ProblemDetails>(
            cancellationToken: CancellationToken.None);
        problem!.Extensions["code"]!.ToString().Should().Be("CsvImport.UrlInvalida");
    }

    [Fact]
    public async Task PostImportacaoFeriados_ShouldReturn403ForClientKeyAndReachHandlerForServiceKey()
    {
        var serviceKeyResponse = await AssertClientKeyProibidaAsync(
            "/v1/importacao/feriados", "cliente-feriados@exemplo.com", "sub-cliente-feriados");

        serviceKeyResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = await serviceKeyResponse.Content.ReadFromJsonAsync<ProblemDetails>(
            cancellationToken: CancellationToken.None);
        problem!.Extensions["code"]!.ToString().Should().Be(FeriadoErrors.ImportUrlInvalida.Code);
    }
}
