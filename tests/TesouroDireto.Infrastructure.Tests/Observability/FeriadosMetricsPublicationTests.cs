using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using FluentAssertions;
using Prometheus;
using TesouroDireto.Application.Common.Interfaces;
using TesouroDireto.Infrastructure.Observability;

namespace TesouroDireto.Infrastructure.Tests.Observability;

public sealed class FeriadosMetricsPublicationTests
{
    [Fact]
    public async Task CreatingBusinessMetrics_ShouldPublishBothRunOutcomesAtZeroAndNoHighestYear()
    {
        var context = new IsolatedMetricsContext();
        var metricsType = context
            .LoadFromAssemblyName(typeof(BusinessMetrics).Assembly.GetName())
            .GetType(typeof(BusinessMetrics).FullName!)!;
        var prometheus = context.LoadFromAssemblyName(typeof(Metrics).Assembly.GetName());

        prometheus.Should().NotBeSameAs(typeof(Metrics).Assembly);

        var metrics = (IBusinessMetrics)Activator.CreateInstance(metricsType)!;

        var atBoot = await ExportAsync(prometheus);

        atBoot.Should().Contain("feriados_import_runs_total{outcome=\"success\"} 0\n");
        atBoot.Should().Contain("feriados_import_runs_total{outcome=\"failure\"} 0\n");
        atBoot.Should().NotContain("\nferiados_maior_ano ");

        metrics.RecordFeriadosMaiorAno(2099);

        (await ExportAsync(prometheus)).Should().Contain("\nferiados_maior_ano 2099\n");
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

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private sealed class IsolatedMetricsContext() : AssemblyLoadContext("isolated-business-metrics")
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
