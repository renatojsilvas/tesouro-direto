using MediatR;
using TesouroDireto.Domain.Common;

namespace TesouroDireto.Application.Usuarios;

public sealed record GetUsuariosAprovadosQuery : IRequest<Result<IReadOnlyCollection<UsuarioAprovadoDto>>>;
