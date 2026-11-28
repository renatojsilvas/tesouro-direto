using Bunit;
using Bunit.TestDoubles;
using FluentAssertions;
using TesouroDireto.Web.Components.Pages;

namespace TesouroDireto.Web.Tests;

public class HomeTests : TestContext
{
    [Fact]
    public void Home_QuandoAnonimo_NaoMostraCardNemLinkDeTributos()
    {
        this.AddTestAuthorization().SetNotAuthorized();

        var cut = RenderComponent<Home>();

        cut.FindAll("[data-testid=card-tributos]").Should().BeEmpty();
        cut.Markup.Should().NotContain("href=\"tributos\"");
    }

    [Fact]
    public void Home_QuandoLogadoNaoAdmin_NaoMostraCardNemLinkDeTributos()
    {
        this.AddTestAuthorization().SetAuthorized("user@x");

        var cut = RenderComponent<Home>();

        cut.FindAll("[data-testid=card-tributos]").Should().BeEmpty();
        cut.Markup.Should().NotContain("href=\"tributos\"");
    }

    [Fact]
    public void Home_QuandoAdmin_MostraCardDeTributos()
    {
        this.AddTestAuthorization().SetAuthorized("admin@x").SetRoles("Admin");

        var cut = RenderComponent<Home>();

        cut.FindAll("[data-testid=card-tributos]").Should().HaveCount(1);
        cut.Find("[data-testid=card-tributos]").GetAttribute("href").Should().Be("tributos");
    }
}
