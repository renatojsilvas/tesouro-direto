using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using FluentAssertions;
using Prometheus;
using TesouroDireto.Application.Common.Interfaces;
using TesouroDireto.Infrastructure.Observability;

namespace TesouroDireto.Infrastructure.Tests.Observability;

public sealed class ImportMetricsPublicationTests
{
    [Fact]
    public async Task CreatingBusinessMetrics_ShouldNotPublishLastSuccessTimestampUntilFirstSuccess()
    {
        var (metrics, prometheus) = CreateIsolatedMetrics();

        var atBoot = await ExportAsync(prometheus);

        atBoot.Should().NotContain("\nimport_last_success_timestamp_seconds ");

        metrics.ImportSucceeded();

        (await ExportAsync(prometheus)).Should().MatchRegex(@"\nimport_last_success_timestamp_seconds [1-9][0-9.eE+]*\n");
    }

    [Fact]
    public async Task CreatingBusinessMetrics_ShouldPublishBothRunOutcomesAtZero()
    {
        var (_, prometheus) = CreateIsolatedMetrics();

        var atBoot = await ExportAsync(prometheus);

        atBoot.Should().Contain("\nimport_runs_total{outcome=\"success\"} 0\n");
        atBoot.Should().Contain("\nimport_runs_total{outcome=\"failure\"} 0\n");
    }

    private static (IBusinessMetrics Metrics, Assembly Prometheus) CreateIsolatedMetrics()
    {
        var context = new IsolatedMetricsContext();
        var metricsType = context
            .LoadFromAssemblyName(typeof(BusinessMetrics).Assembly.GetName())
            .GetType(typeof(BusinessMetrics).FullName!)!;
        var prometheus = context.LoadFromAssemblyName(typeof(Metrics).Assembly.GetName());

        prometheus.Should().NotBeSameAs(typeof(Metrics).Assembly);

        return ((IBusinessMetrics)Activator.CreateInstance(metricsType)!, prometheus);
    }

    private static async Task<string> ExportAsync(Assembly prometheus)
    {
        var registry = prometheus.GetType(typeof(Metrics).FullName!)!
            .GetProperty(nameof(Metrics.DefaultRegistry))!
            .GetValue(null)!;
        using var stream = new MemoryStream();

        var export = registry.GetType().GetMethod(
            nameof(CollectorRegistry.CollectAndExportAsTextAsync),
            [typeof(Stream), typeof(CancellationToken)])!;
        await (Task)export.Invoke(registry, [stream, CancellationToken.None])!;

        return "\n" + Encoding.UTF8.GetString(stream.ToArray());
    }

    private sealed class IsolatedMetricsContext() : AssemblyLoadContext("isolated-import-metrics")
    {
        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (assemblyName.Name != typeof(Metrics).Assembly.GetName().Name
                && assemblyName.Name != typeof(BusinessMetrics).Assembly.GetName().Name)
            {
                return null;
            }

            return LoadFromAssemblyPath(Path.Combine(AppContext.BaseDirectory, $"{assemblyName.Name}.dll"));
        }
    }
}
