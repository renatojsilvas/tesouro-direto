using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using TesouroDireto.Application.ApiKeys;
using TesouroDireto.Application.Common.Interfaces;
using TesouroDireto.Application.Usuarios;
using TesouroDireto.Domain.ApiKeys;
using TesouroDireto.Domain.Common;
using TesouroDireto.Domain.Usuarios;

namespace TesouroDireto.Application.Tests.Usuarios;

public sealed class DesativarUsuarioCommandHandlerTests
{
    private readonly IUsuarioWriteRepository _writeRepo = Substitute.For<IUsuarioWriteRepository>();
    private readonly IApiKeyWriteRepository _apiKeyRepo = Substitute.For<IApiKeyWriteRepository>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly FakeTimeProvider _timeProvider = new(new DateTimeOffset(2026, 8, 9, 9, 0, 0, TimeSpan.Zero));
    private readonly DesativarUsuarioCommandHandler _handler;

    public DesativarUsuarioCommandHandlerTests()
    {
        _handler = new DesativarUsuarioCommandHandler(_writeRepo, _apiKeyRepo, _unitOfWork, _timeProvider);
    }

    [Fact]
    public async Task Handle_WhenSubUnknown_ShouldReturnNotFound()
    {
        _writeRepo.GetByGoogleSubAsync("sub-desconhecido", Arg.Any<CancellationToken>())
            .Returns(Result<Usuario>.Failure(UsuarioErrors.NotFound));

        var result = await _handler.Handle(new DesativarUsuarioCommand("sub-desconhecido"), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Usuario.NotFound");
        await _writeRepo.DidNotReceive().UpdateAsync(Arg.Any<Usuario>(), Arg.Any<CancellationToken>());
        await _apiKeyRepo.DidNotReceive().ListAtivasByDonoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        await _apiKeyRepo.DidNotReceive().UpdateAsync(Arg.Any<ApiKey>(), Arg.Any<CancellationToken>());
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenSubExists_ShouldDeactivateAndSave()
    {
        var usuario = Usuario.Create(
            Email.Create("ativo@exemplo.com").Value, "Ativo", PapelUsuario.User,
            new DateTimeOffset(2026, 8, 7, 9, 0, 0, TimeSpan.Zero), "sub-ativo").Value;

        _writeRepo.GetByGoogleSubAsync("sub-ativo", Arg.Any<CancellationToken>())
            .Returns(Result<Usuario>.Success(usuario));
        _writeRepo.UpdateAsync(usuario, Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        _apiKeyRepo.ListAtivasByDonoAsync(usuario.Id, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<ApiKey>>.Success([]));

        var result = await _handler.Handle(new DesativarUsuarioCommand("sub-ativo"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        usuario.Ativo.Should().BeFalse();
        await _writeRepo.Received(1).UpdateAsync(usuario, Arg.Any<CancellationToken>());
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    private static Usuario NovoUsuario() =>
        Usuario.Create(
            Email.Create("dono@exemplo.com").Value, "Dono", PapelUsuario.User,
            new DateTimeOffset(2026, 8, 7, 9, 0, 0, TimeSpan.Zero), "sub-dono").Value;

    private static ApiKey NovaChave(Guid donoId, string raw) =>
        ApiKey.Create("Chave", ApiKeyHash.FromRawKey(raw), "abcd1234", donoId,
            new DateTimeOffset(2026, 8, 6, 12, 0, 0, TimeSpan.Zero)).Value;

    private void ConfigurarUsuarioEChaves(Usuario usuario, params ApiKey[] chaves)
    {
        _writeRepo.GetByGoogleSubAsync("sub-dono", Arg.Any<CancellationToken>())
            .Returns(Result<Usuario>.Success(usuario));
        _writeRepo.UpdateAsync(usuario, Arg.Any<CancellationToken>()).Returns(Result.Success());
        _apiKeyRepo.ListAtivasByDonoAsync(usuario.Id, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<ApiKey>>.Success(chaves));
        _apiKeyRepo.UpdateAsync(Arg.Any<ApiKey>(), Arg.Any<CancellationToken>()).Returns(Result.Success());
    }

    [Fact]
    public async Task Handle_ShouldRevokeAllActiveKeysOfDonoWithCurrentTimeAndSaveOnce()
    {
        var usuario = NovoUsuario();
        var k1 = NovaChave(usuario.Id, "k1");
        var k2 = NovaChave(usuario.Id, "k2");
        ConfigurarUsuarioEChaves(usuario, k1, k2);

        var result = await _handler.Handle(new DesativarUsuarioCommand("sub-dono"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        usuario.Ativo.Should().BeFalse();
        k1.Ativa.Should().BeFalse();
        k2.Ativa.Should().BeFalse();
        k1.RevogadaEm.Should().Be(_timeProvider.GetUtcNow());
        k2.RevogadaEm.Should().Be(_timeProvider.GetUtcNow());
        await _apiKeyRepo.Received(1).UpdateAsync(k1, Arg.Any<CancellationToken>());
        await _apiKeyRepo.Received(1).UpdateAsync(k2, Arg.Any<CancellationToken>());
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenKeyAlreadyRevoked_ShouldKeepOriginalRevocationDate()
    {
        var usuario = NovoUsuario();
        var jaRevogada = NovaChave(usuario.Id, "antiga");
        var dataOriginal = new DateTimeOffset(2026, 8, 8, 10, 0, 0, TimeSpan.Zero);
        jaRevogada.Revogar(dataOriginal);
        ConfigurarUsuarioEChaves(usuario, jaRevogada);

        var result = await _handler.Handle(new DesativarUsuarioCommand("sub-dono"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        jaRevogada.RevogadaEm.Should().Be(dataOriginal);
    }

    [Fact]
    public async Task Handle_WhenListingKeysFails_ShouldReturnFailureAndNotSave()
    {
        var usuario = NovoUsuario();
        ConfigurarUsuarioEChaves(usuario);
        _apiKeyRepo.ListAtivasByDonoAsync(usuario.Id, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<ApiKey>>.Failure(new Error("Test", "falha")));

        var result = await _handler.Handle(new DesativarUsuarioCommand("sub-dono"), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }
}
