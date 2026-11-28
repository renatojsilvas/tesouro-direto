using System.Globalization;
using System.Text;
using ExcelDataReader;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using TesouroDireto.Application.Feriados;
using TesouroDireto.Domain.Common;
using TesouroDireto.Domain.Feriados;

namespace TesouroDireto.Infrastructure.Feriados;

public sealed class FeriadoImportService(
    HttpClient httpClient,
    IConfiguration configuration,
    ILogger<FeriadoImportService> logger,
    TimeProvider? timeProvider = null) : IFeriadoImportService
{
    private static readonly TimeSpan DefaultBodyReadTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxBodyReadTimeout = TimeSpan.FromSeconds(60);

    public async Task<Result<IReadOnlyCollection<FeriadoRecord>>> GetFeriadosAsync(
        CancellationToken cancellationToken)
    {
        var url = configuration["FeriadoImport:Url"];
        if (string.IsNullOrWhiteSpace(url))
        {
            logger.LogError("FeriadoImport:Url is not configured");
            return FeriadoErrors.ImportUrlInvalida;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            logger.LogError("FeriadoImport:Url must be an absolute HTTPS URL");
            return FeriadoErrors.ImportUrlInvalida;
        }

        var download = await DownloadAsync(uri, cancellationToken);
        if (download.IsFailure)
        {
            return download.Error;
        }

        return Parse(download.Value, uri);
    }

    private async Task<Result<byte[]>> DownloadAsync(Uri uri, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await httpClient.GetAsync(
                uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                logger.LogError("Feriados XLS download returned {StatusCode} from {Url}", response.StatusCode, uri);
                return FeriadoErrors.ImportStatusInesperado;
            }

            using var bodyTimeout = new CancellationTokenSource(GetBodyReadTimeout(), timeProvider ?? TimeProvider.System);
            using var bodyDeadline = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken, bodyTimeout.Token);

            return await response.Content.ReadAsByteArrayAsync(bodyDeadline.Token);
        }
        catch (Exception ex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            logger.LogError(ex, "Failed to download feriados XLS from {Url}", uri);
            return FeriadoErrors.ImportDownloadFalhou;
        }
    }

    private TimeSpan GetBodyReadTimeout()
    {
        var configured = configuration["Resilience:FeriadoImport:BodyReadTimeout"];
        if (configured is null)
        {
            return DefaultBodyReadTimeout;
        }

        if (TimeSpan.TryParse(configured, CultureInfo.InvariantCulture, out var timeout)
            && timeout > TimeSpan.Zero
            && timeout <= MaxBodyReadTimeout)
        {
            return timeout;
        }

        logger.LogWarning(
            "Resilience:FeriadoImport:BodyReadTimeout is invalid ({ConfiguredValue}); using {DefaultTimeout}",
            configured, DefaultBodyReadTimeout);
        return DefaultBodyReadTimeout;
    }

    private Result<IReadOnlyCollection<FeriadoRecord>> Parse(byte[] content, Uri uri)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        try
        {
            return Result<IReadOnlyCollection<FeriadoRecord>>.Success(ReadRecords(content));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to read feriados XLS from {Url}", uri);
            return FeriadoErrors.ImportPlanilhaIlegivel;
        }
    }

    private static List<FeriadoRecord> ReadRecords(byte[] content)
    {
        using var memoryStream = new MemoryStream(content);
        using var reader = ExcelReaderFactory.CreateBinaryReader(memoryStream);

        var records = new List<FeriadoRecord>();
        var isFirstRow = true;

        while (reader.Read())
        {
            if (isFirstRow)
            {
                isFirstRow = false;
                continue;
            }

            if (reader.GetFieldType(0) != typeof(DateTime))
            {
                continue;
            }

            var data = DateOnly.FromDateTime(reader.GetDateTime(0));
            var descricao = reader.GetString(2)?.Trim();

            if (string.IsNullOrWhiteSpace(descricao))
            {
                continue;
            }

            records.Add(new FeriadoRecord(data, descricao));
        }

        return records;
    }
}
