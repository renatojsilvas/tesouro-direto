using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using TesouroDireto.Application.Feriados;
using TesouroDireto.Domain.Feriados;
using TesouroDireto.Infrastructure.Feriados;

namespace TesouroDireto.API.Tests.Feriados;

public sealed class FeriadoImportBodyTimeoutTests
{
    private static readonly TimeSpan RealDeadline = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan StillRunningProbe = TimeSpan.FromMilliseconds(100);

    [Fact]
    public Task BodyRead_WithoutConfiguredTimeout_ShouldExpireAtExactlyThirtySeconds() =>
        AssertBodyDeadlineAsync(configured: null, TimeSpan.FromSeconds(30), expectWarning: false);

    [Theory]
    [InlineData("00:00:05", 5)]
    [InlineData("00:00:45", 45)]
    [InlineData("00:01:00", 60)]
    public Task BodyRead_WithValidConfiguredTimeout_ShouldExpireAtConfiguredValue(string configured, int seconds) =>
        AssertBodyDeadlineAsync(configured, TimeSpan.FromSeconds(seconds), expectWarning: false);

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("00:00:00")]
    [InlineData("-00:00:00.001")]
    [InlineData("-00:00:01")]
    [InlineData("-1")]
    [InlineData("30")]
    [InlineData("60.00:00:00")]
    [InlineData("00:01:00.001")]
    [InlineData("00:10:00")]
    [InlineData("99999999999.00:00:00")]
    public Task BodyRead_WithInvalidConfiguredTimeout_ShouldWarnAndUseThirtySeconds(string configured) =>
        AssertBodyDeadlineAsync(configured, TimeSpan.FromSeconds(30), expectWarning: true);

    private static async Task AssertBodyDeadlineAsync(string? configured, TimeSpan expected, bool expectWarning)
    {
        var time = new FakeTimeProvider();
        var content = new StalledContent();
        var logger = Substitute.For<ILogger<FeriadoImportService>>();
        logger.IsEnabled(Arg.Any<LogLevel>()).Returns(true);
        var values = new Dictionary<string, string?> { ["FeriadoImport:Url"] = "https://example.com/feriados.xls" };
        if (configured is not null)
        {
            values["Resilience:FeriadoImport:BodyReadTimeout"] = configured;
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
        services.AddSingleton<TimeProvider>(time);
        services.AddSingleton(logger);
        services.AddHttpClient<IFeriadoImportService, FeriadoImportService>()
            .ConfigurePrimaryHttpMessageHandler(() => new ContentHandler(content));
        await using var provider = services.BuildServiceProvider();
        using var abort = new CancellationTokenSource();

        var import = provider.GetRequiredService<IFeriadoImportService>().GetFeriadosAsync(abort.Token);
        try
        {
            await Task.WhenAny(content.ReadStarted, import, Task.Delay(RealDeadline));
            content.ReadStarted.IsCompleted.Should().BeTrue("the body read must start");

            time.Advance(expected - TimeSpan.FromMilliseconds(1));
            await Task.WhenAny(import, Task.Delay(StillRunningProbe));
            import.IsCompleted.Should().BeFalse("the deadline {0} has not elapsed yet", expected);

            time.Advance(TimeSpan.FromMilliseconds(1));
            var finished = await Task.WhenAny(import, Task.Delay(RealDeadline));
            finished.Should().BeSameAs(import, "the body read must expire at {0}", expected);
            (await import).Error.Should().Be(FeriadoErrors.ImportDownloadFalhou);

            logger.ReceivedCalls()
                .Count(call => call.GetMethodInfo().Name == nameof(ILogger.Log)
                    && (LogLevel)call.GetArguments()[0]! == LogLevel.Warning
                    && call.GetArguments()[2]!.ToString()!.Contains("BodyReadTimeout"))
                .Should().Be(expectWarning ? 1 : 0);
        }
        finally
        {
            await abort.CancelAsync();
        }
    }

    private sealed class ContentHandler(HttpContent content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
    }

    private sealed class StalledContent : HttpContent
    {
        private readonly TaskCompletionSource _readStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task ReadStarted => _readStarted.Task;

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override Task SerializeToStreamAsync(
            Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            _readStarted.TrySetResult();
            return Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
