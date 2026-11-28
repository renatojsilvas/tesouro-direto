using FluentAssertions;
using MediatR;
using NSubstitute;
using TesouroDireto.Application.Common.Interfaces;
using TesouroDireto.Application.Feriados;
using TesouroDireto.Domain.Common;
using TesouroDireto.Domain.Feriados;
using TesouroDireto.Infrastructure.Observability;

namespace TesouroDireto.Infrastructure.Tests.Observability;

public sealed class FeriadoImportMetricsBehaviorTests
{
    private readonly IBusinessMetrics _metrics = Substitute.For<IBusinessMetrics>();

    [Fact]
    public async Task Handle_WhenResultIsSuccess_ShouldRecordOneSuccessAndReturnSameResult()
    {
        var expected = Result<ImportFeriadosResult>.Success(new ImportFeriadosResult(1, 0));

        var result = await HandleAsync(() => Task.FromResult(expected), CancellationToken.None);

        result.Should().BeSameAs(expected);
        _metrics.Received(1).RecordFeriadosImportRun(Arg.Any<string>());
        _metrics.Received(1).RecordFeriadosImportRun("success");
    }

    [Fact]
    public async Task Handle_WhenResultIsFailure_ShouldRecordOneFailureAndReturnSameResult()
    {
        var expected = Result<ImportFeriadosResult>.Failure(FeriadoErrors.ImportSemRegistros);

        var result = await HandleAsync(() => Task.FromResult(expected), CancellationToken.None);

        result.Should().BeSameAs(expected);
        _metrics.Received(1).RecordFeriadosImportRun(Arg.Any<string>());
        _metrics.Received(1).RecordFeriadosImportRun("failure");
    }

    [Fact]
    public async Task Handle_WhenNextThrows_ShouldRecordOneFailureAndRethrow()
    {
        var exception = new InvalidOperationException("save failed");

        var act = () => HandleAsync(
            () => Task.FromException<Result<ImportFeriadosResult>>(exception), CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(exception);
        _metrics.Received(1).RecordFeriadosImportRun(Arg.Any<string>());
        _metrics.Received(1).RecordFeriadosImportRun("failure");
    }

    [Fact]
    public async Task Handle_WhenCallerCancels_ShouldPropagateWithoutRecordingRun()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        var act = () => HandleAsync(
            () => Task.FromException<Result<ImportFeriadosResult>>(new OperationCanceledException(cancellation.Token)),
            cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _metrics.DidNotReceive().RecordFeriadosImportRun(Arg.Any<string>());
    }

    [Fact]
    public async Task Handle_WhenCancellationWasNotRequestedByCaller_ShouldRecordFailureAndRethrow()
    {
        var act = () => HandleAsync(
            () => Task.FromException<Result<ImportFeriadosResult>>(new OperationCanceledException()),
            CancellationToken.None);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _metrics.Received(1).RecordFeriadosImportRun("failure");
    }

    private Task<Result<ImportFeriadosResult>> HandleAsync(
        Func<Task<Result<ImportFeriadosResult>>> respond, CancellationToken cancellationToken) =>
        new FeriadoImportMetricsBehavior(_metrics)
            .Handle(new ImportFeriadosCommand(), _ => respond(), cancellationToken);
}
