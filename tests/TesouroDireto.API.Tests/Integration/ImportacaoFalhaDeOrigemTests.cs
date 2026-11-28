using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Quartz;
using System.Net.Http.Json;
using TesouroDireto.Application.Common.Interfaces;
using TesouroDireto.Application.Importacao;
using TesouroDireto.Domain.Common;
using TesouroDireto.Infrastructure.CsvImport;

namespace TesouroDireto.API.Tests.Integration;

[Collection("api")]
public sealed class ImportacaoFalhaDeOrigemTests(ApiTestFactory factory) : IAsyncLifetime
{
    private const string Header = "TipoTitulo;DataVencimento;DataBase;TaxaCompra;TaxaVenda;PuCompra;PuVenda;PuBase";
    private const string ValidRow = "Tesouro Prefixado 2027;01/01/2027;02/01/2023;13,12;13,18;756,43;755,39;756,43";
    private const string GaugeName = "import_last_success_timestamp_seconds";

    private readonly HttpClient _client = factory.CreateClient();
    private readonly HttpClient _authenticatedClient = factory.CreateAuthenticatedClient();

    public async Task InitializeAsync()
    {
        await factory.ResetAsync();
        factory.Services.GetRequiredService<IBusinessMetrics>();
    }

    public Task DisposeAsync()
    {
        factory.ClearCsvSource();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Job_WhenSourceReturns503_ShouldFailCountOneFailureAndKeepTimestamp()
    {
        factory.UseCsvSource(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var before = await ScrapeAfterGaugeWindowAsync();

        var (result, thrown) = await RunJobAsync();

        thrown.Should().BeNull();
        result.Should().NotBeNull();
        result!.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("CsvImport.DownloadFalhou");
        result.Error.Description.Should().Contain("503");

        var after = await ScrapeMetricsAsync();
        RunsDelta(before, after, "failure").Should().Be(1);
        RunsDelta(before, after, "success").Should().Be(0);
        GaugeOrNull(after).Should().Be(GaugeOrNull(before));
    }

    [Fact]
    public async Task PostImportacao_WhenSourceReturns503_ShouldReturn400WithDownloadCodeCountOneFailureAndKeepTimestamp()
    {
        factory.UseCsvSource(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var before = await ScrapeAfterGaugeWindowAsync();

        var response = await _authenticatedClient.PostAsync("/v1/importacao", null, CancellationToken.None);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(cancellationToken: CancellationToken.None);
        problem!.Extensions["code"]!.ToString().Should().Be("CsvImport.DownloadFalhou");

        var after = await ScrapeMetricsAsync();
        RunsDelta(before, after, "failure").Should().Be(1);
        RunsDelta(before, after, "success").Should().Be(0);
        GaugeOrNull(after).Should().Be(GaugeOrNull(before));
    }

    [Fact]
    public async Task Job_WhenSourceHasOnlyHeader_ShouldFailWithSemRegistrosAndCountOneFailure()
    {
        factory.UseCsvSource(_ => CsvResponse(Header + "\n"));
        var before = await ScrapeAfterGaugeWindowAsync();

        var (result, thrown) = await RunJobAsync();

        thrown.Should().BeNull();
        result!.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("CsvImport.ImportSemRegistros");

        var after = await ScrapeMetricsAsync();
        RunsDelta(before, after, "failure").Should().Be(1);
        RunsDelta(before, after, "success").Should().Be(0);
        GaugeOrNull(after).Should().Be(GaugeOrNull(before));
    }

    [Fact]
    public async Task Job_WhenBodyThrowsMidRead_ShouldCountOneFailureRethrowAndKeepTimestamp()
    {
        factory.UseCsvSource(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ThrowingContent(Header + "\n" + ValidRow + "\n")
        });
        var before = await ScrapeAfterGaugeWindowAsync();

        var (result, thrown) = await RunJobAsync();

        result.Should().BeNull();
        thrown.Should().NotBeNull();

        var after = await ScrapeMetricsAsync();
        RunsDelta(before, after, "failure").Should().Be(1);
        RunsDelta(before, after, "success").Should().Be(0);
        GaugeOrNull(after).Should().Be(GaugeOrNull(before));
    }

    [Fact]
    public async Task PostImportacao_WhenBodyThrowsMidRead_ShouldReturn500CountOneFailureAndKeepTimestamp()
    {
        factory.UseCsvSource(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ThrowingContent(Header + "\n" + ValidRow + "\n")
        });
        var before = await ScrapeAfterGaugeWindowAsync();

        var response = await _authenticatedClient.PostAsync("/v1/importacao", null, CancellationToken.None);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);

        var after = await ScrapeMetricsAsync();
        RunsDelta(before, after, "failure").Should().Be(1);
        RunsDelta(before, after, "success").Should().Be(0);
        GaugeOrNull(after).Should().Be(GaugeOrNull(before));
    }

    [Fact]
    public async Task Job_WhenSourceReturnsValidCsv_ShouldSucceedCountOneSuccessAndAdvanceTimestamp()
    {
        factory.UseCsvSource(_ => CsvResponse(Header + "\n" + ValidRow + "\n"));
        var before = await ScrapeAfterGaugeWindowAsync();

        var (result, thrown) = await RunJobAsync();

        thrown.Should().BeNull();
        result!.IsSuccess.Should().BeTrue();
        result.Value.PrecosInseridos.Should().Be(1);

        var after = await ScrapeMetricsAsync();
        RunsDelta(before, after, "success").Should().Be(1);
        RunsDelta(before, after, "failure").Should().Be(0);
        GaugeOrNull(after).Should().NotBeNull();
        GaugeOrNull(after)!.Value.Should().BeGreaterThan(GaugeOrNull(before) ?? 0);
    }

    [Fact]
    public async Task PostImportacao_WhenSourceReturnsValidCsv_ShouldReturn200CountOneSuccessAndAdvanceTimestamp()
    {
        factory.UseCsvSource(_ => CsvResponse(Header + "\n" + ValidRow + "\n"));
        var before = await ScrapeAfterGaugeWindowAsync();

        var response = await _authenticatedClient.PostAsync("/v1/importacao", null, CancellationToken.None);

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var after = await ScrapeMetricsAsync();
        RunsDelta(before, after, "success").Should().Be(1);
        RunsDelta(before, after, "failure").Should().Be(0);
        GaugeOrNull(after)!.Value.Should().BeGreaterThan(GaugeOrNull(before) ?? 0);
    }

    private async Task<string> ScrapeAfterGaugeWindowAsync()
    {
        var before = await ScrapeMetricsAsync();
        await Task.Delay(TimeSpan.FromMilliseconds(1100));
        return before;
    }

    private async Task<(Result<ImportResult>? Result, Exception? Thrown)> RunJobAsync()
    {
        using var scope = factory.Services.CreateScope();
        var real = scope.ServiceProvider.GetRequiredService<ISender>();

        Result<ImportResult>? captured = null;
        var sender = Substitute.For<ISender>();
        sender.Send(Arg.Any<ImportCsvCommand>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                captured = await real.Send(call.Arg<ImportCsvCommand>(), call.Arg<CancellationToken>());
                return captured;
            });

        var context = Substitute.For<IJobExecutionContext>();
        context.CancellationToken.Returns(CancellationToken.None);

        var job = new CsvImportJob(sender, NullLogger<CsvImportJob>.Instance);

        try
        {
            await job.Execute(context);
            return (captured, null);
        }
        catch (Exception ex)
        {
            return (captured, ex);
        }
    }

    private static HttpResponseMessage CsvResponse(string csv) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(csv, Encoding.UTF8, "text/csv")
    };

    private async Task<string> ScrapeMetricsAsync()
    {
        var response = await _client.GetAsync("/metrics", CancellationToken.None);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadAsStringAsync(CancellationToken.None);
    }

    private static double RunsDelta(string before, string after, string outcome) =>
        RunsValue(after, outcome) - RunsValue(before, outcome);

    private static double RunsValue(string body, string outcome)
    {
        var line = $"import_runs_total{{outcome=\"{outcome}\"}} ";
        var match = Regex.Match(body, $@"(?m)^{Regex.Escape(line)}([0-9.eE+\-]+)$");

        match.Success.Should().BeTrue($"a série {line.Trim()} precisa existir no /metrics");

        return double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    private static double? GaugeOrNull(string body)
    {
        var match = Regex.Match(body, $@"(?m)^{GaugeName} ([0-9.eE+\-]+)$");
        return match.Success ? double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    private sealed class ThrowingContent(string prefix) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            throw new NotSupportedException();

        protected override Task<Stream> CreateContentReadStreamAsync() =>
            Task.FromResult<Stream>(new ThrowingStream(Encoding.UTF8.GetBytes(prefix)));

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class ThrowingStream(byte[] prefix) : Stream
    {
        private int _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_position >= prefix.Length)
            {
                throw new IOException("connection reset mid-body");
            }

            var n = Math.Min(buffer.Length, prefix.Length - _position);
            prefix.AsSpan(_position, n).CopyTo(buffer);
            _position += n;
            return n;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Read(buffer.Span));

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
