using System.Net;
using System.Security.Claims;
using Bunit;
using Bunit.TestDoubles;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TesouroDireto.Web.Components.Pages;
using TesouroDireto.Web.Services;

namespace TesouroDireto.Web.Tests;

public class AdminTests : TestContext
{
    private const string PendentesComItemJson =
        """
        [{"id":"55555555-5555-5555-5555-555555555555","googleSub":"sub-pendente-1","email":"pendente@teste.com","nome":"Pendente Um","criadoEm":"2026-08-01T10:00:00Z"}]
        """;

    private const string AprovadosJson =
        """
        [{"id":"66666666-6666-6666-6666-666666666666","googleSub":"sub-admin-1","email":"admin@teste.com","nome":"Admin","papel":"Admin","aprovadoEm":"2026-08-01T10:00:00Z"},
         {"id":"77777777-7777-7777-7777-777777777777","googleSub":"sub-aprovado-1","email":"aprovado@teste.com","nome":"Aprovado Um","papel":"User","aprovadoEm":"2026-08-02T10:00:00Z"}]
        """;

    private void AutorizarAdmin()
    {
        this.AddTestAuthorization()
            .SetAuthorized("admin@x")
            .SetRoles("Admin")
            .SetClaims(new Claim(ClaimTypes.NameIdentifier, "sub-admin-1"));

        Services.AddScoped<IActingUserContext, ActingUserContext>();
    }

    private FakeHttpMessageHandler ConfigureApi(string getResponseJson, Func<string>? aprovadosJson = null)
    {
        var handler = new FakeHttpMessageHandler()
            .When(HttpMethod.Get, "v1/admin/usuarios", request =>
                FakeHttpMessageHandler.JsonResponse(
                    HttpStatusCode.OK,
                    request.RequestUri!.Query.Contains("aprovados=true") ? (aprovadosJson?.Invoke() ?? "[]") : getResponseJson));

        var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
        Services.AddSingleton(new TesouroApiClient(httpClient, new BoundedConditionalGetStore()));
        return handler;
    }

    [Fact]
    public void CarregamentoInicial_QuandoAdminLogado_RenderizaTabelaDePendentes()
    {
        AutorizarAdmin();
        ConfigureApi(PendentesComItemJson);

        var cut = RenderComponent<Admin>();

        cut.WaitForAssertion(() =>
            cut.Find("[data-testid=tabela-pendentes]").TextContent.Should().Contain("pendente@teste.com"));
    }

    [Fact]
    public void Aprovar_QuandoApiDevolveSucesso_Recarrega()
    {
        AutorizarAdmin();
        var handler = ConfigureApi(PendentesComItemJson);
        handler.When(
            HttpMethod.Post,
            "v1/admin/usuarios/sub-pendente-1/aprovar",
            FakeHttpMessageHandler.NoContentResponse());

        var cut = RenderComponent<Admin>();
        cut.WaitForAssertion(() => cut.Find("[data-testid=btn-aprovar]").Should().NotBeNull());

        cut.Find("[data-testid=btn-aprovar]").Click();

        cut.WaitForAssertion(() =>
            cut.Find("[data-testid=sucesso]").TextContent.Should().Contain("Usuário aprovado."));
    }

    [Fact]
    public void Desativar_QuandoApiDevolveSucesso_Recarrega()
    {
        AutorizarAdmin();
        var handler = ConfigureApi(PendentesComItemJson);
        handler.When(
            HttpMethod.Post,
            "v1/admin/usuarios/sub-pendente-1/desativar",
            FakeHttpMessageHandler.NoContentResponse());

        var cut = RenderComponent<Admin>();
        cut.WaitForAssertion(() => cut.Find("[data-testid=btn-desativar]").Should().NotBeNull());

        cut.Find("[data-testid=btn-desativar]").Click();

        cut.WaitForAssertion(() =>
            cut.Find("[data-testid=sucesso]").TextContent.Should().Contain("Usuário desativado."));
    }

    [Fact]
    public void Aprovados_RenderizaTabelaSemBotaoNaLinhaDoProprioAdmin()
    {
        AutorizarAdmin();
        ConfigureApi("[]", () => AprovadosJson);

        var cut = RenderComponent<Admin>();

        cut.WaitForAssertion(() =>
            cut.Find("[data-testid=tabela-aprovados]").TextContent.Should().Contain("aprovado@teste.com"));

        var linhas = cut.FindAll("[data-testid=tabela-aprovados] tbody tr");
        linhas.Should().HaveCount(2);
        linhas.Single(l => l.TextContent.Contains("admin@teste.com"))
            .QuerySelectorAll("[data-testid=btn-desativar-aprovado]").Should().BeEmpty();
        linhas.Single(l => l.TextContent.Contains("aprovado@teste.com"))
            .QuerySelectorAll("[data-testid=btn-desativar-aprovado]").Should().HaveCount(1);
    }

    [Fact]
    public void DesativarAprovado_ChamaRotaCertaERecarregaListaSemOUsuario()
    {
        AutorizarAdmin();
        var aprovadosAtuais = AprovadosJson;
        var handler = ConfigureApi("[]", () => aprovadosAtuais);
        var desativados = new List<string>();
        handler.When(HttpMethod.Post, "v1/admin/usuarios/sub-aprovado-1/desativar", request =>
        {
            desativados.Add(request.RequestUri!.AbsolutePath);
            aprovadosAtuais = """
                [{"id":"66666666-6666-6666-6666-666666666666","googleSub":"sub-admin-1","email":"admin@teste.com","nome":"Admin","papel":"Admin","aprovadoEm":"2026-08-01T10:00:00Z"}]
                """;
            return FakeHttpMessageHandler.NoContentResponse();
        });

        var cut = RenderComponent<Admin>();
        cut.WaitForAssertion(() => cut.Find("[data-testid=btn-desativar-aprovado]").Should().NotBeNull());

        cut.Find("[data-testid=btn-desativar-aprovado]").Click();

        cut.WaitForAssertion(() =>
        {
            cut.Find("[data-testid=sucesso]").TextContent.Should().Contain("Usuário desativado.");
            cut.Find("[data-testid=tabela-aprovados]").TextContent.Should().NotContain("aprovado@teste.com");
        });
        desativados.Should().ContainSingle().Which.Should().EndWith("/v1/admin/usuarios/sub-aprovado-1/desativar");
    }
}
