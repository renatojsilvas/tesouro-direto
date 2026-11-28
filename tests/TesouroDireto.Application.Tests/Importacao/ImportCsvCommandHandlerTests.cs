using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using TesouroDireto.Application.Common.Interfaces;
using TesouroDireto.Application.Importacao;
using TesouroDireto.Application.PrecosTaxas;
using TesouroDireto.Application.Titulos;
using TesouroDireto.Domain.Common;
using TesouroDireto.Domain.Titulos;

namespace TesouroDireto.Application.Tests.Importacao;

public sealed class ImportCsvCommandHandlerTests
{
    private readonly ICsvImportService _csvImportService = Substitute.For<ICsvImportService>();
    private readonly ITituloWriteRepository _tituloWriteRepository = Substitute.For<ITituloWriteRepository>();
    private readonly IPrecoTaxaWriteRepository _precoTaxaWriteRepository = Substitute.For<IPrecoTaxaWriteRepository>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly IBusinessMetrics _metrics = Substitute.For<IBusinessMetrics>();
    private readonly ImportCsvCommandHandler _handler;

    public ImportCsvCommandHandlerTests()
    {
        _handler = new ImportCsvCommandHandler(
            _csvImportService,
            _tituloWriteRepository,
            _precoTaxaWriteRepository,
            _unitOfWork,
            Substitute.For<ILogger<ImportCsvCommandHandler>>(),
            _metrics);

        _tituloWriteRepository
            .AddAsync(Arg.Any<Titulo>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        _precoTaxaWriteRepository
            .AddRangeAsync(Arg.Any<IReadOnlyCollection<Domain.PrecosTaxas.PrecoTaxa>>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
    }

    [Fact]
    public async Task Handle_WithNewTituloAndPrecos_ShouldImportSuccessfully()
    {
        var records = new[]
        {
            new CsvRecordLine(2, Result<CsvRecord>.Success(new CsvRecord(
                "Tesouro Prefixado", new DateOnly(2025, 1, 1), new DateOnly(2023, 1, 2),
                13.12m, 13.18m, 756.43m, 755.39m, 756.43m)))
        };

        _csvImportService
            .OpenAsync(Arg.Any<CancellationToken>())
            .Returns(Open(records));

        _tituloWriteRepository
            .GetByTipoAndVencimentoAsync(Arg.Any<TipoTitulo>(), Arg.Any<DataVencimento>(), Arg.Any<CancellationToken>())
            .Returns(Result<Titulo>.Failure(new Error("Titulo.NotFound", "Titulo was not found.")));

        _precoTaxaWriteRepository
            .GetExistingDatasBaseAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyCollection<DateOnly>>.Success(Array.Empty<DateOnly>()));

        var result = await _handler.Handle(new ImportCsvCommand(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.TitulosCriados.Should().Be(1);
        result.Value.PrecosInseridos.Should().Be(1);

        _metrics.Received(1).ImportSucceeded();
        _metrics.Received(1).RecordPricesProcessed("inserted", 1);
        _metrics.Received(1).RecordPricesProcessed("skipped", 0);
        _metrics.Received(1).RecordPricesProcessed("error", 0);
    }

    [Fact]
    public async Task Handle_WithExistingTitulo_ShouldReuseAndNotCreateNew()
    {
        var existingTitulo = Titulo.Create(
            TipoTitulo.TesouroPrefixado,
            DataVencimento.Create(new DateOnly(2025, 1, 1)).Value).Value;

        var records = new[]
        {
            new CsvRecordLine(2, Result<CsvRecord>.Success(new CsvRecord(
                "Tesouro Prefixado", new DateOnly(2025, 1, 1), new DateOnly(2023, 1, 2),
                13.12m, 13.18m, 756.43m, 755.39m, 756.43m)))
        };

        _csvImportService
            .OpenAsync(Arg.Any<CancellationToken>())
            .Returns(Open(records));

        _tituloWriteRepository
            .GetByTipoAndVencimentoAsync(Arg.Any<TipoTitulo>(), Arg.Any<DataVencimento>(), Arg.Any<CancellationToken>())
            .Returns(Result<Titulo>.Success(existingTitulo));

        _precoTaxaWriteRepository
            .GetExistingDatasBaseAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyCollection<DateOnly>>.Success(Array.Empty<DateOnly>()));

        var result = await _handler.Handle(new ImportCsvCommand(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.TitulosCriados.Should().Be(0);
        result.Value.PrecosInseridos.Should().Be(1);
    }

    [Fact]
    public async Task Handle_WithExistingPrecoTaxa_ShouldSkip()
    {
        var existingTitulo = Titulo.Create(
            TipoTitulo.TesouroPrefixado,
            DataVencimento.Create(new DateOnly(2025, 1, 1)).Value).Value;

        var records = new[]
        {
            new CsvRecordLine(2, Result<CsvRecord>.Success(new CsvRecord(
                "Tesouro Prefixado", new DateOnly(2025, 1, 1), new DateOnly(2023, 1, 2),
                13.12m, 13.18m, 756.43m, 755.39m, 756.43m)))
        };

        _csvImportService
            .OpenAsync(Arg.Any<CancellationToken>())
            .Returns(Open(records));

        _tituloWriteRepository
            .GetByTipoAndVencimentoAsync(Arg.Any<TipoTitulo>(), Arg.Any<DataVencimento>(), Arg.Any<CancellationToken>())
            .Returns(Result<Titulo>.Success(existingTitulo));

        _precoTaxaWriteRepository
            .GetExistingDatasBaseAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyCollection<DateOnly>>.Success(new[] { new DateOnly(2023, 1, 2) } as IReadOnlyCollection<DateOnly>));

        var result = await _handler.Handle(new ImportCsvCommand(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.PrecosInseridos.Should().Be(0);
        result.Value.PrecosIgnorados.Should().Be(1);
    }

    [Fact]
    public async Task Handle_WhenOnlyInvalidCsvRecords_ShouldFailWithoutRecordingSuccess()
    {
        var records = new[]
        {
            new CsvRecordLine(2, Result<CsvRecord>.Failure(new Error("CsvImport.InvalidLine", "Invalid line")))
        };

        _csvImportService
            .OpenAsync(Arg.Any<CancellationToken>())
            .Returns(Open(records));

        var result = await _handler.Handle(new ImportCsvCommand(), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(ImportacaoErrors.ImportSemRegistros);
        _metrics.DidNotReceive().ImportSucceeded();
        _metrics.Received(1).RecordPricesProcessed("error", 1);
        _metrics.DidNotReceive().RecordPricesProcessed("inserted", Arg.Any<long>());
    }

    [Fact]
    public async Task Handle_WhenSourceHasOnlyHeader_ShouldFailWithoutRecordingSuccess()
    {
        _csvImportService
            .OpenAsync(Arg.Any<CancellationToken>())
            .Returns(Open(Array.Empty<CsvRecordLine>()));

        var result = await _handler.Handle(new ImportCsvCommand(), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(ImportacaoErrors.ImportSemRegistros);
        _metrics.DidNotReceive().ImportSucceeded();
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenSourceCannotBeOpened_ShouldReturnItsFailureAndTouchNoMetric()
    {
        var error = ImportacaoErrors.DownloadFalhou("CSV source returned HTTP 503.");
        _csvImportService
            .OpenAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IAsyncEnumerable<CsvRecordLine>>.Failure(error));

        var result = await _handler.Handle(new ImportCsvCommand(), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(error);
        _metrics.ReceivedCalls().Should().BeEmpty();
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenAllExistingPricesAreSkipped_ShouldSucceedWithZeroInserted()
    {
        var existingTitulo = Titulo.Create(
            TipoTitulo.TesouroPrefixado,
            DataVencimento.Create(new DateOnly(2025, 1, 1)).Value).Value;

        var records = new[]
        {
            new CsvRecordLine(2, Result<CsvRecord>.Success(new CsvRecord(
                "Tesouro Prefixado", new DateOnly(2025, 1, 1), new DateOnly(2023, 1, 2),
                13.12m, 13.18m, 756.43m, 755.39m, 756.43m))),
            new CsvRecordLine(3, Result<CsvRecord>.Failure(new Error("CsvImport.InvalidLine", "Invalid line")))
        };

        _csvImportService
            .OpenAsync(Arg.Any<CancellationToken>())
            .Returns(Open(records));

        _tituloWriteRepository
            .GetByTipoAndVencimentoAsync(Arg.Any<TipoTitulo>(), Arg.Any<DataVencimento>(), Arg.Any<CancellationToken>())
            .Returns(Result<Titulo>.Success(existingTitulo));

        _precoTaxaWriteRepository
            .GetExistingDatasBaseAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyCollection<DateOnly>>.Success(new[] { new DateOnly(2023, 1, 2) } as IReadOnlyCollection<DateOnly>));

        var result = await _handler.Handle(new ImportCsvCommand(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.PrecosInseridos.Should().Be(0);
        result.Value.PrecosIgnorados.Should().Be(1);
        result.Value.LinhasComErro.Should().Be(1);
        _metrics.Received(1).ImportSucceeded();
    }

    [Fact]
    public async Task Handle_WithMultipleInvalidCsvRecords_ShouldLogWarningPerInvalidLine()
    {
        var logger = Substitute.For<ILogger<ImportCsvCommandHandler>>();
        var handler = new ImportCsvCommandHandler(
            _csvImportService,
            _tituloWriteRepository,
            _precoTaxaWriteRepository,
            _unitOfWork,
            logger,
            _metrics);

        var records = new[]
        {
            new CsvRecordLine(3, Result<CsvRecord>.Failure(new Error("CsvImport.InvalidLine", "Invalid line 1"))),
            new CsvRecordLine(6, Result<CsvRecord>.Failure(new Error("CsvImport.InvalidLine", "Invalid line 2")))
        };

        _csvImportService
            .OpenAsync(Arg.Any<CancellationToken>())
            .Returns(Open(records));

        var result = await handler.Handle(new ImportCsvCommand(), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        _metrics.Received(1).RecordPricesProcessed("error", 2);

        logger.Received(1).Log(
            LogLevel.Warning,
            Arg.Any<EventId>(),
            Arg.Is<object>(state => state.ToString()!.Contains("3") && state.ToString()!.Contains("Invalid line 1")),
            Arg.Any<Exception>(),
            Arg.Any<Func<object, Exception?, string>>());

        logger.Received(1).Log(
            LogLevel.Warning,
            Arg.Any<EventId>(),
            Arg.Is<object>(state => state.ToString()!.Contains("6") && state.ToString()!.Contains("Invalid line 2")),
            Arg.Any<Exception>(),
            Arg.Any<Func<object, Exception?, string>>());
    }

    [Fact]
    public async Task Handle_WithNegativePuLineInMiddleOfBatch_ShouldSkipDirtyLineAndImportRest()
    {
        var records = new[]
        {
            new CsvRecordLine(2, Result<CsvRecord>.Success(new CsvRecord(
                "Tesouro Prefixado", new DateOnly(2025, 1, 1), new DateOnly(2023, 1, 2),
                13.12m, 13.18m, 756.43m, 755.39m, 756.43m))),
            new CsvRecordLine(3, Result<CsvRecord>.Success(new CsvRecord(
                "Tesouro Prefixado", new DateOnly(2025, 1, 1), new DateOnly(2023, 1, 3),
                13.12m, 13.18m, -1m, 755.39m, 756.43m))),
            new CsvRecordLine(4, Result<CsvRecord>.Success(new CsvRecord(
                "Tesouro Prefixado", new DateOnly(2025, 1, 1), new DateOnly(2023, 1, 4),
                13.12m, 13.18m, 756.43m, 755.39m, 756.43m)))
        };

        _csvImportService
            .OpenAsync(Arg.Any<CancellationToken>())
            .Returns(Open(records));

        _tituloWriteRepository
            .GetByTipoAndVencimentoAsync(Arg.Any<TipoTitulo>(), Arg.Any<DataVencimento>(), Arg.Any<CancellationToken>())
            .Returns(Result<Titulo>.Failure(new Error("Titulo.NotFound", "Titulo was not found.")));

        _precoTaxaWriteRepository
            .GetExistingDatasBaseAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyCollection<DateOnly>>.Success(Array.Empty<DateOnly>()));

        var result = await _handler.Handle(new ImportCsvCommand(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.PrecosInseridos.Should().Be(2);
        result.Value.LinhasComErro.Should().Be(1);
        result.Value.PrecosIgnorados.Should().Be(0);
        _metrics.Received(1).ImportSucceeded();
        _metrics.Received(1).RecordPricesProcessed("inserted", 2);
        _metrics.Received(1).RecordPricesProcessed("error", 1);
    }

    [Fact]
    public async Task Handle_WithNegativeTaxa_ShouldImportRow()
    {
        var records = new[]
        {
            new CsvRecordLine(2, Result<CsvRecord>.Success(new CsvRecord(
                "Tesouro Prefixado", new DateOnly(2025, 1, 1), new DateOnly(2023, 1, 2),
                -0.5m, 13.18m, 756.43m, 755.39m, 756.43m)))
        };

        _csvImportService
            .OpenAsync(Arg.Any<CancellationToken>())
            .Returns(Open(records));

        _tituloWriteRepository
            .GetByTipoAndVencimentoAsync(Arg.Any<TipoTitulo>(), Arg.Any<DataVencimento>(), Arg.Any<CancellationToken>())
            .Returns(Result<Titulo>.Failure(new Error("Titulo.NotFound", "Titulo was not found.")));

        _precoTaxaWriteRepository
            .GetExistingDatasBaseAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyCollection<DateOnly>>.Success(Array.Empty<DateOnly>()));

        IReadOnlyCollection<Domain.PrecosTaxas.PrecoTaxa>? capturedBatch = null;
        _precoTaxaWriteRepository
            .AddRangeAsync(
                Arg.Do<IReadOnlyCollection<Domain.PrecosTaxas.PrecoTaxa>>(batch => capturedBatch = batch.ToList()),
                Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        var result = await _handler.Handle(new ImportCsvCommand(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.PrecosInseridos.Should().Be(1);
        result.Value.LinhasComErro.Should().Be(0);

        capturedBatch.Should().NotBeNull();
        capturedBatch!.Single().TaxaCompra!.Value.Should().Be(-0.5m);
    }

    private static Result<IAsyncEnumerable<CsvRecordLine>> Open(IEnumerable<CsvRecordLine> lines) =>
        Result<IAsyncEnumerable<CsvRecordLine>>.Success(ToAsyncEnumerable(lines));

#pragma warning disable CS1998
    private static async IAsyncEnumerable<T> ToAsyncEnumerable<T>(IEnumerable<T> items)
#pragma warning restore CS1998
    {
        foreach (var item in items)
        {
            yield return item;
        }
    }
}
