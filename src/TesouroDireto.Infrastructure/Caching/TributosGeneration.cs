namespace TesouroDireto.Infrastructure.Caching;

public sealed class TributosGeneration
{
    private readonly CancellationTokenSource _cts = new();

    public TributosGeneration()
    {
        ExpirationToken = _cts.Token;
    }

    public string Id { get; } = Guid.NewGuid().ToString("N");

    public CancellationToken ExpirationToken { get; }

    internal void Expire()
    {
        _cts.Cancel();
        _cts.Dispose();
    }
}
