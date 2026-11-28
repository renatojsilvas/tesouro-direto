using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using TesouroDireto.Application.Importacao;
using TesouroDireto.Domain.Feriados;

namespace TesouroDireto.API.Tests.Integration;

[Collection("api")]
public sealed class ImportacaoEndpointsTests(ApiTestFactory factory) : IAsyncLifetime
{
    private readonly HttpClient _client = factory.CreateClient();
    private readonly HttpClient _authenticatedClient = factory.CreateAuthenticatedClient();

    public Task InitializeAsync() => factory.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task PostImportacao_WithoutApiKey_ShouldReturn401()
    {
        var response = await _client.PostAsync("/v1/importacao", null, CancellationToken.None);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task PostImportacaoFeriados_WithoutApiKey_ShouldReturn401()
    {
        var response = await _client.PostAsync("/v1/importacao/feriados", null, CancellationToken.None);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task PostImportacao_WithUrlNotConfigured_ShouldReturn200WithErrorCount()
    {
        var response = await _authenticatedClient.PostAsync("/v1/importacao", null, CancellationToken.None);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await response.Content.ReadFromJsonAsync<ImportResult>(cancellationToken: CancellationToken.None);
        result.Should().NotBeNull();
        result!.TitulosCriados.Should().Be(0);
        result.PrecosInseridos.Should().Be(0);
        result.LinhasComErro.Should().Be(1);
    }

    [Fact]
    public async Task PostImportacaoFeriados_WithUrlNotConfigured_ShouldReturn400WithErrorCode()
    {
        var response = await _authenticatedClient.PostAsync("/v1/importacao/feriados", null, CancellationToken.None);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(cancellationToken: CancellationToken.None);
        problem.Should().NotBeNull();
        problem!.Extensions["code"]!.ToString().Should().Be(FeriadoErrors.ImportUrlInvalida.Code);
    }
}
