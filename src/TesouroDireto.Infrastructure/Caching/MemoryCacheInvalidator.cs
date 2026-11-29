namespace TesouroDireto.Infrastructure.Caching;

public sealed class MemoryCacheInvalidator
{
    private CancellationTokenSource _titulosCts = new();
    private CancellationTokenSource _precosCts = new();
    private CancellationTokenSource _tributosCts = new();
    private CancellationTokenSource _feriadosCts = new();
    private CancellationTokenSource _projecoesCts = new();
    private CancellationTokenSource _apiKeysCts = new();
    private TributosGeneration _tributosGeneration = new();

    public CancellationToken GetTitulosToken() => _titulosCts.Token;
    public CancellationToken GetPrecosToken() => _precosCts.Token;
    public CancellationToken GetTributosToken() => _tributosCts.Token;
    public CancellationToken GetFeriadosToken() => _feriadosCts.Token;
    public CancellationToken GetProjecoesToken() => _projecoesCts.Token;
    public CancellationToken GetApiKeysToken() => _apiKeysCts.Token;
    public TributosGeneration GetTributosGeneration() => Volatile.Read(ref _tributosGeneration);

    public void InvalidateTitulos() => Invalidate(ref _titulosCts);
    public void InvalidatePrecos() => Invalidate(ref _precosCts);
    public void InvalidateTributos()
    {
        Invalidate(ref _tributosCts);
        Interlocked.Exchange(ref _tributosGeneration, new TributosGeneration()).Expire();
    }

    public void InvalidateFeriados() => Invalidate(ref _feriadosCts);
    public void InvalidateProjecoes() => Invalidate(ref _projecoesCts);
    public void InvalidateApiKeys() => Invalidate(ref _apiKeysCts);

    private static void Invalidate(ref CancellationTokenSource cts)
    {
        var old = Interlocked.Exchange(ref cts, new CancellationTokenSource());
        old.Cancel();
        old.Dispose();
    }
}
