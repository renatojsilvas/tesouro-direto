using FluentAssertions;
using NSubstitute;
using TesouroDireto.Application.Common.Interfaces;
using TesouroDireto.Application.Feriados;
using TesouroDireto.Domain.Common;
using TesouroDireto.Domain.Feriados;

namespace TesouroDireto.Application.Tests.Feriados;

public sealed class ImportFeriadosCommandHandlerTests
{
    private readonly IFeriadoImportService _importService = Substitute.For<IFeriadoImportService>();
    private readonly IFeriadoWriteRepository _writeRepo = Substitute.For<IFeriadoWriteRepository>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly IBusinessMetrics _metrics = Substitute.For<IBusinessMetrics>();
    private readonly ImportFeriadosCommandHandler _handler;

    public ImportFeriadosCommandHandlerTests()
    {
        _handler = new ImportFeriadosCommandHandler(_importService, _writeRepo, _unitOfWork, _metrics);

        _writeRepo.AddRangeAsync(Arg.Any<IReadOnlyCollection<Feriado>>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
    }

    [Fact]
    public async Task Handle_WithNewFeriados_ShouldImportAll()
    {
        var records = new List<FeriadoRecord>
        {
            new(new DateOnly(2024, 12, 25), "Natal"),
            new(new DateOnly(2024, 1, 1), "Confraternização Universal")
        };
        GivenRecords(records.ToArray());
        _writeRepo.GetExistingDatasAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyCollection<DateOnly>>.Success(Array.Empty<DateOnly>()));

        var result = await _handler.Handle(new ImportFeriadosCommand(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.FeriadosImportados.Should().Be(2);
        result.Value.FeriadosIgnorados.Should().Be(0);
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
        _metrics.Received(1).RecordFeriadosMaiorAno(2024);
    }

    [Fact]
    public async Task Handle_WithExistingFeriados_ShouldSkipDuplicates()
    {
        var records = new List<FeriadoRecord>
        {
            new(new DateOnly(2024, 12, 25), "Natal"),
            new(new DateOnly(2024, 1, 1), "Confraternização Universal")
        };
        GivenRecords(records.ToArray());
        _writeRepo.GetExistingDatasAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyCollection<DateOnly>>.Success(
                new[] { new DateOnly(2024, 12, 25) } as IReadOnlyCollection<DateOnly>));

        var result = await _handler.Handle(new ImportFeriadosCommand(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.FeriadosImportados.Should().Be(1);
        result.Value.FeriadosIgnorados.Should().Be(1);
    }

    [Fact]
    public async Task Handle_WithAllExisting_ShouldNotCallSave()
    {
        var records = new List<FeriadoRecord>
        {
            new(new DateOnly(2024, 12, 25), "Natal")
        };
        GivenRecords(records.ToArray());
        _writeRepo.GetExistingDatasAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyCollection<DateOnly>>.Success(
                new[] { new DateOnly(2024, 12, 25) } as IReadOnlyCollection<DateOnly>));

        var result = await _handler.Handle(new ImportFeriadosCommand(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.FeriadosImportados.Should().Be(0);
        result.Value.FeriadosIgnorados.Should().Be(1);
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
        _metrics.Received(1).RecordFeriadosMaiorAno(2024);
    }

    [Fact]
    public async Task Handle_WhenGetExistingFails_ShouldReturnFailure()
    {
        GivenRecords();
        _writeRepo.GetExistingDatasAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyCollection<DateOnly>>.Failure(
                new Error("Repository.Error", "Database error")));

        var result = await _handler.Handle(new ImportFeriadosCommand(), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        _metrics.DidNotReceive().RecordFeriadosMaiorAno(Arg.Any<int>());
    }

    [Fact]
    public async Task Handle_WhenImportServiceFails_ShouldReturnSameErrorWithoutPersisting()
    {
        GivenExisting(new DateOnly(2024, 12, 25));
        _importService.GetFeriadosAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyCollection<FeriadoRecord>>.Failure(FeriadoErrors.ImportDownloadFalhou));

        var result = await _handler.Handle(new ImportFeriadosCommand(), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(FeriadoErrors.ImportDownloadFalhou);
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
        _metrics.DidNotReceive().RecordFeriadosMaiorAno(Arg.Any<int>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Handle_WithNoValidRecord_ShouldReturnFailure(bool hasInvalidRecord)
    {
        GivenExisting(new DateOnly(2024, 12, 25));
        GivenRecords(hasInvalidRecord ? [new FeriadoRecord(DateOnly.MinValue, "Invalido")] : []);

        var result = await _handler.Handle(new ImportFeriadosCommand(), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(FeriadoErrors.ImportSemRegistros);
        _metrics.DidNotReceive().RecordFeriadosMaiorAno(Arg.Any<int>());
    }

    [Fact]
    public async Task Handle_ShouldReportHighestYearAmongExistingAndNew()
    {
        GivenExisting(new DateOnly(2030, 1, 1));
        GivenRecords(new FeriadoRecord(new DateOnly(2027, 12, 25), "Natal"));

        await _handler.Handle(new ImportFeriadosCommand(), CancellationToken.None);

        _metrics.Received(1).RecordFeriadosMaiorAno(2030);
    }

    [Fact]
    public async Task Handle_WhenAddRangeFails_ShouldReturnFailureAndKeepHighestYear()
    {
        GivenExisting();
        GivenRecords(new FeriadoRecord(new DateOnly(2027, 12, 25), "Natal"));
        _writeRepo.AddRangeAsync(Arg.Any<IReadOnlyCollection<Feriado>>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure(new Error("Repository.Error", "Database error")));

        var result = await _handler.Handle(new ImportFeriadosCommand(), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        _metrics.DidNotReceive().RecordFeriadosMaiorAno(Arg.Any<int>());
    }

    [Fact]
    public async Task Handle_WhenSaveChangesThrows_ShouldPropagateAndKeepHighestYear()
    {
        GivenExisting();
        GivenRecords(new FeriadoRecord(new DateOnly(2027, 12, 25), "Natal"));
        var exception = new InvalidOperationException("save failed");
        _unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException(exception));

        var act = () => _handler.Handle(new ImportFeriadosCommand(), CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(exception);
        _metrics.DidNotReceive().RecordFeriadosMaiorAno(Arg.Any<int>());
    }

    private void GivenRecords(params FeriadoRecord[] records) =>
        _importService.GetFeriadosAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyCollection<FeriadoRecord>>.Success(records));

    private void GivenExisting(params DateOnly[] datas) =>
        _writeRepo.GetExistingDatasAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyCollection<DateOnly>>.Success(datas));
}
