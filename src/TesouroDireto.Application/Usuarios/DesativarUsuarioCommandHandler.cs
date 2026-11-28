using MediatR;
using TesouroDireto.Application.ApiKeys;
using TesouroDireto.Application.Common.Interfaces;
using TesouroDireto.Domain.Common;

namespace TesouroDireto.Application.Usuarios;

public sealed class DesativarUsuarioCommandHandler(
    IUsuarioWriteRepository usuarioWriteRepository,
    IApiKeyWriteRepository apiKeyWriteRepository,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
    : IRequestHandler<DesativarUsuarioCommand, Result>
{
    public async Task<Result> Handle(DesativarUsuarioCommand request, CancellationToken cancellationToken)
    {
        var usuarioResult = await usuarioWriteRepository.GetByGoogleSubAsync(request.Sub, cancellationToken);
        if (usuarioResult.IsFailure)
        {
            return Result.Failure(usuarioResult.Error);
        }

        var usuario = usuarioResult.Value;
        usuario.Desativar();

        var updateResult = await usuarioWriteRepository.UpdateAsync(usuario, cancellationToken);
        if (updateResult.IsFailure)
        {
            return updateResult;
        }

        var chavesResult = await apiKeyWriteRepository.ListAtivasByDonoAsync(usuario.Id, cancellationToken);
        if (chavesResult.IsFailure)
        {
            return Result.Failure(chavesResult.Error);
        }

        var agora = timeProvider.GetUtcNow();
        foreach (var chave in chavesResult.Value)
        {
            chave.Revogar(agora);
            var chaveResult = await apiKeyWriteRepository.UpdateAsync(chave, cancellationToken);
            if (chaveResult.IsFailure)
            {
                return chaveResult;
            }
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}
