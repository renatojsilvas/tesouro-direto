using FluentAssertions;
using NSubstitute;
using TesouroDireto.Application.Usuarios;
using TesouroDireto.Domain.Common;
using TesouroDireto.Domain.Usuarios;

namespace TesouroDireto.Application.Tests.Usuarios;

public sealed class GetUsuariosAprovadosQueryHandlerTests
{
    private readonly IUsuarioReadRepository _readRepo = Substitute.For<IUsuarioReadRepository>();
    private readonly GetUsuariosAprovadosQueryHandler _handler;

    public GetUsuariosAprovadosQueryHandlerTests()
    {
        _handler = new GetUsuariosAprovadosQueryHandler(_readRepo);
    }

    [Fact]
    public async Task Handle_ShouldDelegateToReadRepository()
    {
        IReadOnlyCollection<UsuarioAprovadoDto> aprovados = new[]
        {
            new UsuarioAprovadoDto(Guid.NewGuid(), "sub-1", "aprovado@exemplo.com", "Aprovado", "User", DateTimeOffset.UtcNow)
        };

        _readRepo.ListAprovadosAtivosAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyCollection<UsuarioAprovadoDto>>.Success(aprovados));

        var result = await _handler.Handle(new GetUsuariosAprovadosQuery(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeEquivalentTo(aprovados);
    }

    [Fact]
    public async Task Handle_WhenRepositoryFails_ShouldPropagateError()
    {
        _readRepo.ListAprovadosAtivosAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyCollection<UsuarioAprovadoDto>>.Failure(UsuarioErrors.NotFound));

        var result = await _handler.Handle(new GetUsuariosAprovadosQuery(), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(UsuarioErrors.NotFound);
    }
}
