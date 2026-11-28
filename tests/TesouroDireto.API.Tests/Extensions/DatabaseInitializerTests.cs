using System.Net;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NSubstitute.Core;
using TesouroDireto.API.Extensions;
using TesouroDireto.Application;
using TesouroDireto.Application.Common.Interfaces;
using TesouroDireto.Application.Feriados;
using TesouroDireto.Application.Tributos;
using TesouroDireto.Application.Usuarios;
using TesouroDireto.Domain.Common;
using TesouroDireto.Domain.Feriados;
using TesouroDireto.Domain.Tributos;
using TesouroDireto.Domain.Usuarios;
using TesouroDireto.Infrastructure;
using TesouroDireto.Infrastructure.Feriados;

namespace TesouroDireto.API.Tests.Extensions;

public sealed class DatabaseInitializerTests
{
    private readonly ISender _sender = Substitute.For<ISender>();
    private readonly IFeriadoReadRepository _feriadoReadRepository = Substitute.For<IFeriadoReadRepository>();
    private readonly IDatabaseMigrator _migrator = Substitute.For<IDatabaseMigrator>();
    private readonly ILogger<DatabaseInitializer> _logger = Substitute.For<ILogger<DatabaseInitializer>>();

    private readonly IBusinessMetrics _metrics = Substitute.For<IBusinessMetrics>();
    private int _metricsResolutions;

    private DatabaseInitializer BuildSut(string environmentName)
    {
        var services = new ServiceCollection();
        services.AddSingleton(_sender);
        services.AddSingleton(_feriadoReadRepository);
        services.AddSingleton(_migrator);
        services.AddSingleton(_ =>
        {
            _metricsResolutions++;
            return _metrics;
        });
        var provider = services.BuildServiceProvider();

        var environment = Substitute.For<IHostEnvironment>();
        environment.EnvironmentName.Returns(environmentName);

        return new DatabaseInitializer(
            provider.GetRequiredService<IServiceScopeFactory>(),
            environment,
            _logger);
    }

    [Fact]
    public async Task InitializeAsync_HappyPath_MigratesSeedsAndImportsFeriados()
    {
        var sut = BuildSut("Production");

        _sender.Send(Arg.Any<SeedTributosCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        _sender.Send(Arg.Any<SeedAdminCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        _feriadoReadRepository.GetAllDatasAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyCollection<DateOnly>>.Success(Array.Empty<DateOnly>()));
        _sender.Send(Arg.Any<ImportFeriadosCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result<ImportFeriadosResult>.Success(new ImportFeriadosResult(0, 0)));

        var act = () => sut.InitializeAsync();

        await act.Should().NotThrowAsync();
        await _migrator.Received(1).MigrateAsync(Arg.Any<CancellationToken>());
        await _sender.Received(1).Send(Arg.Any<SeedTributosCommand>(), Arg.Any<CancellationToken>());
        await _sender.Received(1).Send(Arg.Any<ImportFeriadosCommand>(), Arg.Any<CancellationToken>());
        await _sender.Received(1).Send(Arg.Any<SeedAdminCommand>(), Arg.Any<CancellationToken>());
        _metrics.DidNotReceive().RecordFeriadosMaiorAno(Arg.Any<int>());
    }

    [Fact]
    public async Task InitializeAsync_WhenSeedTributosFails_ThrowsAndSkipsFeriadosImport()
    {
        var sut = BuildSut("Production");

        _sender.Send(Arg.Any<SeedTributosCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure(new Error("Tributos.Error", "Seed quebrado")));
        _feriadoReadRepository.GetAllDatasAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyCollection<DateOnly>>.Success(Array.Empty<DateOnly>()));
        _sender.Send(Arg.Any<ImportFeriadosCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result<ImportFeriadosResult>.Success(new ImportFeriadosResult(0, 0)));

        var act = () => sut.InitializeAsync();

        await act.Should().ThrowAsync<InvalidOperationException>();
        await _sender.DidNotReceive().Send(Arg.Any<ImportFeriadosCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task InitializeAsync_WhenFeriadosImportFails_DoesNotThrowAndLogsWarning()
    {
        var sut = BuildSut("Production");

        _sender.Send(Arg.Any<SeedTributosCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        _sender.Send(Arg.Any<SeedAdminCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        _feriadoReadRepository.GetAllDatasAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyCollection<DateOnly>>.Success(Array.Empty<DateOnly>()));
        _sender.Send(Arg.Any<ImportFeriadosCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result<ImportFeriadosResult>.Failure(new Error("Feriados.Error", "Import quebrado")));

        var act = () => sut.InitializeAsync();

        await act.Should().NotThrowAsync();
        await _sender.Received(1).Send(Arg.Any<ImportFeriadosCommand>(), Arg.Any<CancellationToken>());

        var warningCalls = _logger.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(ILogger.Log))
            .Where(c => (LogLevel)c.GetArguments()[0]! == LogLevel.Warning)
            .ToList();

        warningCalls.Should().ContainSingle(c =>
            c.GetArguments()[2]!.ToString()!.Contains("Import de feriados no primeiro boot falhou"));
        _metrics.Received(1).RecordFeriadosMaiorAno(0);
        await _sender.Received(1).Send(Arg.Any<SeedAdminCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task InitializeAsync_WhenFeriadosImportThrows_LogsWarningPublishesZeroAndSeedsAdmin()
    {
        var sut = BuildSut("Production");
        GivenEmptyFeriadosAndSuccessfulSeeds();
        _sender.Send(Arg.Any<ImportFeriadosCommand>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<Result<ImportFeriadosResult>>(new InvalidOperationException("query failed")));

        var act = () => sut.InitializeAsync();

        await act.Should().NotThrowAsync();
        _logger.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(ILogger.Log))
            .Where(c => (LogLevel)c.GetArguments()[0]! == LogLevel.Warning)
            .Should().ContainSingle(c =>
                c.GetArguments()[2]!.ToString()!.Contains("Import de feriados no primeiro boot falhou"));
        _metrics.Received(1).RecordFeriadosMaiorAno(0);
        await _sender.Received(1).Send(Arg.Any<SeedAdminCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task InitializeAsync_WhenCallerCancelsDuringFeriadosImport_Propagates()
    {
        var sut = BuildSut("Production");
        GivenEmptyFeriadosAndSuccessfulSeeds();
        using var cancellation = new CancellationTokenSource();
        _sender.Send(Arg.Any<ImportFeriadosCommand>(), Arg.Any<CancellationToken>())
            .Returns<Task<Result<ImportFeriadosResult>>>(_ =>
            {
                cancellation.Cancel();
                throw new OperationCanceledException(cancellation.Token);
            });

        var act = () => sut.InitializeAsync(cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _metrics.DidNotReceive().RecordFeriadosMaiorAno(Arg.Any<int>());
        await _sender.DidNotReceive().Send(Arg.Any<SeedAdminCommand>(), Arg.Any<CancellationToken>());
    }

    private void GivenEmptyFeriadosAndSuccessfulSeeds()
    {
        _sender.Send(Arg.Any<SeedTributosCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        _sender.Send(Arg.Any<SeedAdminCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        _feriadoReadRepository.GetAllDatasAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyCollection<DateOnly>>.Success(Array.Empty<DateOnly>()));
    }

    [Fact]
    public async Task InitializeAsync_WhenFeriadosCheckFails_DoesNotThrowLogsWarningAndSkipsImport()
    {
        var sut = BuildSut("Production");

        _sender.Send(Arg.Any<SeedTributosCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        _sender.Send(Arg.Any<SeedAdminCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        _feriadoReadRepository.GetAllDatasAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyCollection<DateOnly>>.Failure(new Error("Feriados.Error", "Checagem quebrada")));

        var act = () => sut.InitializeAsync();

        await act.Should().NotThrowAsync();
        await _sender.DidNotReceive().Send(Arg.Any<ImportFeriadosCommand>(), Arg.Any<CancellationToken>());

        var warningCalls = _logger.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(ILogger.Log))
            .Where(c => (LogLevel)c.GetArguments()[0]! == LogLevel.Warning)
            .ToList();

        warningCalls.Should().ContainSingle(c =>
            c.GetArguments()[2]!.ToString()!.Contains("Checagem de feriados no boot falhou"));
        _metricsResolutions.Should().Be(1);
        _metrics.DidNotReceive().RecordFeriadosMaiorAno(Arg.Any<int>());
    }

    [Fact]
    public async Task InitializeAsync_WhenFeriadosCheckThrows_LogsWarningWithExceptionSkipsImportAndSeedsAdmin()
    {
        var sut = BuildSut("Production");
        GivenEmptyFeriadosAndSuccessfulSeeds();
        var exception = new InvalidOperationException("column does not exist");
        _feriadoReadRepository.GetAllDatasAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromException<Result<IReadOnlyCollection<DateOnly>>>(exception));

        var act = () => sut.InitializeAsync();

        await act.Should().NotThrowAsync();
        _logger.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(ILogger.Log))
            .Where(c => (LogLevel)c.GetArguments()[0]! == LogLevel.Warning)
            .Should().ContainSingle(c =>
                c.GetArguments()[2]!.ToString()!.Contains("Checagem de feriados no boot falhou")
                && ReferenceEquals(c.GetArguments()[3], exception));
        await _sender.DidNotReceive().Send(Arg.Any<ImportFeriadosCommand>(), Arg.Any<CancellationToken>());
        _metrics.DidNotReceive().RecordFeriadosMaiorAno(Arg.Any<int>());
        await _sender.Received(1).Send(Arg.Any<SeedAdminCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task InitializeAsync_WhenCallerCancelsDuringFeriadosCheck_Propagates()
    {
        var sut = BuildSut("Production");
        GivenEmptyFeriadosAndSuccessfulSeeds();
        using var cancellation = new CancellationTokenSource();
        _feriadoReadRepository.GetAllDatasAsync(Arg.Any<CancellationToken>())
            .Returns<Task<Result<IReadOnlyCollection<DateOnly>>>>(_ =>
            {
                cancellation.Cancel();
                throw new OperationCanceledException(cancellation.Token);
            });

        var act = () => sut.InitializeAsync(cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _metrics.DidNotReceive().RecordFeriadosMaiorAno(Arg.Any<int>());
        await _sender.DidNotReceive().Send(Arg.Any<SeedAdminCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task InitializeAsync_WhenFeriadosAlreadySeeded_SkipsImportSilently()
    {
        var sut = BuildSut("Production");

        _sender.Send(Arg.Any<SeedTributosCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        _sender.Send(Arg.Any<SeedAdminCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        _feriadoReadRepository.GetAllDatasAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyCollection<DateOnly>>.Success(
                new[] { new DateOnly(2031, 1, 1), new DateOnly(2079, 12, 25), new DateOnly(2026, 1, 1) }));

        var act = () => sut.InitializeAsync();

        await act.Should().NotThrowAsync();
        await _sender.Received(1).Send(Arg.Any<SeedTributosCommand>(), Arg.Any<CancellationToken>());
        await _sender.DidNotReceive().Send(Arg.Any<ImportFeriadosCommand>(), Arg.Any<CancellationToken>());
        _metricsResolutions.Should().Be(1);
        _metrics.Received(1).RecordFeriadosMaiorAno(2079);
        _metrics.DidNotReceive().RecordFeriadosImportRun(Arg.Any<string>());
    }

    [Fact]
    public async Task InitializeAsync_WithRealPipelineAndFailingDownload_ContinuesBootAndSeedsAdmin()
    {
        var usuarios = Substitute.For<IUsuarioWriteRepository>();
        var sut = BuildRealPipelineSut(usuarios, () => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        await sut.InitializeAsync();

        _metrics.Received(1).RecordFeriadosImportRun("failure");
        _metrics.Received(1).RecordFeriadosMaiorAno(Arg.Any<int>());
        _metrics.Received(1).RecordFeriadosMaiorAno(0);
        await usuarios.Received(1).AddAsync(Arg.Any<Usuario>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task InitializeAsync_WithRealPipelineAndSuccessfulImportOnEmptyTable_KeepsImportedHighestYear()
    {
        var usuarios = Substitute.For<IUsuarioWriteRepository>();
        var sut = BuildRealPipelineSut(usuarios, () => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(ReadTestXls())
        });

        await sut.InitializeAsync();

        _metrics.Received(1).RecordFeriadosImportRun("success");
        _metrics.Received(1).RecordFeriadosMaiorAno(Arg.Any<int>());
        _metrics.Received(1).RecordFeriadosMaiorAno(2024);
        await usuarios.Received(1).AddAsync(Arg.Any<Usuario>(), Arg.Any<CancellationToken>());
    }

    private DatabaseInitializer BuildRealPipelineSut(
        IUsuarioWriteRepository usuarios, Func<HttpResponseMessage> respond)
    {
        _feriadoReadRepository.GetAllDatasAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyCollection<DateOnly>>.Success(Array.Empty<DateOnly>()));

        var tributoRead = Substitute.For<ITributoReadRepository>();
        tributoRead.GetAllAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyCollection<Tributo>>.Success(Array.Empty<Tributo>()));
        var tributoWrite = Substitute.For<ITributoWriteRepository>();
        tributoWrite.AddAsync(Arg.Any<Tributo>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        var feriadoWrite = Substitute.For<IFeriadoWriteRepository>();
        feriadoWrite.GetExistingDatasAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyCollection<DateOnly>>.Success(Array.Empty<DateOnly>()));
        feriadoWrite.AddRangeAsync(Arg.Any<IReadOnlyCollection<Feriado>>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        usuarios.GetByEmailAsync(Arg.Any<Email>(), Arg.Any<CancellationToken>())
            .Returns(Result<Usuario>.Failure(new Error("Usuario.NotFound", "not found", ErrorType.NotFound)));
        usuarios.AddAsync(Arg.Any<Usuario>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = "Host=localhost;Database=unused;Username=unused",
                ["Resilience:FeriadoImport:Retry:BaseDelay"] = "00:00:00.010",
                ["FeriadoImport:Url"] = "https://example.com/feriados.xls",
                ["ADMIN_EMAIL"] = "admin@exemplo.com"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddInfrastructure(configuration);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(_migrator);
        services.AddSingleton(_feriadoReadRepository);
        services.AddSingleton(_metrics);
        services.AddSingleton(tributoRead);
        services.AddSingleton(tributoWrite);
        services.AddSingleton(feriadoWrite);
        services.AddSingleton(usuarios);
        services.AddSingleton(Substitute.For<IUnitOfWork>());
        services.AddHttpClient<IFeriadoImportService, FeriadoImportService>()
            .ConfigurePrimaryHttpMessageHandler(() => new DelegateHttpMessageHandler(respond));

        var environment = Substitute.For<IHostEnvironment>();
        environment.EnvironmentName.Returns("Production");

        return new DatabaseInitializer(
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            environment,
            _logger);
    }

    private static byte[] ReadTestXls()
    {
        using var stream = typeof(DatabaseInitializerTests).Assembly
            .GetManifestResourceStream("TesouroDireto.API.Tests.Feriados.feriados_test.xls")!;
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private sealed class DelegateHttpMessageHandler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond());
    }

    [Fact]
    public async Task InitializeAsync_WhenTesting_SkipsMigrationAndSeed()
    {
        var sut = BuildSut("Testing");

        await sut.InitializeAsync();

        await _migrator.DidNotReceive().MigrateAsync(Arg.Any<CancellationToken>());
        await _sender.DidNotReceive().Send(Arg.Any<SeedTributosCommand>(), Arg.Any<CancellationToken>());
        await _sender.DidNotReceive().Send(Arg.Any<ImportFeriadosCommand>(), Arg.Any<CancellationToken>());
    }
}
