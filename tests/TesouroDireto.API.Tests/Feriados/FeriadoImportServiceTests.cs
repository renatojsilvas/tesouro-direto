using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using NSubstitute;
using TesouroDireto.Application.Feriados;
using TesouroDireto.Domain.Feriados;
using TesouroDireto.Infrastructure.Feriados;

namespace TesouroDireto.API.Tests.Feriados;

public sealed class FeriadoImportServiceTests
{
    private const string TestXlsResource = "TesouroDireto.API.Tests.Feriados.feriados_test.xls";

    [Fact]
    public async Task GetFeriadosAsync_WithValidXls_ShouldParseAllRecords()
    {
        var service = CreateService(GetTestXlsBytes(), "https://example.com/feriados.xls");

        var result = await service.GetFeriadosAsync(CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var records = result.Value;
        records.Should().HaveCount(5);
        records.Should().Contain(r => r.Descricao == "Natal" && r.Data == new DateOnly(2024, 12, 25));
        records.Should().Contain(r => r.Descricao == "Confraternização Universal" && r.Data == new DateOnly(2024, 1, 1));
        records.Should().Contain(r => r.Descricao == "Carnaval" && r.Data == new DateOnly(2024, 2, 12));
        records.Should().Contain(r => r.Descricao == "Paixão de Cristo" && r.Data == new DateOnly(2024, 3, 29));
    }

    [Fact]
    public async Task GetFeriadosAsync_ShouldSkipFooterRows()
    {
        var service = CreateService(GetTestXlsBytes(), "https://example.com/feriados.xls");

        var result = await service.GetFeriadosAsync(CancellationToken.None);

        result.Value.Should().NotBeEmpty();
        result.Value.Should().NotContain(r => r.Descricao.Contains("Fonte"));
    }

    [Fact]
    public async Task GetFeriadosAsync_WithNonSeekableStream_ShouldStillWork()
    {
        var service = CreateServiceWithNonSeekableStream(
            GetTestXlsBytes(), "https://example.com/feriados.xls");

        var result = await service.GetFeriadosAsync(CancellationToken.None);

        result.Value.Should().HaveCount(5);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("http://example.com/feriados.xls")]
    [InlineData("feriados.xls")]
    public async Task GetFeriadosAsync_WithMissingOrNonHttpsUrl_ShouldReturnFailure(string url)
    {
        var service = CreateService([], url);

        var result = await service.GetFeriadosAsync(CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(FeriadoErrors.ImportUrlInvalida);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task GetFeriadosAsync_WithNonSuccessStatus_ShouldReturnFailureAndDisposeResponse(
        HttpStatusCode statusCode)
    {
        var content = new TrackingContent([]);
        var service = CreateService(() => new HttpResponseMessage(statusCode) { Content = content });

        var result = await service.GetFeriadosAsync(CancellationToken.None);

        result.Error.Should().Be(FeriadoErrors.ImportStatusInesperado);
        content.Disposed.Should().BeTrue();
    }

    [Fact]
    public async Task GetFeriadosAsync_AfterSuccessfulDownload_ShouldDisposeResponse()
    {
        var content = new TrackingContent(GetTestXlsBytes());
        var service = CreateService(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = content });

        var result = await service.GetFeriadosAsync(CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        content.Disposed.Should().BeTrue();
    }

    [Fact]
    public async Task GetFeriadosAsync_WhenRequestThrows_ShouldReturnFailure()
    {
        var service = CreateService(() => throw new HttpRequestException("network down"));

        var result = await service.GetFeriadosAsync(CancellationToken.None);

        result.Error.Should().Be(FeriadoErrors.ImportDownloadFalhou);
    }

    [Fact]
    public async Task GetFeriadosAsync_WhenRequestTimesOutInternally_ShouldReturnFailure()
    {
        var service = CreateService(() => throw new TaskCanceledException("timeout"));

        var result = await service.GetFeriadosAsync(CancellationToken.None);

        result.Error.Should().Be(FeriadoErrors.ImportDownloadFalhou);
    }

    [Fact]
    public async Task GetFeriadosAsync_WhenBodyReadThrowsAfterHeaders_ShouldReturnFailure()
    {
        var content = new ThrowingContent(() => new IOException("connection reset"));
        var service = CreateService(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = content });

        var result = await service.GetFeriadosAsync(CancellationToken.None);

        content.ReadAttempted.Should().BeTrue();
        result.Error.Should().Be(FeriadoErrors.ImportDownloadFalhou);
    }

    [Fact]
    public async Task GetFeriadosAsync_WhenCallerCancelsDuringRequest_ShouldThrowOperationCanceled()
    {
        using var cancellation = new CancellationTokenSource();
        var service = CreateService(() =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        });

        var act = () => service.GetFeriadosAsync(cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task GetFeriadosAsync_WhenCallerCancelsDuringBodyRead_ShouldThrowOperationCanceled()
    {
        using var cancellation = new CancellationTokenSource();
        var content = new ThrowingContent(() =>
        {
            cancellation.Cancel();
            return new IOException("aborted");
        });
        var service = CreateService(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = content });

        var act = () => service.GetFeriadosAsync(cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        content.ReadAttempted.Should().BeTrue();
    }

    [Fact]
    public async Task GetFeriadosAsync_WithHtmlAndStatus200_ShouldReturnUnreadableFailure()
    {
        var service = CreateService(
            Encoding.UTF8.GetBytes("<html><body>Manutencao</body></html>"), "https://example.com/feriados.xls");

        var result = await service.GetFeriadosAsync(CancellationToken.None);

        result.Error.Should().Be(FeriadoErrors.ImportPlanilhaIlegivel);
    }

    [Fact]
    public async Task GetFeriadosAsync_WithDateRowAndFewerColumns_ShouldReturnUnreadableFailure()
    {
        var xls = Biff2Workbook.WithDateRow(cells: []);
        var service = CreateService(xls, "https://example.com/feriados.xls");

        var result = await service.GetFeriadosAsync(CancellationToken.None);

        result.Error.Should().Be(FeriadoErrors.ImportPlanilhaIlegivel);
    }

    [Fact]
    public async Task GetFeriadosAsync_WithUnexpectedDescriptionType_ShouldReturnUnreadableFailure()
    {
        var xls = Biff2Workbook.WithDateRow(cells: [Biff2Cell.Text("x"), Biff2Cell.Number(1)]);
        var service = CreateService(xls, "https://example.com/feriados.xls");

        var result = await service.GetFeriadosAsync(CancellationToken.None);

        result.Error.Should().Be(FeriadoErrors.ImportPlanilhaIlegivel);
    }

    [Fact]
    public async Task GetFeriadosAsync_WithBiff2DateRowAndDescription_ShouldParseIt()
    {
        var xls = Biff2Workbook.WithDateRow(cells: [Biff2Cell.Text("x"), Biff2Cell.Text("Natal")]);
        var service = CreateService(xls, "https://example.com/feriados.xls");

        var result = await service.GetFeriadosAsync(CancellationToken.None);

        result.Value.Should().ContainSingle()
            .Which.Should().Be(new FeriadoRecord(new DateOnly(2024, 12, 25), "Natal"));
    }

    private static byte[] GetTestXlsBytes()
    {
        using var stream = typeof(FeriadoImportServiceTests).Assembly
            .GetManifestResourceStream(TestXlsResource)!;
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    private static FeriadoImportService CreateService(byte[] xlsBytes, string url)
    {
        var handler = new FakeHttpMessageHandler(xlsBytes);
        var httpClient = new HttpClient(handler);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FeriadoImport:Url"] = url
            })
            .Build();
        var logger = Substitute.For<ILogger<FeriadoImportService>>();

        return new FeriadoImportService(httpClient, configuration, logger);
    }

    private static FeriadoImportService CreateServiceWithNonSeekableStream(byte[] xlsBytes, string url)
    {
        var handler = new NonSeekableHttpMessageHandler(xlsBytes);
        var httpClient = new HttpClient(handler);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FeriadoImport:Url"] = url
            })
            .Build();
        var logger = Substitute.For<ILogger<FeriadoImportService>>();

        return new FeriadoImportService(httpClient, configuration, logger);
    }

    private static FeriadoImportService CreateService(Func<HttpResponseMessage> respond)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FeriadoImport:Url"] = "https://example.com/feriados.xls"
            })
            .Build();

        return new FeriadoImportService(
            new HttpClient(new DelegateHttpMessageHandler(respond)),
            configuration,
            Substitute.For<ILogger<FeriadoImportService>>());
    }

    private sealed class DelegateHttpMessageHandler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond());
    }

    private sealed class TrackingContent(byte[] content) : ByteArrayContent(content)
    {
        public bool Disposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class ThrowingContent(Func<Exception> failure) : HttpContent
    {
        public bool ReadAttempted { get; private set; }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            ReadAttempted = true;
            throw failure();
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class FakeHttpMessageHandler(byte[] content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(content)
            };
            return Task.FromResult(response);
        }
    }

    private sealed class NonSeekableHttpMessageHandler(byte[] content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new NonSeekableStream(content))
            };
            return Task.FromResult(response);
        }
    }

    private sealed class NonSeekableStream(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;

        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();

        public override long Position
        {
            get => base.Position;
            set => throw new NotSupportedException();
        }
    }
}
