using MediatR;
using TesouroDireto.Application.ApiKeys;
using TesouroDireto.Application.Feriados;
using TesouroDireto.Application.Importacao;
using TesouroDireto.Application.Tributos;
using TesouroDireto.Application.Usuarios;
using TesouroDireto.Domain.Common;

namespace TesouroDireto.Infrastructure.Caching;

public sealed class CacheInvalidationBehavior<TRequest, TResponse>(
    MemoryCacheInvalidator invalidator)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        var response = await next(cancellationToken);

        if (IsSuccess(response))
        {
            Invalidate(request);
        }

        return response;
    }

    private void Invalidate(TRequest request)
    {
        switch (request)
        {
            case ImportCsvCommand:
                invalidator.InvalidateTitulos();
                invalidator.InvalidatePrecos();
                break;
            case ImportFeriadosCommand:
                invalidator.InvalidateFeriados();
                break;
            case CreateTributoCommand:
            case UpdateTributoCommand:
            case SeedTributosCommand:
                invalidator.InvalidateTributos();
                break;
            case GenerateApiKeyCommand:
            case RevokeApiKeyCommand:
            case DesativarUsuarioCommand:
                invalidator.InvalidateApiKeys();
                break;
        }
    }

    private static bool IsSuccess(TResponse response) => response is IResult r && r.IsSuccess;
}
