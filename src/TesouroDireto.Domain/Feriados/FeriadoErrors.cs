using TesouroDireto.Domain.Common;

namespace TesouroDireto.Domain.Feriados;

public static class FeriadoErrors
{
    public static readonly Error InvalidData = new("DataFeriado.Invalid", "Data feriado must not be empty.");
    public static readonly Error InvalidDescricao = new("Feriado.InvalidDescricao", "Feriado descricao must not be empty.");
    public static readonly Error NotFound = new("Feriado.NotFound", "Feriado was not found.", ErrorType.NotFound);
    public static readonly Error ImportUrlInvalida = new("Feriado.ImportUrlInvalida", "Feriados import URL must be a configured absolute HTTPS URL.");
    public static readonly Error ImportDownloadFalhou = new("Feriado.ImportDownloadFalhou", "Feriados spreadsheet download failed.");
    public static readonly Error ImportStatusInesperado = new("Feriado.ImportStatusInesperado", "Feriados spreadsheet download returned a non-success status code.");
    public static readonly Error ImportPlanilhaIlegivel = new("Feriado.ImportPlanilhaIlegivel", "Feriados spreadsheet could not be read in the expected format.");
    public static readonly Error ImportSemRegistros = new("Feriado.ImportSemRegistros", "Feriados spreadsheet has no valid holiday row.");
}
