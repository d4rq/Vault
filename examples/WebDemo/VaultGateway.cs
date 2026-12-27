using System.Net;
using Vault.Sdk;

namespace WebDemo;

/// <summary>Данные демо-сервиса — JSON-секрет, который демо читает и обновляет в Vault.</summary>
public sealed record AppConfig(string ServiceName, string DatabaseHost, int DatabasePort, string ApiKey);

/// <summary>Снимок секрета: типизированные данные и метаданные версии.</summary>
public sealed record SecretSnapshot(AppConfig Data, long? Version, DateTimeOffset? CreatedAt, string Path);

/// <summary>Состояние барьера Vault, полученное тремя вызовами System.*.</summary>
public sealed record VaultStatusView(SealStatus Seal, Readiness Readiness, Liveness Live);

/// <summary>Права текущего субъекта на путь секрета и системный доступ.</summary>
public sealed record CapabilitiesView(bool Administrator, bool AuditRead, IReadOnlyList<string> Capabilities, bool CreateBelow);

/// <summary>
/// Единственное место в демо-приложении, где вызывается Vault.Sdk.
/// Каждый метод — отдельный приём работы с SDK; HTTP-маршруты и интерфейс лишь передают сюда параметры.
/// </summary>
public sealed class VaultGateway : IDisposable
{
    private readonly DemoOptions options;
    private readonly VaultClient vault;
    private readonly KvClient kv;
    private readonly SemaphoreSlim loginGate = new(1, 1);
    private Session? session;

    public VaultGateway(DemoOptions options)
    {
        this.options = options;
        vault = new VaultClient(options.Address);
        kv = vault.Kv;
        // Запасной вариант: готовый bearer из VAULT_TOKEN (например, токен пользователя).
        if (!options.UsesAppRole && options.Token is not null) vault.SetToken(options.Token);
    }

    /// <summary>Режим входа для отображения в интерфейсе.</summary>
    public string AuthMode => options.UsesAppRole ? "approle" : options.Token is not null ? "token" : "none";

    /// <summary>Субъект, от имени которого демо читает аудит и работает с секретом.</summary>
    public string Subject => options.Subject;

    /// <summary>Срок текущей сессии AppRole (null до входа или в режиме токена).</summary>
    public DateTimeOffset? SessionExpiresAt => session?.ExpiresAt;

    /// <summary>Путь секрета вместе с движком — для подписей в интерфейсе.</summary>
    public string SecretPathWithMount => "kv/" + options.SecretPath;

    /// <summary>Гарантирует вход через AppRole (если он настроен); используется перед запросами и для показа срока сессии.</summary>
    public Task EnsureSessionAsync(CancellationToken cancellationToken = default) => EnsureLoginAsync(cancellationToken);

    /// <summary>
    /// Вход через AppRole. VaultClient сам применяет выданный bearer к последующим запросам.
    /// Вход выполняется лениво — перед первым запросом и после истечения сессии.
    /// </summary>
    private async Task EnsureLoginAsync(CancellationToken cancellationToken)
    {
        if (!options.UsesAppRole) return;
        if (session is not null && session.ExpiresAt - DateTimeOffset.UtcNow > TimeSpan.FromSeconds(30)) return;

        await loginGate.WaitAsync(cancellationToken);
        try
        {
            if (session is not null && session.ExpiresAt - DateTimeOffset.UtcNow > TimeSpan.FromSeconds(30)) return;
            // AppRole.LoginAsync расходует одно использование SecretID и возвращает Session(Token, ExpiresAt).
            session = await vault.Auth.AppRole.LoginAsync(options.RoleId!, options.SecretId!, cancellationToken);
        }
        finally
        {
            loginGate.Release();
        }
    }

    /// <summary>
    /// Обёртка для вызова SDK: перед операцией гарантирует сессию, а при 401 от истёкшего токена
    /// один раз входит заново и повторяет операцию. 401 значит, что запрос не был выполнен, поэтому повтор безопасен.
    /// </summary>
    private async Task<T> CallAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        await EnsureLoginAsync(cancellationToken);
        try
        {
            return await action();
        }
        catch (VaultException error) when (error.StatusCode == HttpStatusCode.Unauthorized && options.UsesAppRole)
        {
            session = null;
            await EnsureLoginAsync(cancellationToken);
            return await action();
        }
    }

    /// <summary>Состояние Vault: seal-status, готовность и живость. Все три вызова не требуют токена.</summary>
    public async Task<VaultStatusView> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        // GetReadinessAsync при штатном ответе 503 {"ready":false} возвращает объект, а не бросает исключение.
        var seal = await vault.System.GetSealStatusAsync(cancellationToken);
        var readiness = await vault.System.GetReadinessAsync(cancellationToken);
        var live = await vault.System.GetLivenessAsync(cancellationToken);
        return new(seal, readiness, live);
    }

    /// <summary>Чтение последней версии секрета в типизированную модель AppConfig.</summary>
    public Task<SecretSnapshot> ReadSecretAsync(CancellationToken cancellationToken = default) =>
        CallAsync(async () =>
        {
            // Kv.ReadAsync<T> десериализует JSON секрета в AppConfig; Metadata несёт номер версии и дату создания.
            var secret = await kv.ReadAsync<AppConfig>(options.SecretPath, cancellationToken: cancellationToken);
            return new SecretSnapshot(secret.Data, secret.Metadata?.Version, secret.Metadata?.CreatedAt, SecretPathWithMount);
        }, cancellationToken);

    /// <summary>
    /// Запись новой версии с CAS. expectedVersion == 0 — создать первую версию (POST),
    /// иначе добавить версию поверх ожидаемой (PUT). Конфликт версий Vault вернёт как 409 cas-mismatch.
    /// </summary>
    public Task<long?> WriteSecretAsync(AppConfig data, long? expectedVersion, CancellationToken cancellationToken = default) =>
        CallAsync(async () =>
        {
            return expectedVersion == 0
                ? await kv.CreateAsync(options.SecretPath, data, cas: 0, cancellationToken: cancellationToken)
                : await kv.UpdateAsync(options.SecretPath, data, cas: expectedVersion, cancellationToken: cancellationToken);
        }, cancellationToken);

    /// <summary>Страница истории версий без значений: SecretHistory(Versions, NextBefore).</summary>
    public Task<SecretHistory> GetHistoryAsync(int limit, string? before, CancellationToken cancellationToken = default) =>
        CallAsync(() => kv.HistoryAsync(options.SecretPath, limit, before, cancellationToken), cancellationToken);

    /// <summary>Права субъекта на путь секрета: операции и флаг чтения аудита.</summary>
    public Task<CapabilitiesView> GetCapabilitiesAsync(CancellationToken cancellationToken = default) =>
        CallAsync(async () =>
        {
            var rights = await vault.System.GetCapabilitiesAsync(SecretPathWithMount, cancellationToken: cancellationToken);
            return new CapabilitiesView(rights.Administrator, rights.AuditRead, rights.Capabilities, rights.CreateBelow);
        }, cancellationToken);

    /// <summary>Последние события аудита по субъекту демо-приложения.</summary>
    public Task<AuditPage> GetAuditAsync(int limit, CancellationToken cancellationToken = default) =>
        CallAsync(() => vault.Audit.SearchAsync(new AuditQuery(Limit: limit, Subject: options.Subject), cancellationToken), cancellationToken);

    public void Dispose()
    {
        vault.Dispose();
        loginGate.Dispose();
    }
}
