using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace TesouroDireto.API.Extensions;

public static class ApiKeyGuard
{
    public const string DefaultKey = "CHANGE-ME-IN-PRODUCTION";

    private static readonly string[] BlockedKeys =
    {
        DefaultKey,
        "dev-local-key",
    };

    public static bool IsLocalEnvironment(string environmentName) =>
        string.Equals(environmentName, "Development", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(environmentName, "Testing", StringComparison.OrdinalIgnoreCase);

    public static void Validate(string environmentName, string? configuredKey)
    {
        if (IsLocalEnvironment(environmentName))
        {
            return;
        }

        var trimmedKey = configuredKey?.Trim();

        if (string.IsNullOrWhiteSpace(trimmedKey) ||
            BlockedKeys.Any(blocked => string.Equals(trimmedKey, blocked, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException(
                $"Configuração inválida: 'ApiKey:Key' precisa ser definida com um valor seguro em ambiente '{environmentName}'. " +
                $"O valor não pode ser vazio nem um dos placeholders proibidos ({string.Join(", ", BlockedKeys)}).");
        }
    }

    public static void Validate(IConfiguration configuration, IHostEnvironment environment)
    {
        Validate(environment.EnvironmentName, configuration["ApiKey:Key"]);
    }
}
