using MediatR;
using Microsoft.EntityFrameworkCore;
using TesouroDireto.Application.Common.Interfaces;
using TesouroDireto.Application.Feriados;
using TesouroDireto.Application.Tributos;
using TesouroDireto.Application.Usuarios;
using TesouroDireto.Domain.Common;
using TesouroDireto.Infrastructure.Persistence;

namespace TesouroDireto.API.Extensions;

public interface IDatabaseMigrator
{
    Task MigrateAsync(CancellationToken ct = default);
}

public sealed class EfCoreDatabaseMigrator(AppDbContext db) : IDatabaseMigrator
{
    public Task MigrateAsync(CancellationToken ct = default) => db.Database.MigrateAsync(ct);
}

public interface IDatabaseInitializer
{
    Task InitializeAsync(CancellationToken ct = default);
}

public sealed class DatabaseInitializer(
    IServiceScopeFactory scopeFactory,
    IHostEnvironment environment,
    ILogger<DatabaseInitializer> logger) : IDatabaseInitializer
{
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        if (environment.IsEnvironment("Testing"))
        {
            return;
        }

        using var scope = scopeFactory.CreateScope();
        var sp = scope.ServiceProvider;
        var metrics = sp.GetRequiredService<IBusinessMetrics>();

        var migrator = sp.GetRequiredService<IDatabaseMigrator>();
        await migrator.MigrateAsync(ct);

        var sender = sp.GetRequiredService<ISender>();

        var seed = await sender.Send(new SeedTributosCommand(), ct);
        if (seed.IsFailure)
        {
            throw new InvalidOperationException(
                $"Seed de tributos falhou no boot: {seed.Error.Code} {seed.Error.Description}");
        }

        var feriadoRead = sp.GetRequiredService<IFeriadoReadRepository>();
        await InitializeFeriadosAsync(feriadoRead, metrics, ct);

        var admin = await sender.Send(new SeedAdminCommand(), ct);
        if (admin.IsFailure)
        {
            logger.LogWarning(
                "Seed de admin no boot falhou (seguindo sem abortar): {Code} {Description}",
                admin.Error.Code, admin.Error.Description);
        }
    }

    private async Task InitializeFeriadosAsync(
        IFeriadoReadRepository feriadoRead, IBusinessMetrics metrics, CancellationToken ct)
    {
        Result<IReadOnlyCollection<DateOnly>> datas;
        try
        {
            datas = await feriadoRead.GetAllDatasAsync(ct);
        }
        catch (Exception ex)
        {
            ct.ThrowIfCancellationRequested();
            logger.LogWarning(ex, "Checagem de feriados no boot falhou (seguindo sem importar)");
            return;
        }

        if (datas.IsFailure)
        {
            logger.LogWarning(
                "Checagem de feriados no boot falhou (seguindo sem importar): {Code} {Description}",
                datas.Error.Code, datas.Error.Description);
        }
        else if (datas.Value.Count == 0)
        {
            await ImportFeriadosNoBootAsync(metrics, ct);
        }
        else
        {
            metrics.RecordFeriadosMaiorAno(datas.Value.Max().Year);
        }
    }

    private async Task ImportFeriadosNoBootAsync(IBusinessMetrics metrics, CancellationToken ct)
    {
        try
        {
            using var importScope = scopeFactory.CreateScope();
            var sender = importScope.ServiceProvider.GetRequiredService<ISender>();
            var import = await sender.Send(new ImportFeriadosCommand(), ct);
            if (import.IsSuccess)
            {
                return;
            }

            logger.LogWarning(
                "Import de feriados no primeiro boot falhou (seguindo sem abortar): {Code} {Description}",
                import.Error.Code, import.Error.Description);
        }
        catch (Exception ex)
        {
            ct.ThrowIfCancellationRequested();
            logger.LogWarning(ex, "Import de feriados no primeiro boot falhou (seguindo sem abortar)");
        }

        metrics.RecordFeriadosMaiorAno(0);
    }
}
