using System.Text.Json;
using Vault.Sdk;

namespace Vault.Cli;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };

        bool json = args.Any(a => a is "--json" or "--format=json" or "-format=json");
        try
        {
            if (args.Length == 0 || args is ["help"] || args.Any(a => a is "--help" or "-h"))
            {
                Console.WriteLine(Arguments.Help);
                return 0;
            }

            var input = Arguments.Parse(args);
            json = input.Has("json");
            var address = Environment.GetEnvironmentVariable("VAULT_ADDR") ?? "http://localhost:5010";
            var token = Environment.GetEnvironmentVariable("VAULT_TOKEN");
            using var vault = new VaultClient(address, string.IsNullOrEmpty(token) ? null : token);
            var result = await new Commands(vault, input, stop.Token).RunAsync();
            if (input.Has("token-only"))
                Console.WriteLine(((Session)result).Token);
            else if (!json && result is IReadOnlyList<string> names)
            {
                foreach (var name in names) Console.WriteLine(name);
            }
            else
                Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web)
                {
                    WriteIndented = !json
                }));
            return 0;
        }
        catch (VaultException error)
        {
            var status = (int)error.StatusCode!;
            var code = status switch { 401 => 3, 403 => 4, 404 => 5, 409 => 6, 503 => 7, _ => 1 };
            var message = ProblemMessage(error.ProblemType);
            return Fail(code, message ?? $"Vault вернул HTTP {status}.", status,
                message is null ? null : error.ProblemType);
        }
        catch (OperationCanceledException)
        {
            return stop.IsCancellationRequested ? Fail(130, "Операция отменена.") : Fail(8, "Истекло время ожидания.");
        }
        catch (HttpRequestException)
        {
            return Fail(8, "Ошибка соединения с Vault.");
        }
        catch (JsonException)
        {
            return Fail(2, "Некорректный JSON или неожиданный формат ответа.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return Fail(1, "Ошибка чтения данных или ответа Vault.");
        }
        catch (Exception error) when (error is ArgumentException or FormatException or OverflowException)
        {
            return Fail(2, error is UsageException ? error.Message : "Проверьте параметры команды и адрес Vault.");
        }

        int Fail(int exitCode, string message, int? status = null, string? type = null)
        {
            Console.Error.WriteLine(json
                ? JsonSerializer.Serialize(new { exitCode, status, type, message })
                : $"{type ?? "Ошибка"}: {message}");
            return exitCode;
        }
    }

    // A proxy can supply arbitrary Problem Details, including parts of the request.
    private const string Prefix = "urn:vault-api:problem:";

    private static string? ProblemMessage(string? type) => type switch
    {
        Prefix + "administrator-exists" => "Администратор уже создан.",
        Prefix + "administrator-required" => "Требуются права администратора.",
        Prefix + "already-initialized" => "Хранилище уже инициализировано.",
        Prefix + "approle-not-found" => "AppRole не найдена.",
        Prefix + "audit-unavailable" => "Журнал аудита недоступен.",
        Prefix + "capability-denied" => "Недостаточно прав для операции.",
        Prefix + "cas-mismatch" => "Версия изменилась. Проверьте историю перед повтором записи.",
        Prefix + "internal-error" => "Внутренняя ошибка Vault.",
        Prefix + "invalid-admin-bootstrap" => "Недействительный токен создания администратора.",
        Prefix + "invalid-approle-credentials" => "Недействительные реквизиты AppRole.",
        Prefix + "invalid-bearer" => "Недействительный токен сессии.",
        Prefix + "invalid-bootstrap" => "Недействительный токен инициализации.",
        Prefix + "invalid-request" => "Проверьте параметры запроса.",
        Prefix + "invalid-seal-parameters" => "Проверьте число долей и порог.",
        Prefix + "invalid-share" => "Некорректная доля ключа.",
        Prefix + "invalid-share-set" => "Некорректный набор долей.",
        Prefix + "invalid-userpass-credentials" => "Неверное имя пользователя или пароль.",
        Prefix + "login-rate-limited" => "Превышен лимит попыток входа.",
        Prefix + "mount-not-found" => "Точка подключения не найдена.",
        Prefix + "not-initialized" => "Хранилище ещё не инициализировано.",
        Prefix + "protected-administrator" => "Операция запрещена для встроенного администратора.",
        Prefix + "request-too-large" => "Превышен допустимый размер запроса.",
        Prefix + "resource-not-found" => "Ресурс не найден.",
        Prefix + "role-exists" => "Роль уже существует.",
        Prefix + "route-not-found" => "Маршрут не найден.",
        Prefix + "sealed" => "Хранилище запечатано.",
        Prefix + "secret-exists" => "Секрет уже существует.",
        Prefix + "secret-id-not-found" => "SecretID не найден.",
        Prefix + "share-package-unavailable" => "Пакет долей недоступен.",
        Prefix + "subject-exists" => "Субъект уже существует.",
        Prefix + "unsupported-media-type" => "Неподдерживаемый тип содержимого.",
        Prefix + "version-destroyed" => "Версия уничтожена.",
        Prefix + "version-exhausted" => "Достигнут предел числа версий.",
        Prefix + "version-unavailable" => "Версия недоступна.",
        _ => null
    };
}
