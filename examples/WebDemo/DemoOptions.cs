namespace WebDemo;

/// <summary>Настройки демо из переменных окружения.</summary>
public sealed record DemoOptions(string Address, string? RoleId, string? SecretId, string? Token, string SecretPath, string Subject)
{
    public static DemoOptions FromEnvironment()
    {
        static string? Env(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;

        var address = (Env("VAULT_ADDR") ?? "http://localhost:5010").TrimEnd('/');
        var path = (Env("VAULT_SECRET_PATH") ?? "demo/database").Trim('/');
        var subject = Env("VAULT_SUBJECT") ?? "approle/web-demo";
        return new(address, Env("VAULT_ROLE_ID"), Env("VAULT_SECRET_ID"), Env("VAULT_TOKEN"), path, subject);
    }

    /// <summary>Приоритетный способ входа — AppRole; готовый bearer из VAULT_TOKEN используется, если AppRole не задана.</summary>
    public bool UsesAppRole => RoleId is not null && SecretId is not null;
}
