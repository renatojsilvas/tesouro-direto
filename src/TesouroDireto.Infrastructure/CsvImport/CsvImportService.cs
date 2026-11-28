using System.Runtime.CompilerServices;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using TesouroDireto.Application.Importacao;
using TesouroDireto.Domain.Common;

namespace TesouroDireto.Infrastructure.CsvImport;

public sealed class CsvImportService(
    HttpClient httpClient,
    IConfiguration configuration,
    ILogger<CsvImportService> logger) : ICsvImportService
{
    public async Task<Result<IAsyncEnumerable<CsvRecordLine>>> OpenAsync(CancellationToken cancellationToken)
    {
        var url = configuration["CsvImport:Url"];
        if (string.IsNullOrWhiteSpace(url))
        {
            return ImportacaoErrors.UrlInvalida("CsvImport:Url is not configured.");
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            return ImportacaoErrors.UrlInvalida("CsvImport:Url must be an absolute HTTPS URL.");
        }

        HttpResponseMessage response;
        try
        {
            response = await httpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to download CSV from {Url}", uri);
            return ImportacaoErrors.DownloadFalhou("Failed to download CSV from source.");
        }

        if (!response.IsSuccessStatusCode)
        {
            var status = (int)response.StatusCode;
            logger.LogError("CSV download returned {StatusCode} from {Url}", response.StatusCode, uri);
            response.Dispose();
            return ImportacaoErrors.DownloadFalhou($"CSV source returned HTTP {status}.");
        }

        return Result<IAsyncEnumerable<CsvRecordLine>>.Success(new ResponseLines(response));
    }

    private sealed class ResponseLines(HttpResponseMessage response) : IAsyncEnumerable<CsvRecordLine>
    {
        public IAsyncEnumerator<CsvRecordLine> GetAsyncEnumerator(CancellationToken cancellationToken = default) =>
            new OwningEnumerator(response, ReadLinesAsync(response, cancellationToken).GetAsyncEnumerator(cancellationToken));

        private static async IAsyncEnumerable<CsvRecordLine> ReadLinesAsync(
            HttpResponseMessage response,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var reader = new StreamReader(stream);

            var isFirstLine = true;
            var physicalLineNumber = 0;

            while (await reader.ReadLineAsync(cancellationToken) is { } line)
            {
                physicalLineNumber++;

                if (isFirstLine)
                {
                    isFirstLine = false;
                    continue;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                yield return new CsvRecordLine(physicalLineNumber, CsvParserHelper.ParseLine(line));
            }
        }
    }

    private sealed class OwningEnumerator(HttpResponseMessage response, IAsyncEnumerator<CsvRecordLine> inner)
        : IAsyncEnumerator<CsvRecordLine>
    {
        public CsvRecordLine Current => inner.Current;

        public ValueTask<bool> MoveNextAsync() => inner.MoveNextAsync();

        public async ValueTask DisposeAsync()
        {
            try
            {
                await inner.DisposeAsync();
            }
            finally
            {
                response.Dispose();
            }
        }
    }
}
