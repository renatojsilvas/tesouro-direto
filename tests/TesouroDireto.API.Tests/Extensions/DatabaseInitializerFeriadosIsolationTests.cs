using System.Net;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using NSubstitute;
using TesouroDireto.API.Extensions;
using TesouroDireto.Application;
using TesouroDireto.Application.Feriados;
using TesouroDireto.Infrastructure;
using TesouroDireto.Infrastructure.Feriados;
using TesouroDireto.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

namespace TesouroDireto.API.Tests.Extensions;

public sealed class DatabaseInitializerFeriadosIsolationTests : IAsyncLifetime
{
    private const string RejectingConstraint = "ck_feriados_rejeita_insert";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:16-alpine").Build();

    public Task InitializeAsync() => _postgres.StartAsync();

    public Task DisposeAsync() => _postgres.DisposeAsync().AsTask();

    [Fact]
    public async Task InitializeAsync_WhenSavingFeriadosThrows_ShouldKeepBootingAndPersistAdmin()
    {
        await using var provider = BuildProvider();
        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.MigrateAsync();
            await db.Database.ExecuteSqlRawAsync(
                $"""ALTER TABLE "feriados" ADD CONSTRAINT {RejectingConstraint} CHECK (false)""");
        }

        var sut = BuildSut(provider);

        var act = () => sut.InitializeAsync();

        await act.Should().NotThrowAsync();
        using var verification = provider.CreateScope();
        var context = verification.ServiceProvider.GetRequiredService<AppDbContext>();
        (await context.Usuarios.CountAsync()).Should().Be(1);
        (await context.Feriados.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task InitializeAsync_WhenFeriadosQueryThrows_ShouldKeepBootingAndPersistAdmin()
    {
        await using var provider = BuildProvider();
        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.MigrateAsync();
            await db.Database.ExecuteSqlRawAsync(
                """ALTER TABLE "feriados" RENAME COLUMN "data" TO "data_quebrada" """);
        }

        var sut = BuildSut(provider);

        var act = () => sut.InitializeAsync();

        await act.Should().NotThrowAsync();
        using var verification = provider.CreateScope();
        var query = () => verification.ServiceProvider.GetRequiredService<IFeriadoReadRepository>()
            .GetAllDatasAsync(CancellationToken.None);
        (await query.Should().ThrowAsync<PostgresException>())
            .Which.SqlState.Should().Be(PostgresErrorCodes.UndefinedColumn);
        var context = verification.ServiceProvider.GetRequiredService<AppDbContext>();
        (await context.Usuarios.CountAsync()).Should().Be(1);
    }

    private static DatabaseInitializer BuildSut(IServiceProvider provider)
    {
        var environment = Substitute.For<IHostEnvironment>();
        environment.EnvironmentName.Returns("Production");

        return new DatabaseInitializer(
            provider.GetRequiredService<IServiceScopeFactory>(),
            environment,
            NullLogger<DatabaseInitializer>.Instance);
    }

    private ServiceProvider BuildProvider()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = _postgres.GetConnectionString(),
                ["FeriadoImport:Url"] = "https://example.com/feriados.xls",
                ["ADMIN_EMAIL"] = "admin@exemplo.com"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddApplication();
        services.AddInfrastructure(configuration);
        services.AddScoped<IDatabaseMigrator, EfCoreDatabaseMigrator>();
        services.AddHttpClient<IFeriadoImportService, FeriadoImportService>()
            .ConfigurePrimaryHttpMessageHandler(() => new SpreadsheetHandler(ReadTestXls()));

        return services.BuildServiceProvider();
    }

    private static byte[] ReadTestXls()
    {
        using var stream = typeof(DatabaseInitializerFeriadosIsolationTests).Assembly
            .GetManifestResourceStream("TesouroDireto.API.Tests.Feriados.feriados_test.xls")!;
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private sealed class SpreadsheetHandler(byte[] content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) });
    }
}
