using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using NSubstitute;
using TesouroDireto.Application.Importacao;
using TesouroDireto.Infrastructure.CsvImport;

namespace TesouroDireto.API.Tests.CsvImport;

public sealed class CsvImportServiceTests
{
    [Fact]
    public async Task OpenAsync_WithBlankLine_ShouldReportPhysicalLineNumber()
    {
        var csv = string.Join('\n',
            "TipoTitulo;DataVencimento;DataBase;TaxaCompra;TaxaVenda;PuCompra;PuVenda;PuBase",
            "Tesouro Prefixado 2025;01/01/2025;02/01/2023;13,12;13,18;756,43;755,39;756,43",
            "",
            "Tesouro Prefixado 2025;invalid-date;02/01/2023;13,12;13,18;756,43;755,39;756,43");

        var service = CreateService(csv, "https://example.com/data.csv");

        var lines = await ReadAllAsync(service);

        lines.Should().HaveCount(2);

        lines[0].LineNumber.Should().Be(2);
        lines[0].Record.IsSuccess.Should().BeTrue();

        lines[1].LineNumber.Should().Be(4);
        lines[1].Record.IsFailure.Should().BeTrue();
    }

    [Fact]
    public async Task OpenAsync_WithMultipleBlankLines_ShouldKeepCountingPhysicalLines()
    {
        var csv = string.Join('\n',
            "TipoTitulo;DataVencimento;DataBase;TaxaCompra;TaxaVenda;PuCompra;PuVenda;PuBase",
            "",
            "",
            "Tesouro Prefixado 2025;01/01/2025;02/01/2023;13,12;13,18;756,43;755,39;756,43");

        var service = CreateService(csv, "https://example.com/data.csv");

        var lines = await ReadAllAsync(service);

        lines.Should().ContainSingle();
        lines[0].LineNumber.Should().Be(4);
        lines[0].Record.IsSuccess.Should().BeTrue();
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, "503")]
    [InlineData(HttpStatusCode.NotFound, "404")]
    public async Task OpenAsync_WhenSourceReturnsHttpError_ShouldFailWithDownloadErrorNamingStatus(
        HttpStatusCode statusCode, string expectedStatus)
    {
        var service = CreateService(new StubHandler(() => new HttpResponseMessage(statusCode)), "https://example.com/data.csv");

        var result = await service.OpenAsync(CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("CsvImport.DownloadFalhou");
        result.Error.Description.Should().Contain(expectedStatus);
    }

    [Fact]
    public async Task OpenAsync_WhenRequestThrows_ShouldFailWithDownloadError()
    {
        var service = CreateService(
            new StubHandler(() => throw new HttpRequestException("network down")), "https://example.com/data.csv");

        var result = await service.OpenAsync(CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("CsvImport.DownloadFalhou");
    }

    [Fact]
    public async Task OpenAsync_WhenCallerCancels_ShouldRethrow()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var service = CreateService(
            new StubHandler(() => throw new OperationCanceledException(cancellation.Token)), "https://example.com/data.csv");

        var act = () => service.OpenAsync(cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("http://example.com/data.csv")]
    [InlineData("not a url")]
    public async Task OpenAsync_WhenUrlIsBlankOrNotHttps_ShouldFailWithUrlError(string url)
    {
        var service = CreateService(new StubHandler(() => new HttpResponseMessage(HttpStatusCode.OK)), url);

        var result = await service.OpenAsync(CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("CsvImport.UrlInvalida");
    }

    [Fact]
    public async Task OpenAsync_WhenEnumerationCompletes_ShouldDisposeResponse()
    {
        var content = new TrackingContent("header\nline-a;x\n");
        var service = CreateService(
            new StubHandler(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = content }),
            "https://example.com/data.csv");

        await ReadAllAsync(service);

        content.Disposed.Should().BeTrue();
    }

    [Fact]
    public async Task OpenAsync_WhenEnumerationIsAbandoned_ShouldDisposeResponse()
    {
        var content = new TrackingContent(
            "header\nTesouro Prefixado 2025;01/01/2025;02/01/2023;13,12;13,18;756,43;755,39;756,43\n" +
            "Tesouro Prefixado 2025;01/01/2025;03/01/2023;13,12;13,18;756,43;755,39;756,43\n");
        var service = CreateService(
            new StubHandler(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = content }),
            "https://example.com/data.csv");

        var opened = await service.OpenAsync(CancellationToken.None);
        await foreach (var _ in opened.Value)
        {
            break;
        }

        content.Disposed.Should().BeTrue();
    }

    [Fact]
    public async Task OpenAsync_WhenEnumeratorIsDisposedBeforeFirstRead_ShouldDisposeResponse()
    {
        var content = new TrackingContent("header\n");
        var service = CreateService(
            new StubHandler(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = content }),
            "https://example.com/data.csv");

        var opened = await service.OpenAsync(CancellationToken.None);
        await using (opened.Value.GetAsyncEnumerator(CancellationToken.None))
        {
        }

        content.Disposed.Should().BeTrue();
    }

    private static async Task<List<CsvRecordLine>> ReadAllAsync(CsvImportService service)
    {
        var opened = await service.OpenAsync(CancellationToken.None);
        opened.IsSuccess.Should().BeTrue();

        var lines = new List<CsvRecordLine>();
        await foreach (var line in opened.Value)
        {
            lines.Add(line);
        }

        return lines;
    }

    private static CsvImportService CreateService(string csvContent, string url) =>
        CreateService(
            new StubHandler(() => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Encoding.UTF8.GetBytes(csvContent))
            }),
            url);

    private static CsvImportService CreateService(HttpMessageHandler handler, string url)
    {
        var httpClient = new HttpClient(handler);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CsvImport:Url"] = url
            })
            .Build();
        var logger = Substitute.For<ILogger<CsvImportService>>();

        return new CsvImportService(httpClient, configuration, logger);
    }

    private sealed class TrackingContent(string text) : HttpContent
    {
        public bool Disposed { get; private set; }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(Encoding.UTF8.GetBytes(text)).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class StubHandler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond());
    }
}
