using MediatR;
using TesouroDireto.Domain.Common;

namespace TesouroDireto.Application.Usuarios;

public sealed class GetUsuariosAprovadosQueryHandler(IUsuarioReadRepository usuarioReadRepository)
    : IRequestHandler<GetUsuariosAprovadosQuery, Result<IReadOnlyCollection<UsuarioAprovadoDto>>>
{
    public Task<Result<IReadOnlyCollection<UsuarioAprovadoDto>>> Handle(GetUsuariosAprovadosQuery request, CancellationToken cancellationToken) =>
        usuarioReadRepository.ListAprovadosAtivosAsync(cancellationToken);
}
