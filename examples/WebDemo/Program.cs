using Vault.Sdk;
using WebDemo;

var builder = WebApplication.CreateBuilder(args);
// По умолчанию демо слушает http://localhost:5080. Адрес можно переопределить
// переменной ASPNETCORE_URLS или аргументом --urls — тогда значение по умолчанию не применяется.
if (Environment.GetEnvironmentVariable("ASPNETCORE_URLS") is null && builder.Configuration["urls"] is null)
    builder.WebHost.UseUrls("http://localhost:5080");
builder.Services.AddSingleton(DemoOptions.FromEnvironment());
builder.Services.AddSingleton<VaultGateway>();
builder.Services.AddSingleton<DocumentStore>();

var app = builder.Build();
var gateway = app.Services.GetRequiredService<VaultGateway>();

// Консоль, CLI и curl обращаются к странице и JSON-маршрутам одного процесса.
app.UseDefaultFiles();
app.UseStaticFiles();

app.Logger.LogInformation("Vault SDK Demo: Vault {Address}, секрет {Path}, вход {Mode} ({Subject})",
    app.Services.GetRequiredService<DemoOptions>().Address, gateway.SecretPathWithMount, gateway.AuthMode, gateway.Subject);
if (gateway.AuthMode == "none")
    app.Logger.LogWarning("Не заданы ни VAULT_ROLE_ID/VAULT_SECRET_ID, ни VAULT_TOKEN: страница откроется, но запросы к секрету и базе будут отклонены.");

// Состояние Vault: System.GetSealStatusAsync + GetReadinessAsync + GetLivenessAsync.
app.MapGet("/api/status", (VaultGateway vault, CancellationToken ct) => Handle(async () =>
{
    // Входим до чтения статуса, чтобы в шапке страницы сразу был виден срок сессии AppRole.
    // Ошибку входа (неверный SecretID, запечатанное хранилище) покажет карточка секрета.
    try { await vault.EnsureSessionAsync(ct); } catch (VaultException) { }
    var status = await vault.GetStatusAsync(ct);
    return (object)new
    {
        vault = new
        {
            initialized = status.Seal.Initialized,
            @sealed = status.Seal.Sealed,
            shares = status.Seal.Shares,
            threshold = status.Seal.Threshold,
            progress = status.Seal.Progress,
            ready = status.Readiness.Ready,
            live = status.Live.Live,
        },
        auth = new { mode = vault.AuthMode, subject = vault.Subject, expiresAt = vault.SessionExpiresAt },
        secretPath = vault.SecretPathWithMount,
    };
}));

// Чтение секрета: Kv.ReadAsync<DatabaseSecret>. Пароль не покидает сервер.
app.MapGet("/api/secret", (VaultGateway vault, CancellationToken ct) => Handle(async () =>
{
    var secret = await vault.ReadSecretAsync(ct);
    return (object)new
    {
        path = secret.Path,
        version = secret.Version,
        createdAt = secret.CreatedAt,
        data = new
        {
            host = secret.Data.Host,
            port = secret.Data.Port,
            database = secret.Data.Database,
            username = secret.Data.Username,
            sslMode = DatabaseSecretRules.EffectiveSslMode(secret.Data),
            passwordSet = !string.IsNullOrEmpty(secret.Data.Password),
        },
    };
}));

// Новая версия секрета с CAS: Kv.CreateAsync при cas = 0, иначе Kv.UpdateAsync.
// Пустой пароль означает «оставить текущий» — его подставит сервер из последней версии секрета.
app.MapPost("/api/secret", (WriteSecretRequest request, VaultGateway vault, CancellationToken ct) => Handle(async () =>
{
    if (request.Data is null) throw new DemoValidationException("Тело запроса должно содержать объект data.");
    if (request.Cas is < 0) throw new DemoValidationException("CAS должен быть неотрицательным целым числом.");

    var data = DatabaseSecretRules.Normalize(request.Data);
    if (string.IsNullOrEmpty(data.Password))
    {
        if (request.Cas == 0)
            throw new DemoValidationException("Поле password обязательно при создании секрета.");
        var current = await vault.ReadSecretAsync(ct);
        data = data with { Password = current.Data.Password };
    }
    if (DatabaseSecretRules.Validate(data) is { } error) throw new DemoValidationException(error);

    var version = await vault.WriteSecretAsync(data, request.Cas, ct);
    return (object)new { version };
}));

// История версий: Kv.HistoryAsync с постраничным курсором NextBefore.
app.MapGet("/api/history", (int? limit, string? before, VaultGateway vault, CancellationToken ct) => Handle(async () =>
{
    var page = await vault.GetHistoryAsync(Math.Clamp(limit ?? 5, 1, 50), string.IsNullOrWhiteSpace(before) ? null : before, ct);
    return (object)new { versions = page.Versions, nextBefore = page.NextBefore };
}));

// Права приложения: System.GetCapabilitiesAsync.
app.MapGet("/api/capabilities", (VaultGateway vault, CancellationToken ct) => Handle(async () =>
{
    var rights = await vault.GetCapabilitiesAsync(ct);
    return (object)new
    {
        administrator = rights.Administrator,
        auditRead = rights.AuditRead,
        capabilities = rights.Capabilities,
        createBelow = rights.CreateBelow,
    };
}));

// Поиск по журналу аудита: Audit.SearchAsync с фильтром по субъекту.
app.MapGet("/api/audit", (int? limit, VaultGateway vault, CancellationToken ct) => Handle(async () =>
{
    var page = await vault.GetAuditAsync(Math.Clamp(limit ?? 8, 1, 50), ct);
    return (object)new { subject = vault.Subject, events = page.Events, nextBefore = page.NextBefore };
}));

// Подключение к PostgreSQL по секрету из Vault: параметры без пароля и проверка соединения.
app.MapGet("/api/database", (DocumentStore store, CancellationToken ct) => Handle(async () =>
    (object)await store.GetDatabaseStatusAsync(ct)));

// Документы в PostgreSQL: список, создание, изменение и удаление.
app.MapGet("/api/documents", (DocumentStore store, CancellationToken ct) => Handle(async () =>
{
    var documents = await store.ListAsync(ct);
    return (object)new { documents };
}));

app.MapPost("/api/documents", (DocumentRequest request, DocumentStore store, CancellationToken ct) => Handle(async () =>
{
    var (title, content) = ValidateDocument(request.Title, request.Content);
    var document = await store.CreateAsync(title, content, ct);
    return (object)new { document };
}));

app.MapPut("/api/documents/{id:long}", (long id, DocumentRequest request, DocumentStore store, CancellationToken ct) => Handle(async () =>
{
    var (title, content) = ValidateDocument(request.Title, request.Content);
    var document = await store.UpdateAsync(id, title, content, ct)
        ?? throw new DatabaseProblemException("document-not-found", 404, $"Документ {id} не найден.");
    return (object)new { document };
}));

app.MapDelete("/api/documents/{id:long}", (long id, DocumentStore store, CancellationToken ct) => Handle(async () =>
{
    if (!await store.DeleteAsync(id, ct))
        throw new DatabaseProblemException("document-not-found", 404, $"Документ {id} не найден.");
    return (object)new { deleted = true, id };
}));

app.Run();

// Единый преобразователь ошибок: VaultException и DatabaseProblemException несут HTTP-статус и стабильный problemType.
static async Task<IResult> Handle(Func<Task<object>> action)
{
    try
    {
        return Results.Json(await action());
    }
    catch (DemoValidationException error)
    {
        return Results.Json(new { status = 400, problemType = "invalid-request", detail = error.Message }, statusCode: 400);
    }
    catch (DatabaseProblemException error)
    {
        return Results.Json(new { status = error.StatusCode, problemType = error.ProblemType, detail = error.Detail }, statusCode: error.StatusCode);
    }
    catch (VaultException error)
    {
        var status = (int?)error.StatusCode ?? 500;
        return Results.Json(new { status, problemType = error.ProblemType, detail = error.Detail }, statusCode: status);
    }
    catch (HttpRequestException)
    {
        return Results.Json(new
        {
            status = 503,
            problemType = "vault-unreachable",
            detail = "Не удалось связаться с Vault. Проверьте VAULT_ADDR и что сервер запущен.",
        }, statusCode: 503);
    }
    catch (TaskCanceledException)
    {
        return Results.Json(new { status = 504, problemType = "vault-timeout", detail = "Vault не ответил вовремя." }, statusCode: 504);
    }
}

static (string Title, string Content) ValidateDocument(string? title, string? content)
{
    var trimmedTitle = (title ?? "").Trim();
    if (trimmedTitle.Length is 0 or > 200)
        throw new DemoValidationException("Поле title обязательно и не длиннее 200 символов.");
    var text = content ?? "";
    if (text.Length > 20000)
        throw new DemoValidationException("Поле content не длиннее 20000 символов.");
    return (trimmedTitle, text);
}

/// <summary>Тело POST /api/secret: новые данные секрета подключения к БД и ожидаемая версия для CAS.</summary>
public sealed record WriteSecretRequest(DatabaseSecret? Data, long? Cas);

/// <summary>Тело POST/PUT /api/documents: заголовок и содержимое документа.</summary>
public sealed record DocumentRequest(string? Title, string? Content);

/// <summary>Ошибка проверки входных данных демо (не от Vault и не от PostgreSQL).</summary>
public sealed class DemoValidationException(string message) : Exception(message);
