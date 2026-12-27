using Vault.Sdk;
using WebDemo;

var builder = WebApplication.CreateBuilder(args);
// По умолчанию демо слушает http://localhost:5080. Адрес можно переопределить
// переменной ASPNETCORE_URLS или аргументом --urls — тогда значение по умолчанию не применяется.
if (Environment.GetEnvironmentVariable("ASPNETCORE_URLS") is null && builder.Configuration["urls"] is null)
    builder.WebHost.UseUrls("http://localhost:5080");
builder.Services.AddSingleton(DemoOptions.FromEnvironment());
builder.Services.AddSingleton<VaultGateway>();

var app = builder.Build();
var gateway = app.Services.GetRequiredService<VaultGateway>();

// Консоль, CLI и curl обращаются к странице и JSON-маршрутам одного процесса.
app.UseDefaultFiles();
app.UseStaticFiles();

app.Logger.LogInformation("Vault SDK Demo: Vault {Address}, секрет {Path}, вход {Mode} ({Subject})",
    app.Services.GetRequiredService<DemoOptions>().Address, gateway.SecretPathWithMount, gateway.AuthMode, gateway.Subject);
if (gateway.AuthMode == "none")
    app.Logger.LogWarning("Не заданы ни VAULT_ROLE_ID/VAULT_SECRET_ID, ни VAULT_TOKEN: страница откроется, но запросы к секрету будут отклонены.");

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

// Чтение секрета: Kv.ReadAsync<AppConfig>.
app.MapGet("/api/secret", (VaultGateway vault, CancellationToken ct) => Handle(async () =>
{
    var secret = await vault.ReadSecretAsync(ct);
    return (object)new { path = secret.Path, version = secret.Version, createdAt = secret.CreatedAt, data = secret.Data };
}));

// Новая версия с CAS: Kv.CreateAsync при cas = 0, иначе Kv.UpdateAsync. Конфликт версий — 409 cas-mismatch.
app.MapPost("/api/secret", (WriteSecretRequest request, VaultGateway vault, CancellationToken ct) => Handle(async () =>
{
    var data = request.Data ?? throw new DemoValidationException("Тело запроса должно содержать объект data.");
    if (Validate(data) is { } error) throw new DemoValidationException(error);
    if (request.Cas is < 0) throw new DemoValidationException("CAS должен быть неотрицательным целым числом.");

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

app.Run();

// Единый преобразователь ошибок: VaultException несёт HTTP-статус, стабильный ProblemType и Detail.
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

static string? Validate(AppConfig data)
{
    if (string.IsNullOrWhiteSpace(data.ServiceName)) return "Поле serviceName обязательно.";
    if (string.IsNullOrWhiteSpace(data.DatabaseHost)) return "Поле databaseHost обязательно.";
    if (data.DatabasePort is < 1 or > 65535) return "Поле databasePort должно быть числом от 1 до 65535.";
    if (string.IsNullOrWhiteSpace(data.ApiKey)) return "Поле apiKey обязательно.";
    return null;
}

/// <summary>Тело POST /api/secret: новые данные и ожидаемая версия для CAS.</summary>
public sealed record WriteSecretRequest(AppConfig? Data, long? Cas);

/// <summary>Ошибка проверки входных данных демо (не от Vault).</summary>
public sealed class DemoValidationException(string message) : Exception(message);
