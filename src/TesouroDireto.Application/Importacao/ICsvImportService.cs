using TesouroDireto.Domain.Common;

namespace TesouroDireto.Application.Importacao;

public interface ICsvImportService
{
    Task<Result<IAsyncEnumerable<CsvRecordLine>>> OpenAsync(CancellationToken cancellationToken);
}
