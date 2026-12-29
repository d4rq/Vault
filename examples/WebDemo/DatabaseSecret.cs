namespace WebDemo;

/// <summary>
/// Секрет подключения к PostgreSQL. Хранится в Vault как JSON и читается приложением через AppRole.
/// Пароль никогда не возвращается в браузер.
/// </summary>
public sealed record DatabaseSecret(string Host, int Port, string Database, string Username, string Password, string? SslMode = "Disable");

/// <summary>Правила допустимых значений секрета подключения к БД.</summary>
public static class DatabaseSecretRules
{
    private static readonly string[] SslModes = ["Disable", "Allow", "Prefer", "Require", "VerifyCA", "VerifyFull"];

    public static string EffectiveSslMode(DatabaseSecret data) =>
        string.IsNullOrWhiteSpace(data.SslMode) ? "Disable" : data.SslMode!;

    public static DatabaseSecret Normalize(DatabaseSecret data) =>
        data with { Host = data.Host?.Trim() ?? "", Database = data.Database?.Trim() ?? "", Username = data.Username?.Trim() ?? "", SslMode = EffectiveSslMode(data).Trim() };

    public static string? Validate(DatabaseSecret data)
    {
        if (string.IsNullOrWhiteSpace(data.Host)) return "Поле host обязательно.";
        if (data.Port is < 1 or > 65535) return "Поле port должно быть числом от 1 до 65535.";
        if (string.IsNullOrWhiteSpace(data.Database)) return "Поле database обязательно.";
        if (string.IsNullOrWhiteSpace(data.Username)) return "Поле username обязательно.";
        if (string.IsNullOrEmpty(data.Password)) return "Поле password обязательно.";
        if (!SslModes.Any(mode => string.Equals(mode, EffectiveSslMode(data), StringComparison.OrdinalIgnoreCase)))
            return "Поле sslMode должно быть одним из: " + string.Join(", ", SslModes) + ".";
        return null;
    }
}
