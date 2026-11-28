using System.Net;
using System.Security.Claims;
using Bunit;
using Bunit.TestDoubles;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TesouroDireto.Web.Components;
using TesouroDireto.Web.Components.Pages;
using TesouroDireto.Web.Services;

namespace TesouroDireto.Web.Tests;

public class TributosAdminOnlyTests : TestContext
{
    private const string TributoId = "22222222-2222-2222-2222-222222222222";
    private const string AdminSub = "sub-admin-tributos-42";

    private const string TributosComItemJson =
        $$"""
        [{"id":"{{TributoId}}","nome":"IOF","baseCalculo":"Rendimento","tipoCalculo":"TabelaDiaria","faixas":[],"ativo":true,"ordem":1,"cumulativo":false}]
        """;

    private FakeHttpMessageHandler ConfigureApi(
        Func<HttpRequestMessage, HttpResponseMessage>? post = null,
        Func<HttpRequestMessage, HttpResponseMessage>? put = null)
    {
        var handler = new FakeHttpMessageHandler()
            .When(HttpMethod.Get, "v1/configuracoes/tributos", FakeHttpMessageHandler.JsonResponse(HttpStatusCode.OK, TributosComItemJson));
        if (post is not null) handler.When(HttpMethod.Post, "v1/configuracoes/tributos", post);
        if (put is not null) handler.When(HttpMethod.Put, $"v1/configuracoes/tributos/{TributoId}", put);
        var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
        Services.AddSingleton(new TesouroApiClient(httpClient, new BoundedConditionalGetStore()));
        return handler;
    }

    private void Admin()
    {
        this.AddTestAuthorization()
            .SetAuthorized("admin@x")
            .SetRoles("Admin")
            .SetClaims(new Claim(ClaimTypes.NameIdentifier, AdminSub));
        Services.AddSingleton(new GoogleAuthAvailability(true));
        Services.AddScoped<IActingUserContext, ActingUserContext>();
    }

    private void AssertNaoRenderizaTributos(IRenderedComponent<Routes> cut)
    {
        cut.WaitForAssertion(() => cut.Find("[data-testid=nao-autorizado]"));
        cut.FindAll("[data-testid=tabela-tributos]").Should().BeEmpty();
        cut.FindAll("#novo-tributo").Should().BeEmpty();
        cut.FindAll("[data-testid=btn-editar]").Should().BeEmpty();
    }

    [Fact]
    public void RotaTributos_QuandoAnonimo_NaoRenderizaTributos()
    {
        this.AddTestAuthorization().SetNotAuthorized();
        Services.AddSingleton(new GoogleAuthAvailability(true));
        Services.AddScoped<IActingUserContext, ActingUserContext>();
        ConfigureApi();

        Services.GetRequiredService<NavigationManager>().NavigateTo("/tributos");
        var cut = RenderComponent<Routes>();

        AssertNaoRenderizaTributos(cut);
    }

    [Fact]
    public void RotaTributos_QuandoLogadoNaoAdmin_NaoRenderizaTributos()
    {
        this.AddTestAuthorization()
            .SetAuthorized("user@x")
            .SetClaims(new Claim(ClaimTypes.NameIdentifier, "sub-user"));
        Services.AddSingleton(new GoogleAuthAvailability(true));
        Services.AddScoped<IActingUserContext, ActingUserContext>();
        ConfigureApi();

        Services.GetRequiredService<NavigationManager>().NavigateTo("/tributos");
        var cut = RenderComponent<Routes>();

        AssertNaoRenderizaTributos(cut);
    }

    [Fact]
    public void RotaTributos_QuandoAdmin_RenderizaTributos()
    {
        Admin();
        ConfigureApi();

        Services.GetRequiredService<NavigationManager>().NavigateTo("/tributos");
        var cut = RenderComponent<Routes>();

        cut.WaitForAssertion(() =>
        {
            cut.Find("[data-testid=tabela-tributos]").TextContent.Should().Contain("IOF");
            cut.Find("#novo-tributo");
            cut.FindAll("[data-testid=nao-autorizado]").Should().BeEmpty();
        });
    }

    [Fact]
    public void Salvar_Criacao_EnviaHeaderActingUserSubDoAdmin()
    {
        Admin();
        HttpRequestMessage? capturada = null;
        ConfigureApi(post: r => { capturada = r; return FakeHttpMessageHandler.JsonResponse(HttpStatusCode.Created, "{}"); });

        var cut = RenderComponent<Tributos>();
        cut.WaitForAssertion(() => cut.Find("#novo-tributo"));
        cut.Find("#novo-tributo").Click();
        cut.Find("#nome").Change("X");
        cut.Find("[data-testid=btn-salvar]").Click();

        cut.WaitForAssertion(() => capturada.Should().NotBeNull());
        capturada!.Headers.GetValues("X-Acting-User-Sub").Should().ContainSingle().Which.Should().Be(AdminSub);
    }

    [Fact]
    public void Salvar_Edicao_EnviaHeaderActingUserSubDoAdmin()
    {
        Admin();
        HttpRequestMessage? capturada = null;
        ConfigureApi(put: r => { capturada = r; return FakeHttpMessageHandler.JsonResponse(HttpStatusCode.OK, "{}"); });

        var cut = RenderComponent<Tributos>();
        cut.WaitForAssertion(() => cut.Find("[data-testid=btn-editar]"));
        cut.Find("[data-testid=btn-editar]").Click();
        cut.Find("[data-testid=btn-salvar]").Click();

        cut.WaitForAssertion(() => capturada.Should().NotBeNull());
        capturada!.Headers.GetValues("X-Acting-User-Sub").Should().ContainSingle().Which.Should().Be(AdminSub);
    }

    [Fact]
    public void Salvar_QuandoApiDevolve403_ExibeMensagemDePermissao()
    {
        Admin();
        ConfigureApi(post: _ => FakeHttpMessageHandler.JsonResponse(HttpStatusCode.Forbidden, "{}"));

        var cut = RenderComponent<Tributos>();
        cut.WaitForAssertion(() => cut.Find("#novo-tributo"));
        cut.Find("#novo-tributo").Click();
        cut.Find("#nome").Change("X");
        cut.Find("[data-testid=btn-salvar]").Click();

        cut.WaitForAssertion(() =>
        {
            var t = cut.Find(".alert-danger").TextContent;
            t.Should().Contain("Você não tem permissão para alterar tributos.");
            t.Should().NotContain("HTTP 403");
        });
    }

    [Fact]
    public void Salvar_QuandoSemSub_NaoChamaApiEMostraErro()
    {
        this.AddTestAuthorization().SetAuthorized("admin@x").SetRoles("Admin");
        Services.AddScoped<IActingUserContext, ActingUserContext>();
        var chamou = false;
        ConfigureApi(post: _ => { chamou = true; return FakeHttpMessageHandler.JsonResponse(HttpStatusCode.Created, "{}"); });

        var cut = RenderComponent<Tributos>();
        cut.WaitForAssertion(() => cut.Find("#novo-tributo"));
        cut.Find("#novo-tributo").Click();
        cut.Find("#nome").Change("X");
        cut.Find("[data-testid=btn-salvar]").Click();

        cut.WaitForAssertion(() => cut.Find(".alert-danger"));
        chamou.Should().BeFalse();
    }
}
