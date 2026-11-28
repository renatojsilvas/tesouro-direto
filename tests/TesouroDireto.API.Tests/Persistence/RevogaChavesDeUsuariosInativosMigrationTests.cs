using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using TesouroDireto.Infrastructure.Persistence;

namespace TesouroDireto.API.Tests.Persistence;

public sealed class RevogaChavesDeUsuariosInativosMigrationTests : IAsyncLifetime
{
    private const string MigrationAnterior = "20260816171336_AddPrecoTaxaDataBaseIndex";
    private const string MigrationAlvo = "20261128232205_RevogaChavesDeUsuariosInativos";

    private readonly Testcontainers.PostgreSql.PostgreSqlContainer _postgres = new Testcontainers.PostgreSql.PostgreSqlBuilder("postgres:16-alpine")
        .Build();

    public Task InitializeAsync() => _postgres.StartAsync();

    public Task DisposeAsync() => _postgres.DisposeAsync().AsTask();

    private async Task ExecAsync(string sql, params (string Nome, object Valor)[] parametros)
    {
        await using var conn = new NpgsqlConnection(_postgres.GetConnectionString());
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (nome, valor) in parametros)
            cmd.Parameters.AddWithValue(nome, valor);
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task<(bool Ativa, DateTimeOffset? RevogadaEm)> LerChaveAsync(Guid id)
    {
        await using var conn = new NpgsqlConnection(_postgres.GetConnectionString());
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT ativa, revogada_em FROM api_keys WHERE id = @id", conn);
        cmd.Parameters.AddWithValue("id", id);
        await using var r = await cmd.ExecuteReaderAsync();
        (await r.ReadAsync()).Should().BeTrue();
        return (r.GetBoolean(0), r.IsDBNull(1) ? null : r.GetFieldValue<DateTimeOffset>(1));
    }

    private Task InserirUsuarioAsync(Guid id, bool ativo) => ExecAsync(
        "INSERT INTO usuarios (id, email, nome, papel, aprovado, criado_em, ativo) " +
        "VALUES (@id, @email, 'Fulano', 'User', true, now(), @ativo)",
        ("id", id), ("email", $"{id}@exemplo.com"), ("ativo", ativo));

    private Task InserirChaveAsync(Guid id, Guid dono, bool ativa, DateTimeOffset? revogadaEm) => ExecAsync(
        "INSERT INTO api_keys (id, nome, hash, prefixo, dono_usuario_id, ativa, criada_em, revogada_em) " +
        "VALUES (@id, 'k', @hash, 'td_', @dono, @ativa, now(), @revogada)",
        ("id", id), ("hash", id.ToString("N") + id.ToString("N")), ("dono", dono), ("ativa", ativa),
        ("revogada", (object?)revogadaEm ?? DBNull.Value));

    [Fact]
    public async Task Up_RevogaChavesAtivasSomenteDeUsuariosInativos()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(_postgres.GetConnectionString())
            .Options;
        await using var db = new AppDbContext(options);
        var migrator = db.GetService<IMigrator>();

        await migrator.MigrateAsync(MigrationAnterior);

        var inativo = Guid.NewGuid();
        var ativo = Guid.NewGuid();
        var inativoComChaveJaRevogada = Guid.NewGuid();
        await InserirUsuarioAsync(inativo, false);
        await InserirUsuarioAsync(ativo, true);
        await InserirUsuarioAsync(inativoComChaveJaRevogada, false);

        var chaveInativo = Guid.NewGuid();
        var chaveAtivo = Guid.NewGuid();
        var chaveJaRevogada = Guid.NewGuid();
        var dataAntiga = new DateTimeOffset(2026, 1, 15, 10, 0, 0, TimeSpan.Zero);
        await InserirChaveAsync(chaveInativo, inativo, true, null);
        await InserirChaveAsync(chaveAtivo, ativo, true, null);
        await InserirChaveAsync(chaveJaRevogada, inativoComChaveJaRevogada, false, dataAntiga);

        var antes = DateTimeOffset.UtcNow.AddMinutes(-1);
        await migrator.MigrateAsync(MigrationAlvo);

        var revogada = await LerChaveAsync(chaveInativo);
        revogada.Ativa.Should().BeFalse();
        revogada.RevogadaEm.Should().NotBeNull().And.Subject.Should().BeAfter(antes);

        var intacta = await LerChaveAsync(chaveAtivo);
        intacta.Ativa.Should().BeTrue();
        intacta.RevogadaEm.Should().BeNull();

        var antiga = await LerChaveAsync(chaveJaRevogada);
        antiga.Ativa.Should().BeFalse();
        antiga.RevogadaEm.Should().Be(dataAntiga);
    }
}
