using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TesouroDireto.API.Extensions;

namespace TesouroDireto.API.Tests.Integration;

public class ProductionApiTestFactory : ApiTestFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.UseEnvironment("Production");

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IDatabaseInitializer>();
            services.AddSingleton<IDatabaseInitializer, NoOpInitializer>();
            services.AddSingleton<IStartupFilter, RemoteIpStartupFilter>();
        });
    }

    private sealed class NoOpInitializer : IDatabaseInitializer
    {
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
}

public sealed class ProductionAuthFailureLimitApiTestFactory : ProductionApiTestFactory
{
    public ProductionAuthFailureLimitApiTestFactory()
    {
        ConfigOverrides = new Dictionary<string, string?>
        {
            ["RateLimiting:AuthFailure:PermitLimit"] = "3",
            ["RateLimiting:AuthFailure:WindowSeconds"] = "60",
        };
    }
}

public sealed class ProductionLegacyExcludedPathsApiTestFactory : ProductionApiTestFactory
{
    public ProductionLegacyExcludedPathsApiTestFactory()
    {
        ConfigOverrides = new Dictionary<string, string?>
        {
            ["ApiKey:ExcludedPaths:1"] = "/metrics",
            ["ApiKey:ExcludedPaths:2"] = "/swagger",
            ["Swagger:Enabled"] = "true",
        };
    }
}

public sealed class ProductionSwaggerEnabledApiTestFactory : ProductionApiTestFactory
{
    public ProductionSwaggerEnabledApiTestFactory()
    {
        ConfigOverrides = new Dictionary<string, string?>
        {
            ["Swagger:Enabled"] = "true",
        };
    }
}
