using TesouroDireto.Domain.Common;

namespace TesouroDireto.Application.Feriados;

public interface IFeriadoImportService
{
    Task<Result<IReadOnlyCollection<FeriadoRecord>>> GetFeriadosAsync(CancellationToken cancellationToken);
}
