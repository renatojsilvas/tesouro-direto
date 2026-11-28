using MediatR;
using TesouroDireto.Application.Common.Interfaces;
using TesouroDireto.Application.Importacao;
using TesouroDireto.Domain.Common;

namespace TesouroDireto.Infrastructure.Observability;

public sealed class ImportCsvMetricsBehavior(IBusinessMetrics metrics)
    : IPipelineBehavior<ImportCsvCommand, Result<ImportResult>>
{
    public async Task<Result<ImportResult>> Handle(
        ImportCsvCommand request,
        RequestHandlerDelegate<Result<ImportResult>> next,
        CancellationToken cancellationToken)
    {
        Result<ImportResult> response;
        try
        {
            response = await next(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            metrics.RecordImportRun("failure");
            throw;
        }

        metrics.RecordImportRun(response.IsSuccess ? "success" : "failure");
        return response;
    }
}
