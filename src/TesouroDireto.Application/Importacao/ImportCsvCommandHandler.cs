using MediatR;
using Microsoft.Extensions.Logging;
using TesouroDireto.Application.Common.Interfaces;
using TesouroDireto.Application.PrecosTaxas;
using TesouroDireto.Application.Titulos;
using TesouroDireto.Domain.Common;
using TesouroDireto.Domain.PrecosTaxas;
using TesouroDireto.Domain.Titulos;

namespace TesouroDireto.Application.Importacao;

public sealed class ImportCsvCommandHandler(
    ICsvImportService csvImportService,
    ITituloWriteRepository tituloWriteRepository,
    IPrecoTaxaWriteRepository precoTaxaWriteRepository,
    IUnitOfWork unitOfWork,
    ILogger<ImportCsvCommandHandler> logger,
    IBusinessMetrics metrics)
    : IRequestHandler<ImportCsvCommand, Result<ImportResult>>
{
    private const int BatchSize = 1000;

    public async Task<Result<ImportResult>> Handle(ImportCsvCommand request, CancellationToken cancellationToken)
    {
        logger.LogInformation("Starting CSV import");

        var openResult = await csvImportService.OpenAsync(cancellationToken);
        if (openResult.IsFailure)
        {
            logger.LogError(
                "CSV import failed to open source: {ErrorCode} - {ErrorDescription}",
                openResult.Error.Code, openResult.Error.Description);
            return openResult.Error;
        }

        var tituloCache = new Dictionary<(string, DateOnly), Titulo>();
        var existingDatesCache = new Dictionary<Guid, HashSet<DateOnly>>();
        var batch = new List<PrecoTaxa>(BatchSize);

        var titulosCriados = 0;
        var precosInseridos = 0;
        var precosIgnorados = 0;
        var linhasComErro = 0;

        await foreach (var csvRecordLine in openResult.Value.WithCancellation(cancellationToken))
        {
            var lineNumber = csvRecordLine.LineNumber;
            var recordResult = csvRecordLine.Record;

            if (recordResult.IsFailure)
            {
                linhasComErro++;
                logger.LogWarning(
                    "Linha CSV inválida {LineNumber}: {Reason}", lineNumber, recordResult.Error.Description);
                continue;
            }

            var record = recordResult.Value;

            var tituloResult = await GetOrCreateTituloAsync(
                record, tituloCache, cancellationToken);

            if (tituloResult.IsFailure)
            {
                linhasComErro++;
                logger.LogWarning(
                    "Linha CSV inválida {LineNumber}: {Reason}", lineNumber, tituloResult.Error.Description);
                continue;
            }

            var (titulo, isNew) = tituloResult.Value;
            if (isNew)
            {
                titulosCriados++;
            }

            var existingDatesResult = await GetExistingDatesAsync(
                titulo.Id, existingDatesCache, cancellationToken);

            if (existingDatesResult.IsFailure)
            {
                linhasComErro++;
                logger.LogWarning(
                    "Linha CSV inválida {LineNumber}: {Reason}", lineNumber, existingDatesResult.Error.Description);
                continue;
            }

            var existingDates = existingDatesResult.Value;

            if (existingDates.Contains(record.DataBase))
            {
                precosIgnorados++;
                continue;
            }

            var precoResult = CreatePrecoTaxa(titulo.Id, record);
            if (precoResult.IsFailure)
            {
                linhasComErro++;
                logger.LogWarning(
                    "Linha CSV inválida {LineNumber}: {Reason}", lineNumber, precoResult.Error.Description);
                continue;
            }

            batch.Add(precoResult.Value);
            existingDates.Add(record.DataBase);
            precosInseridos++;

            if (batch.Count >= BatchSize)
            {
                await FlushBatchAsync(batch, cancellationToken);
            }
        }

        if (batch.Count > 0)
        {
            await FlushBatchAsync(batch, cancellationToken);
        }

        var result = new ImportResult(titulosCriados, precosInseridos, precosIgnorados, linhasComErro);

        if (precosInseridos + precosIgnorados == 0)
        {
            logger.LogError(
                "CSV import found no valid price row: {LinhasComErro} invalid lines", linhasComErro);
            metrics.RecordPricesProcessed("error", linhasComErro);
            return ImportacaoErrors.ImportSemRegistros;
        }

        logger.LogInformation(
            "CSV import completed: {TitulosCriados} titulos created, {PrecosInseridos} precos inserted, {PrecosIgnorados} skipped, {LinhasComErro} errors",
            result.TitulosCriados, result.PrecosInseridos, result.PrecosIgnorados, result.LinhasComErro);

        metrics.ImportSucceeded();
        metrics.RecordPricesProcessed("inserted", result.PrecosInseridos);
        metrics.RecordPricesProcessed("skipped", result.PrecosIgnorados);
        metrics.RecordPricesProcessed("error", result.LinhasComErro);

        return result;
    }

    private async Task<Result<(Titulo Titulo, bool IsNew)>> GetOrCreateTituloAsync(
        CsvRecord record,
        Dictionary<(string, DateOnly), Titulo> cache,
        CancellationToken cancellationToken)
    {
        var key = (record.TipoTitulo, record.DataVencimento);

        if (cache.TryGetValue(key, out var cached))
        {
            return (cached, false);
        }

        var tipoResult = TipoTitulo.FromName(record.TipoTitulo);
        if (tipoResult.IsFailure)
        {
            return tipoResult.Error;
        }

        var dataVencimentoResult = DataVencimento.Create(record.DataVencimento);
        if (dataVencimentoResult.IsFailure)
        {
            return dataVencimentoResult.Error;
        }

        var existingResult = await tituloWriteRepository.GetByTipoAndVencimentoAsync(
            tipoResult.Value, dataVencimentoResult.Value, cancellationToken);

        if (existingResult.IsSuccess)
        {
            cache[key] = existingResult.Value;
            return (existingResult.Value, false);
        }

        var tituloResult = Titulo.Create(tipoResult.Value, dataVencimentoResult.Value);
        if (tituloResult.IsFailure)
        {
            return tituloResult.Error;
        }

        var addResult = await tituloWriteRepository.AddAsync(tituloResult.Value, cancellationToken);
        if (addResult.IsFailure)
        {
            return addResult.Error;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);

        if (!tipoResult.Value.IsConhecido)
        {
            logger.LogWarning(
                "Título criado com tipo desconhecido {TipoTitulo} (vencimento {DataVencimento}): classificação deduzida pelo nome, indexador {Indexador}, paga juros semestrais {PagaJurosSemestrais}, cupom anual assumido {TaxaCupomAnual}. Conferir e, se for um produto novo, acrescentar em TipoTitulo.All",
                tipoResult.Value.Name, record.DataVencimento, tipoResult.Value.Indexador,
                tipoResult.Value.PagaJurosSemestrais, tipoResult.Value.TaxaCupomAnual);
            metrics.RecordTituloTipoDesconhecido();
        }

        cache[key] = tituloResult.Value;
        return (tituloResult.Value, true);
    }

    private async Task<Result<HashSet<DateOnly>>> GetExistingDatesAsync(
        Guid tituloId,
        Dictionary<Guid, HashSet<DateOnly>> cache,
        CancellationToken cancellationToken)
    {
        if (cache.TryGetValue(tituloId, out var dates))
        {
            return Result<HashSet<DateOnly>>.Success(dates);
        }

        var existingResult = await precoTaxaWriteRepository.GetExistingDatasBaseAsync(
            tituloId, cancellationToken);

        if (existingResult.IsFailure)
        {
            return existingResult.Error;
        }

        var hashSet = new HashSet<DateOnly>(existingResult.Value);
        cache[tituloId] = hashSet;
        return Result<HashSet<DateOnly>>.Success(hashSet);
    }

    private static Result<PrecoTaxa> CreatePrecoTaxa(Guid tituloId, CsvRecord record)
    {
        var dataBaseResult = DataBase.Create(record.DataBase);
        if (dataBaseResult.IsFailure) return dataBaseResult.Error;

        var puCompra = CreatePuOrNull(record.PuCompra);
        if (puCompra is { IsFailure: true }) return puCompra.Error;

        var puVenda = CreatePuOrNull(record.PuVenda);
        if (puVenda is { IsFailure: true }) return puVenda.Error;

        var puBase = CreatePuOrNull(record.PuBase);
        if (puBase is { IsFailure: true }) return puBase.Error;

        var taxaCompra = CreateTaxaOrNull(record.TaxaCompra);
        if (taxaCompra is { IsFailure: true }) return taxaCompra.Error;

        var taxaVenda = CreateTaxaOrNull(record.TaxaVenda);
        if (taxaVenda is { IsFailure: true }) return taxaVenda.Error;

        return PrecoTaxa.Create(
            tituloId,
            dataBaseResult.Value,
            taxaCompra?.Value,
            taxaVenda?.Value,
            puCompra?.Value,
            puVenda?.Value,
            puBase?.Value);
    }

    private static Result<Taxa>? CreateTaxaOrNull(decimal value) =>
        value == 0 ? null : Taxa.Create(value);

    private static Result<PrecoUnitario>? CreatePuOrNull(decimal value) =>
        value == 0 ? null : PrecoUnitario.Create(value);

    private async Task FlushBatchAsync(List<PrecoTaxa> batch, CancellationToken cancellationToken)
    {
        await precoTaxaWriteRepository.AddRangeAsync(batch, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        batch.Clear();
    }
}
