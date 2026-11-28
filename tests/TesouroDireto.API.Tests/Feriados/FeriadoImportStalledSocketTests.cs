using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TesouroDireto.Application.Feriados;
using TesouroDireto.Domain.Common;
using TesouroDireto.Domain.Feriados;
using TesouroDireto.Infrastructure;
using TesouroDireto.Infrastructure.Feriados;
using Xunit.Abstractions;

namespace TesouroDireto.API.Tests.Feriados;

public sealed class FeriadoImportStalledSocketTests(ITestOutputHelper output)
{
    private static readonly TimeSpan TestDeadline = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ProductionClientTimeout = TimeSpan.FromMinutes(5);

    [Fact]
    public async Task CompleteResponseOverSocket_ShouldBeRead()
    {
        var xls = ReadTestXls();
        await using var server = new StallingServer("200 OK", xls, xls.Length);
        var service = CreateService(server, "00:00:05");

        var result = await WithinDeadline(service.GetFeriadosAsync(CancellationToken.None));

        result.Value.Should().HaveCount(5);
    }

    [Theory]
    [InlineData("500 Internal Server Error")]
    [InlineData("404 Not Found")]
    public async Task NonSuccessStatusWithStalledBody_ShouldReturnUnexpectedStatusWithoutWaitingForBody(string status)
    {
        await using var server = new StallingServer(status, "abc"u8.ToArray(), 1000);
        var service = CreateService(server, "00:01:00");

        var result = await WithinDeadline(service.GetFeriadosAsync(CancellationToken.None));

        result.Error.Should().Be(FeriadoErrors.ImportStatusInesperado);
    }

    [Fact]
    public async Task SuccessStatusWithStalledBody_ShouldFailAtBodyReadTimeout()
    {
        await using var server = new StallingServer("200 OK", "abc"u8.ToArray(), 1000);
        var service = CreateService(server, "00:00:00.500");

        var result = await WithinDeadline(service.GetFeriadosAsync(CancellationToken.None));

        result.Error.Should().Be(FeriadoErrors.ImportDownloadFalhou);
    }

    [Fact]
    public async Task CallerCancellationDuringStalledBody_ShouldThrowOperationCanceled()
    {
        await using var server = new StallingServer("200 OK", "abc"u8.ToArray(), 1000);
        var service = CreateService(server, "00:01:00");
        using var cancellation = new CancellationTokenSource();

        var import = service.GetFeriadosAsync(cancellation.Token);
        await server.BodyStalled.WaitAsync(TestDeadline);
        cancellation.CancelAfter(TimeSpan.FromMilliseconds(300));
        var act = () => WithinDeadline(import);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task NonSuccessStatusWithStalledBody_ThroughResiliencePipeline_ShouldRetryAndReturnUnexpectedStatus()
    {
        await using var server = new StallingServer("500 Internal Server Error", "abc"u8.ToArray(), 1000);
        var configuration = Configuration("00:01:00");
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddHttpClient<IFeriadoImportService, FeriadoImportService>(
                client => client.Timeout = ProductionClientTimeout)
            .ConfigurePrimaryHttpMessageHandler(() => new PlainTextLoopbackHandler(server.Port))
            .AddBatchImportResilienceHandler(configuration, "feriado-import-socket-test", "Resilience:FeriadoImport");
        await using var provider = services.BuildServiceProvider();

        var result = await WithinDeadline(
            provider.GetRequiredService<IFeriadoImportService>().GetFeriadosAsync(CancellationToken.None));

        result.Error.Should().Be(FeriadoErrors.ImportStatusInesperado);
        server.Requests.Should().Be(4);
    }

    private async Task<Result<IReadOnlyCollection<FeriadoRecord>>> WithinDeadline(
        Task<Result<IReadOnlyCollection<FeriadoRecord>>> import)
    {
        var stopwatch = Stopwatch.StartNew();
        var finished = await Task.WhenAny(import, Task.Delay(TestDeadline));
        output.WriteLine($"finished={finished == import} after {stopwatch.Elapsed.TotalSeconds:F2}s");
        finished.Should().BeSameAs(import, "the download must not hang on a stalled body");

        return await import;
    }

    private static IConfiguration Configuration(string bodyReadTimeout) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FeriadoImport:Url"] = "https://localhost/feriados.xls",
                ["Resilience:FeriadoImport:Retry:BaseDelay"] = "00:00:00.010",
                ["Resilience:FeriadoImport:BodyReadTimeout"] = bodyReadTimeout
            })
            .Build();

    private static FeriadoImportService CreateService(StallingServer server, string bodyReadTimeout) =>
        new(
            new HttpClient(new PlainTextLoopbackHandler(server.Port)) { Timeout = ProductionClientTimeout },
            Configuration(bodyReadTimeout),
            NullLogger<FeriadoImportService>.Instance);

    private static byte[] ReadTestXls()
    {
        using var stream = typeof(FeriadoImportStalledSocketTests).Assembly
            .GetManifestResourceStream("TesouroDireto.API.Tests.Feriados.feriados_test.xls")!;
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private sealed class PlainTextLoopbackHandler(int port) : DelegatingHandler(new SocketsHttpHandler())
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.RequestUri = new Uri($"http://{IPAddress.Loopback}:{port}/feriados.xls");
            return base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class StallingServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _shutdown = new();
        private readonly TaskCompletionSource _bodyStalled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<TcpClient> _connections = [];
        private readonly Task _loop;
        private int _requests;

        public StallingServer(string status, byte[] sentBody, int declaredLength)
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _loop = AcceptAsync(status, sentBody, declaredLength);
        }

        public int Port { get; }

        public int Requests => Volatile.Read(ref _requests);

        public Task BodyStalled => _bodyStalled.Task;

        private async Task AcceptAsync(string status, byte[] sentBody, int declaredLength)
        {
            try
            {
                while (!_shutdown.IsCancellationRequested)
                {
                    var connection = await _listener.AcceptTcpClientAsync(_shutdown.Token);
                    _connections.Add(connection);
                    var stream = connection.GetStream();
                    await ReadRequestHeadersAsync(stream);
                    Interlocked.Increment(ref _requests);

                    var headers = $"HTTP/1.1 {status}\r\nContent-Length: {declaredLength}\r\nConnection: close\r\n\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), _shutdown.Token);
                    await stream.WriteAsync(sentBody, _shutdown.Token);
                    await stream.FlushAsync(_shutdown.Token);
                    _bodyStalled.TrySetResult();
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        private async Task ReadRequestHeadersAsync(NetworkStream stream)
        {
            var received = new StringBuilder();
            var buffer = new byte[1024];
            while (!received.ToString().Contains("\r\n\r\n"))
            {
                var read = await stream.ReadAsync(buffer, _shutdown.Token);
                if (read == 0)
                {
                    return;
                }

                received.Append(Encoding.ASCII.GetString(buffer, 0, read));
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _shutdown.CancelAsync();
            await _loop;
            foreach (var connection in _connections)
            {
                connection.Dispose();
            }

            _listener.Stop();
            _shutdown.Dispose();
        }
    }
}
