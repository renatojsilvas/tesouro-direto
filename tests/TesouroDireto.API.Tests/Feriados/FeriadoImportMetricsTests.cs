using System.Net;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Prometheus;
using TesouroDireto.Application;
using TesouroDireto.Application.Common.Interfaces;
using TesouroDireto.Application.Feriados;
using TesouroDireto.Application.Importacao;
using TesouroDireto.Domain.Common;
using TesouroDireto.Domain.Feriados;
using TesouroDireto.Infrastructure;
using TesouroDireto.Infrastructure.Feriados;

namespace TesouroDireto.API.Tests.Feriados;

public sealed class FeriadoImportMetricsTests
{
    private const int SentinelaMaiorAno = 1234;

    private static readonly Counter RunsTotal = Metrics.CreateCounter(
        "feriados_import_runs_total", "help", new CounterConfiguration { LabelNames = ["outcome"] });

    private static readonly Gauge MaiorAno = Metrics.CreateGauge(
        "feriados_maior_ano", "help", new GaugeConfiguration { SuppressInitialValue = true });

    private readonly IFeriadoWriteRepository _writeRepository = Substitute.For<IFeriadoWriteRepository>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();

    public FeriadoImportMetricsTests()
    {
        _writeRepository.GetExistingDatasAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyCollection<DateOnly>>.Success(Array.Empty<DateOnly>()));
        _writeRepository.AddRangeAsync(Arg.Any<IReadOnlyCollection<Feriado>>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
    }

    [Fact]
    public async Task Send_WhenImportSucceeds_ShouldCountSuccessAndUpdateHighestYear()
    {
        MaiorAno.Set(SentinelaMaiorAno);
        var before = ReadRuns();

        var result = await SendAsync(() => Spreadsheet(ReadTestXls()), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        Delta(before).Should().Be((1d, 0d));
        MaiorAno.Value.Should().Be(2024);
    }

    [Fact]
    public async Task Send_WhenDownloadFails_ShouldCountFailureAndKeepHighestYear()
    {
        MaiorAno.Set(SentinelaMaiorAno);
        var before = ReadRuns();

        var result = await SendAsync(
            () => new HttpResponseMessage(HttpStatusCode.InternalServerError), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        Delta(before).Should().Be((0d, 1d));
        MaiorAno.Value.Should().Be(SentinelaMaiorAno);
    }

    [Fact]
    public async Task Send_WhenSpreadsheetHasNoValidRow_ShouldCountFailureAndKeepHighestYear()
    {
        MaiorAno.Set(SentinelaMaiorAno);
        var before = ReadRuns();

        var result = await SendAsync(
            () => Spreadsheet(Biff2Workbook.WithDateRow([Biff2Cell.Text("x"), Biff2Cell.Text(" ")])),
            CancellationToken.None);

        result.Error.Should().Be(FeriadoErrors.ImportSemRegistros);
        Delta(before).Should().Be((0d, 1d));
        MaiorAno.Value.Should().Be(SentinelaMaiorAno);
    }

    [Fact]
    public async Task Send_WhenSaveChangesThrows_ShouldCountOneFailureAndKeepHighestYear()
    {
        MaiorAno.Set(SentinelaMaiorAno);
        var before = ReadRuns();
        _unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException(new InvalidOperationException("save failed")));

        var act = () => SendAsync(() => Spreadsheet(ReadTestXls()), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
        Delta(before).Should().Be((0d, 1d));
        MaiorAno.Value.Should().Be(SentinelaMaiorAno);
    }

    [Fact]
    public async Task Send_WhenCallerCancels_ShouldNotCountRun()
    {
        var before = ReadRuns();
        using var cancellation = new CancellationTokenSource();

        var act = () => SendAsync(
            () =>
            {
                cancellation.Cancel();
                throw new OperationCanceledException(cancellation.Token);
            },
            cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        Delta(before).Should().Be((0d, 0d));
    }

    [Fact]
    public void Pipeline_ShouldPlaceRunCountingOutsideMetricsAndCacheBehaviors()
    {
        using var provider = BuildProvider(() => new HttpResponseMessage(HttpStatusCode.OK));
        using var scope = provider.CreateScope();

        var behaviors = scope.ServiceProvider
            .GetServices<IPipelineBehavior<ImportFeriadosCommand, Result<ImportFeriadosResult>>>()
            .Select(behavior => behavior.GetType().Name);

        behaviors.Should().Equal(
            "LoggingBehavior`2", "FeriadoImportMetricsBehavior", "MetricsBehavior`2", "CacheInvalidationBehavior`2");
    }

    [Fact]
    public void Pipeline_ForAnotherRequest_ShouldNotIncludeFeriadoRunCounting()
    {
        using var provider = BuildProvider(() => new HttpResponseMessage(HttpStatusCode.OK));
        using var scope = provider.CreateScope();

        var behaviors = scope.ServiceProvider
            .GetServices<IPipelineBehavior<ImportCsvCommand, Result<ImportResult>>>()
            .Select(behavior => behavior.GetType().Name)
            .ToList();

        behaviors.Should().NotBeEmpty();
        behaviors.Should().NotContain("FeriadoImportMetricsBehavior");
    }

    [Fact]
    public async Task Send_WhenInnerBehaviorThrows_ShouldCountOneFailureAndRethrow()
    {
        var before = ReadRuns();
        var exception = new InvalidOperationException("inner behavior failed");

        var act = () => SendAsync(
            () => Spreadsheet(ReadTestXls()),
            CancellationToken.None,
            new InnerBehavior(() => throw exception));

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(exception);
        Delta(before).Should().Be((0d, 1d));
    }

    [Fact]
    public async Task Send_WhenOperationIsCanceledWithoutCallerCancellation_ShouldCountOneFailure()
    {
        var before = ReadRuns();

        var act = () => SendAsync(
            () => Spreadsheet(ReadTestXls()),
            CancellationToken.None,
            new InnerBehavior(() => throw new OperationCanceledException()));

        await act.Should().ThrowAsync<OperationCanceledException>();
        Delta(before).Should().Be((0d, 1d));
    }

    private sealed class InnerBehavior(Func<Result<ImportFeriadosResult>> behave)
        : IPipelineBehavior<ImportFeriadosCommand, Result<ImportFeriadosResult>>
    {
        public Task<Result<ImportFeriadosResult>> Handle(
            ImportFeriadosCommand request,
            RequestHandlerDelegate<Result<ImportFeriadosResult>> next,
            CancellationToken cancellationToken) => Task.FromResult(behave());
    }

    private static (double Success, double Failure) ReadRuns() =>
        (RunsTotal.WithLabels("success").Value, RunsTotal.WithLabels("failure").Value);

    private static (double Success, double Failure) Delta((double Success, double Failure) before)
    {
        var after = ReadRuns();
        return (after.Success - before.Success, after.Failure - before.Failure);
    }

    private static HttpResponseMessage Spreadsheet(byte[] content) =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };

    private static byte[] ReadTestXls()
    {
        using var stream = typeof(FeriadoImportMetricsTests).Assembly
            .GetManifestResourceStream("TesouroDireto.API.Tests.Feriados.feriados_test.xls")!;
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private async Task<Result<ImportFeriadosResult>> SendAsync(
        Func<HttpResponseMessage> respond,
        CancellationToken cancellationToken,
        IPipelineBehavior<ImportFeriadosCommand, Result<ImportFeriadosResult>>? innerBehavior = null)
    {
        await using var provider = BuildProvider(respond, innerBehavior);
        using var scope = provider.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<ISender>()
            .Send(new ImportFeriadosCommand(), cancellationToken);
    }

    private ServiceProvider BuildProvider(
        Func<HttpResponseMessage> respond,
        IPipelineBehavior<ImportFeriadosCommand, Result<ImportFeriadosResult>>? innerBehavior = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = "Host=localhost;Database=unused;Username=unused",
                ["FeriadoImport:Url"] = "https://example.com/feriados.xls",
                ["Resilience:FeriadoImport:Retry:BaseDelay"] = "00:00:00.010"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddApplication();
        services.AddInfrastructure(configuration);
        services.AddSingleton(_writeRepository);
        services.AddSingleton(_unitOfWork);
        services.AddHttpClient<IFeriadoImportService, FeriadoImportService>()
            .ConfigurePrimaryHttpMessageHandler(() => new RespondingHandler(respond));

        if (innerBehavior is not null)
        {
            services.AddSingleton(innerBehavior);
        }

        return services.BuildServiceProvider();
    }

    private sealed class RespondingHandler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond());
    }
}
