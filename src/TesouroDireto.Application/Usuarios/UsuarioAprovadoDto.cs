namespace TesouroDireto.Application.Usuarios;

public sealed record UsuarioAprovadoDto(
    Guid Id,
    string GoogleSub,
    string Email,
    string Nome,
    string Papel,
    DateTimeOffset? AprovadoEm);
