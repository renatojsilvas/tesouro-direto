using System.Collections.Concurrent;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Prometheus;
using TesouroDireto.Application.Common.Interfaces;
using TesouroDireto.Application.Importacao;
using TesouroDireto.Application.PrecosTaxas;
using TesouroDireto.Application.Titulos;
using TesouroDireto.Domain.Common;
using TesouroDireto.Domain.PrecosTaxas;
using TesouroDireto.Domain.Titulos;
using TesouroDireto.Infrastructure.Observability;

namespace TesouroDireto.Infrastructure.Tests.Observability;

public sealed class ImportTipoDesconhecidoTests
{
    private const string TextoDoAvisoCitadoNoAlerta = "tipo desconhecido";
    private const string MetricName = "import_titulos_tipo_desconhecido_total";
    private static readonly DateOnly Vencimento = new(2040, 1, 1);

    private readonly ICsvImportService _csv = Substitute.For<ICsvImportService>();
    private readonly ITituloWriteRepository _titulos = Substitute.For<ITituloWriteRepository>();
    private readonly IPrecoTaxaWriteRepository _precos = Substitute.For<IPrecoTaxaWriteRepository>();
    private readonly CapturingLogger _logger = new();
    private readonly ImportCsvCommandHandler _handler;

    public ImportTipoDesconhecidoTests()
    {
        _handler = new ImportCsvCommandHandler(
            _csv, _titulos, _precos, Substitute.For<IUnitOfWork>(), _logger, new BusinessMetrics());

        _titulos.AddAsync(Arg.Any<Titulo>(), Arg.Any<CancellationToken>()).Returns(Result.Success());
        _precos.AddRangeAsync(Arg.Any<IReadOnlyCollection<PrecoTaxa>>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        _precos.GetExistingDatasBaseAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyCollection<DateOnly>>.Success(Array.Empty<DateOnly>()));
    }

    [Fact]
    public async Task Import_ComTipoInventado_AvisaNoLogEIncrementaAMetricaEmUm()
    {
        SetupCsv("Tesouro Inventado 2040");
        SetupTituloInexistente();
        var antes = await ValorAsync();

        var result = await _handler.Handle(new ImportCsvCommand(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.TitulosCriados.Should().Be(1);
        (await ValorAsync() - antes).Should().Be(1);
        var aviso = _logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Message.Contains("Tesouro Inventado 2040")).Subject;
        aviso.Message.Should().Contain("deduzida");
        aviso.Message.Should().Contain(TextoDoAvisoCitadoNoAlerta);
        aviso.Message.Should().Contain("Prefixado");
    }

    [Fact]
    public async Task Import_ComTipoConhecido_NaoAvisaENaoIncrementa()
    {
        SetupCsv("Tesouro Selic");
        SetupTituloInexistente();
        var antes = await ValorAsync();

        var result = await _handler.Handle(new ImportCsvCommand(), CancellationToken.None);

        result.Value.TitulosCriados.Should().Be(1);
        (await ValorAsync() - antes).Should().Be(0);
        _logger.Entries.Should().NotContain(e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task Import_ComTipoInventadoJaExistente_NaoAvisaENaoIncrementa()
    {
        SetupCsv("Tesouro Inventado 2040");
        var tipo = TipoTitulo.FromName("Tesouro Inventado 2040").Value;
        var existente = Titulo.Create(tipo, DataVencimento.Create(Vencimento).Value).Value;
        _titulos.GetByTipoAndVencimentoAsync(Arg.Any<TipoTitulo>(), Arg.Any<DataVencimento>(), Arg.Any<CancellationToken>())
            .Returns(Result<Titulo>.Success(existente));
        var antes = await ValorAsync();

        var result = await _handler.Handle(new ImportCsvCommand(), CancellationToken.None);

        result.Value.TitulosCriados.Should().Be(0);
        (await ValorAsync() - antes).Should().Be(0);
        _logger.Entries.Should().NotContain(e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task Import_ComVariasLinhasDoMesmoTipoInventado_IncrementaUmaVezSo()
    {
        SetupCsv("Tesouro Inventado 2040", linhas: 3);
        SetupTituloInexistente();
        var antes = await ValorAsync();

        await _handler.Handle(new ImportCsvCommand(), CancellationToken.None);

        (await ValorAsync() - antes).Should().Be(1);
        _logger.Entries.Count(e => e.Level == LogLevel.Warning && e.Message.Contains("Tesouro Inventado 2040"))
            .Should().Be(1);
    }

    [Fact]
    public async Task SerieNasceEmZero_ParaQueIncreaseEnxergueAPrimeiraOcorrencia()
    {
        _ = new BusinessMetrics();

        using var stream = new MemoryStream();
        await Metrics.DefaultRegistry.CollectAndExportAsTextAsync(stream);
        System.Text.Encoding.UTF8.GetString(stream.ToArray()).Should().MatchRegex($"\\n{MetricName} [0-9.eE+]+\\n");
    }

    private static async Task<double> ValorAsync()
    {
        _ = new BusinessMetrics();
        using var stream = new MemoryStream();
        await Metrics.DefaultRegistry.CollectAndExportAsTextAsync(stream);
        var texto = System.Text.Encoding.UTF8.GetString(stream.ToArray());
        var match = System.Text.RegularExpressions.Regex.Match(texto, $"(?m)^{MetricName} ([0-9.eE+-]+)$");
        match.Success.Should().BeTrue();
        return double.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private void SetupTituloInexistente() =>
        _titulos.GetByTipoAndVencimentoAsync(Arg.Any<TipoTitulo>(), Arg.Any<DataVencimento>(), Arg.Any<CancellationToken>())
            .Returns(Result<Titulo>.Failure(new Error("Titulo.NotFound", "nf")));

    private void SetupCsv(string tipo, int linhas = 1)
    {
        var records = Enumerable.Range(0, linhas)
            .Select(i => new CsvRecordLine(i + 2, Result<CsvRecord>.Success(new CsvRecord(
                tipo, Vencimento, new DateOnly(2023, 1, 2).AddDays(i), 13.12m, 13.18m, 756.43m, 755.39m, 756.43m))))
            .ToArray();
        _csv.OpenAsync(Arg.Any<CancellationToken>()).Returns(Open(records));
    }

    private static Result<IAsyncEnumerable<CsvRecordLine>> Open(IEnumerable<CsvRecordLine> lines) =>
        Result<IAsyncEnumerable<CsvRecordLine>>.Success(ToAsync(lines));

    private static async IAsyncEnumerable<CsvRecordLine> ToAsync(IEnumerable<CsvRecordLine> lines)
    {
        foreach (var l in lines)
        {
            yield return l;
            await Task.Yield();
        }
    }

    private sealed class CapturingLogger : ILogger<ImportCsvCommandHandler>
    {
        public ConcurrentQueue<(LogLevel Level, string Message)> Queue { get; } = new();
        public IReadOnlyCollection<(LogLevel Level, string Message)> Entries => Queue.ToArray();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Queue.Enqueue((logLevel, formatter(state, exception)));
    }
}
