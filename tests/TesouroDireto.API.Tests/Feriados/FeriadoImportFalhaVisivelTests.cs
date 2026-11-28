using System.Net;
using System.Text;
using ExcelDataReader;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using TesouroDireto.Application;
using TesouroDireto.Application.Common.Interfaces;
using TesouroDireto.Application.Feriados;
using TesouroDireto.Domain.Common;
using TesouroDireto.Domain.Feriados;
using TesouroDireto.Infrastructure.Feriados;
using TesouroDireto.Infrastructure.Observability;

namespace TesouroDireto.API.Tests.Feriados;

public sealed class FeriadoImportFalhaVisivelTests
{
    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task Send_WhenDownloadReturnsHttpError_ShouldReturnFailure(HttpStatusCode statusCode)
    {
        var result = await SendImportAsync(() => new HttpResponseMessage(statusCode));

        result.IsFailure.Should().BeTrue();
    }

    [Fact]
    public async Task Send_WhenDownloadThrowsNetworkException_ShouldReturnFailure()
    {
        var result = await SendImportAsync(() => throw new HttpRequestException("network down"));

        result.IsFailure.Should().BeTrue();
    }

    [Fact]
    public async Task Send_WhenSpreadsheetHasNoValidRow_ShouldReturnFailure()
    {
        var xls = BuildBiff2WithoutValidRows();
        CountReadableRows(xls).Should().Be(2);

        var result = await SendImportAsync(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(xls)
        });

        result.IsFailure.Should().BeTrue();
    }

    private static async Task<Result<ImportFeriadosResult>> SendImportAsync(Func<HttpResponseMessage> respond)
    {
        var writeRepository = Substitute.For<IFeriadoWriteRepository>();
        writeRepository.GetExistingDatasAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyCollection<DateOnly>>.Success(Array.Empty<DateOnly>()));
        writeRepository.AddRangeAsync(Arg.Any<IReadOnlyCollection<Feriado>>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FeriadoImport:Url"] = "https://example.com/feriados.xls"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddApplication();
        services.AddSingleton(writeRepository);
        services.AddSingleton(Substitute.For<IUnitOfWork>());
        services.AddSingleton<IBusinessMetrics, BusinessMetrics>();
        services.AddHttpClient<IFeriadoImportService, FeriadoImportService>()
            .ConfigurePrimaryHttpMessageHandler(() => new RespondingHandler(respond));

        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<ISender>()
            .Send(new ImportFeriadosCommand(), CancellationToken.None);
    }

    private static int CountReadableRows(byte[] xls)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        using var stream = new MemoryStream(xls);
        using var reader = ExcelReaderFactory.CreateBinaryReader(stream);

        var rows = 0;
        while (reader.Read())
        {
            reader.FieldCount.Should().Be(3);
            reader.GetString(2).Should().NotBeNullOrWhiteSpace();
            rows++;
        }

        return rows;
    }

    private static byte[] BuildBiff2WithoutValidRows()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        writer.Write((ushort)0x0009);
        writer.Write((ushort)4);
        writer.Write((ushort)0x0002);
        writer.Write((ushort)0x0010);

        WriteRow(writer, 0, "Data", "Dia da Semana", "Feriado");
        WriteRow(writer, 1, "Fonte: ANBIMA", "-", "-");

        writer.Write((ushort)0x000A);
        writer.Write((ushort)0);

        writer.Flush();
        return stream.ToArray();
    }

    private static void WriteRow(BinaryWriter writer, ushort row, params string[] cells)
    {
        for (ushort column = 0; column < cells.Length; column++)
        {
            var text = Encoding.ASCII.GetBytes(cells[column]);

            writer.Write((ushort)0x0004);
            writer.Write((ushort)(8 + text.Length));
            writer.Write(row);
            writer.Write(column);
            writer.Write(new byte[3]);
            writer.Write((byte)text.Length);
            writer.Write(text);
        }
    }

    private sealed class RespondingHandler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond());
    }
}
