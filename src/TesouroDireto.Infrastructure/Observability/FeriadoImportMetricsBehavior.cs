using MediatR;
using TesouroDireto.Application.Common.Interfaces;
using TesouroDireto.Application.Feriados;
using TesouroDireto.Domain.Common;

namespace TesouroDireto.Infrastructure.Observability;

public sealed class FeriadoImportMetricsBehavior(IBusinessMetrics metrics)
    : IPipelineBehavior<ImportFeriadosCommand, Result<ImportFeriadosResult>>
{
    public async Task<Result<ImportFeriadosResult>> Handle(
        ImportFeriadosCommand request,
        RequestHandlerDelegate<Result<ImportFeriadosResult>> next,
        CancellationToken cancellationToken)
    {
        Result<ImportFeriadosResult> response;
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
            metrics.RecordFeriadosImportRun("failure");
            throw;
        }

        metrics.RecordFeriadosImportRun(response.IsSuccess ? "success" : "failure");
        return response;
    }
}
