using Microsoft.Extensions.DependencyInjection;
using TesouroDireto.Domain.Usuarios;
using TesouroDireto.Infrastructure.Persistence;

namespace TesouroDireto.API.Tests.Integration;

internal static class ActingUserSeed
{
    public const string ActingUserSubHeader = "X-Acting-User-Sub";

    public static async Task<Usuario> SeedUsuarioAsync(
        ApiTestFactory factory, string email, string googleSub, PapelUsuario papel, bool aprovado = true)
    {
        Usuario? criado = null;

        await factory.SeedAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();

            var usuario = Usuario.Create(
                Email.Create(email).Value,
                "Usuario Teste",
                papel,
                new DateTimeOffset(2026, 8, 7, 9, 0, 0, TimeSpan.Zero),
                googleSub).Value;

            if (aprovado)
            {
                usuario.Aprovar(usuario.Id, new DateTimeOffset(2026, 8, 7, 10, 0, 0, TimeSpan.Zero));
            }

            await db.Usuarios.AddAsync(usuario);
            await db.SaveChangesAsync();

            criado = usuario;
        });

        return criado!;
    }

    public static Task<Usuario> SeedAdminAsync(ApiTestFactory factory, string googleSub = "sub-admin-tributos") =>
        SeedUsuarioAsync(factory, $"{googleSub}@exemplo.com", googleSub, PapelUsuario.Admin);

    public static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string path, object? body, string? actingUserSub)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = System.Net.Http.Json.JsonContent.Create(body);
        }

        if (actingUserSub is not null)
        {
            request.Headers.Add(ActingUserSubHeader, actingUserSub);
        }

        return await client.SendAsync(request, CancellationToken.None);
    }
}
