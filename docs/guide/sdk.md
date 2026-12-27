# SDK

`Vault.Sdk` — библиотека для .NET 10, через которую CLI и ваши приложения работают с HTTP API Vault. Она повторяет контракт API один к одному: типизированные модели, единый `VaultClient`, ошибки в виде `VaultException`.

[Обзор и концепции](README.md) · [Веб-консоль](web.md) · [HTTP API](api.md) · [CLI](cli.md) · [Краткий справочник SDK](../sdk.md)

## Подключение

Соберите локальный NuGet-пакет из корня репозитория и добавьте его в проект:

```sh
dotnet pack src/Vault.Api/src/Vault.Sdk -c Release
dotnet add package Vault.Sdk --source /path/to/vault/src/Vault.Api/src/Vault.Sdk/bin/Release
```

Либо просто добавьте ссылку на проект:

```sh
dotnet add reference /path/to/vault/src/Vault.Api/src/Vault.Sdk/Vault.Sdk.csproj
```

## Клиент

```csharp
using Vault.Sdk;

using var vault = new VaultClient("http://localhost:5010");            // без /v1
using var withToken = new VaultClient("http://localhost:5010", token);  // токен сразу
```

- Адрес указывается без `/v1`; клиент сам добавляет его к путям.
- Конструктор со строкой создаёт собственный `HttpClient` без cookies и автоматических перенаправлений. Для удалённых подключений используйте HTTPS.
- Можно передать внешний `HttpClient` с `BaseAddress` — тогда его жизненным циклом управляете вы. Транспорт должен быть выделенным: без cookies, перенаправлений, автоматических повторов и заголовков авторизации по умолчанию.
- `vault.SetToken(token)` задаёт bearer, `vault.ClearToken()` стирает его из памяти клиента. Вход через Userpass или AppRole, а также ротация, восстановление и bootstrap возвращают новый токен: успешный вход применяет его сам, а токены из явных операций (`RotateTokenAsync`, `BootstrapAdministratorAsync`, `RecoverAdministratorAsync`) нужно передать в `SetToken` самостоятельно.
- Выделяйте отдельный экземпляр `VaultClient` на каждую учётную запись.
- Все асинхронные методы принимают `CancellationToken`.

Клиент ничего не повторяет сам. Если связь оборвалась после отправки запроса, результат операции неизвестен — правило то же, что и для [HTTP API](api.md#повторы-при-неизвестном-результате). Повторный вход AppRole расходует ещё одно использование `SecretID`.

## Первый запрос

Приложение входит через AppRole и читает секрет в типизированную модель:

```csharp
using Vault.Sdk;

using var vault = new VaultClient(Environment.GetEnvironmentVariable("VAULT_ADDR")!);
var session = await vault.Auth.AppRole.LoginAsync(
    Environment.GetEnvironmentVariable("VAULT_ROLE_ID")!,
    Environment.GetEnvironmentVariable("VAULT_SECRET_ID")!);

var secret = await vault.Kv.ReadAsync<DatabaseConfig>("payments/database");
var config = secret.Data;                       // десериализованный JSON секрета
Console.WriteLine($"Версия {secret.Metadata?.Version}: {config.Host}:{config.Port}");

record DatabaseConfig(string Host, int Port, string Username);
```

Для пользователя — `await vault.Auth.Userpass.LoginAsync(username, password)` (сессия 15 минут). Готовый bearer передайте в конструктор или через `SetToken`; срок сессии доступен в `session.ExpiresAt`.

## Работа с KV

Методы KV вызываются через свойство `Kv` (движок `kv`). Путь передаётся относительно движка, без начального и конечного слэша.

```csharp
using System.Net;
using Vault.Sdk;

using var vault = new VaultClient(Environment.GetEnvironmentVariable("VAULT_ADDR")!,
    Environment.GetEnvironmentVariable("VAULT_TOKEN")!);

var version1 = await vault.Kv.CreateAsync("payments/smtp", new { host = "smtp.internal", port = 587 }, cas: 0);
// version1 == 1; если история уже была — 409 secret-exists

var version2 = await vault.Kv.UpdateAsync("payments/smtp", new { host = "smtp.internal", port = 465 }, cas: version1);
// version2 == 2

try
{
    await vault.Kv.UpdateAsync("payments/smtp", new { host = "smtp.internal" }, cas: version1);
}
catch (VaultException ex) when (ex.StatusCode == HttpStatusCode.Conflict &&
    ex.ProblemType == "urn:vault-api:problem:cas-mismatch")
{
    // Кто-то уже записал новую версию: прочитайте актуальную и повторите.
}
```

| Метод | Назначение |
| --- | --- |
| `ReadAsync<T>(path, version?)` | Значение версии (по умолчанию последней) в типизированном виде; `ReadAsync(path)` возвращает `Secret<JsonElement>` |
| `CreateAsync<T>(path, data, cas?)` | Создать первую версию (`POST`), возвращает номер версии |
| `UpdateAsync<T>(path, data, cas?)` | Добавить версию (`PUT`), возвращает номер версии |
| `DeleteAsync(path, version?)` | Мягко удалить версию (без номера — последнюю) |
| `HistoryAsync(path, limit?, before?)` | Страница истории без значений: `Versions` и `NextBefore` |
| `UndeleteAsync(path, version)` | Восстановить удалённую версию |
| `DestroyAsync(path, version)` | Уничтожить версию (только администратор) |
| `ListAsync(directory?)` | Имена непосредственных детей каталога (`GET ?list=true`) |
| `BrowseAsync(directory?)` | Фильтрованное дерево по правам субъекта (`GET ?browse=true`) |
| `AtMount("custom")` | Клиент KV для другого движка: те же методы, другой mount |

Номер версии возвращается как `long?` (движок без версий может вернуть `null`). Для других движков используйте `vault.AtMount("custom")`. Для точных чисел внутри данных используйте `JsonElement` и его `GetRawText()`: `System.Text.Json` не округляет числа, но типизированные `double` в вашей модели могут.

Пагинация истории:

```csharp
var page = await vault.Kv.HistoryAsync("payments/database", limit: 50);
while (page.NextBefore is { } cursor)
{
    // следующая страница: тот же limit, курсор before
    page = await vault.Kv.HistoryAsync("payments/database", limit: 50, before: cursor);
}
```

## Доступ и AppRole

```csharp
// пользователи
var created = await vault.Users.CreateAsync("alice");   // created.Token показывается один раз
var users = await vault.Users.ListAsync();
var user = await vault.Users.GetAsync("alice");           // Enabled, Roles, Grants, Metadata…
await vault.Users.UpdateAsync("alice", enabled: false, metadata: new Dictionary<string, string> { ["team"] = "payments" });
await vault.Users.RotateTokenAsync("alice");              // новый токен, старый сразу отозван
await vault.Users.RevokeTokenAsync("alice");
await vault.Users.DeleteAsync("alice");

// роли и политики
await vault.Roles.CreateAsync("payments-dev");
await vault.Roles.UpdateAsync("payments-dev", "Разработчики платёжного сервиса");
await vault.Roles.BindPolicyAsync("payments-dev", "payments-kv");
await vault.Roles.BindSubjectAsync("payments-dev", new Subject("user", "alice"));
await vault.Roles.BindSubjectAsync("payments-dev", new Subject("approle", "billing-service"));

await vault.Policies.WriteAsync("payments-kv",
    [new PolicyRule("kv/payments/*", ["list", "create", "read", "update", "delete"])]);
var policy = await vault.Policies.GetAsync("payments-kv");

// AppRole
var appRole = await vault.Auth.AppRole.CreateAsync("billing-service", tokenTtlSeconds: 900);
var details = await vault.Auth.AppRole.GetAsync("billing-service");   // RoleId, SecretIds (Accessor, RemainingUses)
var issued = await vault.Auth.AppRole.IssueSecretIdAsync("billing-service", ttlSeconds: 3600, maxUses: 2);
// issued.SecretId показывается один раз; issued.Accessor — для отзыва
await vault.Auth.AppRole.RevokeSecretIdAsync("billing-service", issued.Accessor);
await vault.Auth.AppRole.SetEnabledAsync("billing-service", false);   // закрыть вход и отозвать сессии

// Userpass
await vault.Auth.Userpass.SetPasswordAsync("alice", password);
await vault.Auth.Userpass.DeletePasswordAsync("alice");
var session = await vault.Auth.Userpass.LoginAsync("alice", password);
```

Управление доступом требует токена администратора. Обычному субъекту доступен `vault.System.GetCapabilitiesAsync(path)` — его собственные права на путь.

## Системные операции

```csharp
var status = await vault.System.GetSealStatusAsync();  // Initialized, Sealed, Shares, Threshold, Progress
var init = await vault.System.InitializeAsync(bootstrapToken, shares: 5, threshold: 3);  // init.UnsealShares
foreach (var share in sharesToSubmit)
    status = await vault.System.UnsealAsync(share);      // Sealed == false после кворума

var admin = await vault.System.BootstrapAdministratorAsync(adminBootstrapToken); // admin.Name, admin.Token
vault.SetToken(admin.Token);

await vault.System.SealAsync();                          // запечатать (нужен администратор)
var recovered = await vault.System.RecoverAdministratorAsync([share1, share2, share3]); // новый токен admin

var rights = await vault.System.GetCapabilitiesAsync("kv/payments/database", directory: false);
var ready = await vault.System.GetReadinessAsync();      // ready.Ready; 503 с {"ready":false} не исключение
var live = await vault.System.GetLivenessAsync();
```

`GetReadinessAsync` при штатном ответе `503 {"ready":false}` возвращает объект `Readiness`, а не бросает исключение. Для доставки долей получателям предусмотрены `InitializeWithDeliveryAsync`, `GetSharePackageAsync` и `AcknowledgeShareAsync` (подробности — в [руководстве оператора](../../src/Vault.Api/README.md#инициализация-с-возобновляемой-доставкой)).

## Аудит

```csharp
var query = new AuditQuery(Limit: 50, Subject: "user/alice", Method: "GET");
var page = await vault.Audit.SearchAsync(query);
foreach (var e in page.Events)
    Console.WriteLine($"{e.Time:O} {e.SubjectType}/{e.SubjectName} {e.Method} {e.Path} → {e.StatusCode}");

while (page.NextBefore is { } cursor)
{
    query = query with { Before = cursor, Through = page.Through };
    page = await vault.Audit.SearchAsync(query);
}
```

`AuditQuery` — запись с полями `Limit`, `Before`, `Through`, `Subject`, `Method`, `Path`, `StatusCode`, `From`, `To`. Для пагинации сохраняйте `Through` первой страницы вместе с фильтрами. Чтение аудита доступно администратору или субъекту с политикой `sys/audit` + `read`.

## Модули

| Свойство `VaultClient` | Класс | Что делает |
| --- | --- | --- |
| `Auth.AppRole` | `AppRoleClient` | Вход, список и создание AppRole, состояние, включение/отключение, выдача и отзыв SecretID |
| `Auth.Userpass` | `UserpassClient` | Вход, установка и удаление пароля |
| `Kv` | `KvClient` | Чтение, создание, обновление, удаление, история, восстановление и уничтожение версий |
| `AtMount(name)` | `KvClient` | То же для другого движка секретов |
| `Users` | `UsersClient` | Пользователи: список, карточка, создание, блокировка, метаданные, ротация и отзыв токена |
| `Roles` | `RolesClient` | Роли: CRUD, привязка политик и субъектов |
| `Policies` | `PoliciesClient` | Политики: список, чтение, запись правил, удаление |
| `System` | `SystemClient` | Состояние, готовность, права, инициализация и доставка долей, unseal, seal, восстановление администратора |
| `Audit` | `AuditClient` | Поиск и пагинация событий журнала |

## Ошибки

При ошибках HTTP клиент выбрасывает `VaultException` (наследник `HttpRequestException`) с полями:

- `StatusCode` — HTTP-статус;
- `ProblemType` — стабильный код `type` из Problem Details, например `urn:vault-api:problem:capability-denied`;
- `Detail` — текст `detail` для человека (может отсутствовать).

```csharp
try
{
    await vault.Kv.ReadAsync("payments/database");
}
catch (VaultException ex)
{
    Console.WriteLine($"{(int)ex.StatusCode!} {ex.ProblemType}: {ex.Detail}");
}
```

Типичные проверки: `409` + `cas-mismatch` — устаревшая версия при записи, `403` + `capability-denied` — нет права, `401` + `invalid-bearer` — токен недействителен, `503` + `sealed` — хранилище запечатано.

## Проверка

Интеграционные тесты SDK (инициализация, KV, вход, ACL, аудит) лежат в `src/Vault.Api/tests/Vault.Api.Tests/SdkTests.cs`:

```sh
dotnet test src/Vault.Api/Vault.Api.slnx --filter FullyQualifiedName~Sdk
```

Готовый пример консольного приложения — [examples/Status/Program.cs](../../examples/Status/Program.cs). Краткая выжимка по SDK — в [docs/sdk.md](../sdk.md).
