using FluentAssertions;
using MediatR;
using NSubstitute;
using TesouroDireto.Application.Common.Interfaces;
using TesouroDireto.Application.Importacao;
using TesouroDireto.Domain.Common;
using TesouroDireto.Infrastructure.Observability;

namespace TesouroDireto.Infrastructure.Tests.Observability;

public sealed class ImportCsvMetricsBehaviorTests
{
    private readonly IBusinessMetrics _metrics = Substitute.For<IBusinessMetrics>();

    [Fact]
    public async Task Handle_WhenResultIsSuccess_ShouldRecordOneSuccessAndReturnSameResult()
    {
        var expected = Result<ImportResult>.Success(new ImportResult(1, 1, 0, 0));

        var result = await HandleAsync(() => Task.FromResult(expected), CancellationToken.None);

        result.Should().BeSameAs(expected);
        _metrics.Received(1).RecordImportRun(Arg.Any<string>());
        _metrics.Received(1).RecordImportRun("success");
    }

    [Fact]
    public async Task Handle_WhenResultIsFailure_ShouldRecordOneFailureAndReturnSameResult()
    {
        var expected = Result<ImportResult>.Failure(ImportacaoErrors.DownloadFalhou("CSV source returned HTTP 503."));

        var result = await HandleAsync(() => Task.FromResult(expected), CancellationToken.None);

        result.Should().BeSameAs(expected);
        _metrics.Received(1).RecordImportRun(Arg.Any<string>());
        _metrics.Received(1).RecordImportRun("failure");
    }

    [Fact]
    public async Task Handle_WhenNextThrows_ShouldRecordOneFailureAndRethrow()
    {
        var exception = new IOException("connection reset");

        var act = () => HandleAsync(
            () => Task.FromException<Result<ImportResult>>(exception), CancellationToken.None);

        (await act.Should().ThrowAsync<IOException>()).Which.Should().BeSameAs(exception);
        _metrics.Received(1).RecordImportRun(Arg.Any<string>());
        _metrics.Received(1).RecordImportRun("failure");
    }

    [Fact]
    public async Task Handle_WhenCallerCancels_ShouldPropagateWithoutRecordingRun()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        var act = () => HandleAsync(
            () => Task.FromException<Result<ImportResult>>(new OperationCanceledException(cancellation.Token)),
            cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _metrics.DidNotReceive().RecordImportRun(Arg.Any<string>());
    }

    [Fact]
    public async Task Handle_WhenCancellationWasNotRequestedByCaller_ShouldRecordFailureAndRethrow()
    {
        var act = () => HandleAsync(
            () => Task.FromException<Result<ImportResult>>(new OperationCanceledException()),
            CancellationToken.None);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _metrics.Received(1).RecordImportRun("failure");
    }

    private Task<Result<ImportResult>> HandleAsync(
        Func<Task<Result<ImportResult>>> respond, CancellationToken cancellationToken) =>
        new ImportCsvMetricsBehavior(_metrics)
            .Handle(new ImportCsvCommand(), _ => respond(), cancellationToken);
}
