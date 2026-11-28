namespace TesouroDireto.Web.Contracts;

public sealed record UsuarioAprovadoItem(
    Guid Id,
    string GoogleSub,
    string Email,
    string Nome,
    string Papel,
    DateTimeOffset? AprovadoEm);
