using System.Net;
using TesouroDireto.API.Extensions;

namespace TesouroDireto.API.Http;

public sealed class OperationsAccessPolicy(IHostEnvironment environment)
{
    private static readonly PathString[] ProtectedPaths = ["/metrics", "/swagger"];

    private static readonly string[] ProxyHeaders =
    [
        "X-Forwarded-For",
        "X-Original-For",
        "X-Real-IP",
        "X-Forwarded-Proto",
        "X-Forwarded-Host",
        "X-Forwarded-Prefix",
        "Forwarded",
    ];

    private static readonly IPNetwork[] PrivateNetworks =
    [
        IPNetwork.Parse("10.0.0.0/8"),
        IPNetwork.Parse("172.16.0.0/12"),
        IPNetwork.Parse("192.168.0.0/16"),
        IPNetwork.Parse("fc00::/7"),
    ];

    public static bool Protects(PathString path) =>
        ProtectedPaths.Any(protectedPath => path.StartsWithSegments(protectedPath, StringComparison.OrdinalIgnoreCase));

    public bool AllowsWithoutKey(HttpContext context) =>
        ApiKeyGuard.IsLocalEnvironment(environment.EnvironmentName) ||
        (!CameThroughProxy(context.Request) && IsInternalAddress(context.Connection.RemoteIpAddress));

    private static bool CameThroughProxy(HttpRequest request) =>
        ProxyHeaders.Any(request.Headers.ContainsKey);

    private static bool IsInternalAddress(IPAddress? address)
    {
        if (address is null)
        {
            return false;
        }

        var normalized = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

        return IPAddress.IsLoopback(normalized) || PrivateNetworks.Any(network => network.Contains(normalized));
    }
}
