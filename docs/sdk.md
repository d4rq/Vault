# Vault.Sdk

Клиент Vault.Api v1 для .NET 10. Укажите базовый адрес сервера без `/v1`. При передаче строки клиент владеет своим HTTP-транспортом, отключает cookies и автоматические перенаправления. Для удалённых подключений используйте HTTPS.

## Подключение

SDK поставляется как самостоятельная библиотека. Для локального NuGet-пакета выполните `dotnet pack src/Vault.Api/src/Vault.Sdk -c Release` из корня репозитория. Затем из каталога приложения укажите локальный источник.

```sh
dotnet add package Vault.Sdk --source /path/to/vault/src/Vault.Api/src/Vault.Sdk/bin/Release
```

### Подключение исходников

Из каталога приложения добавьте ссылку на проект, указав свой путь к репозиторию.

```sh
dotnet add reference /path/to/vault/src/Vault.Api/src/Vault.Sdk/Vault.Sdk.csproj
```

### Первый запрос

Для входа через AppRole передайте реквизиты приложения. После успешного входа клиент автоматически использует выданный bearer.

```csharp
using Vault.Sdk;

using var vault = new VaultClient(Environment.GetEnvironmentVariable("VAULT_ADDR")!);
var session = await vault.Auth.AppRole.LoginAsync(
    Environment.GetEnvironmentVariable("VAULT_ROLE_ID")!,
    Environment.GetEnvironmentVariable("VAULT_SECRET_ID")!);
var secret = await vault.Kv.ReadAsync<DatabaseConfig>("production/db");
var config = secret.Data;

record DatabaseConfig(string Host, int Port);
```

Для Userpass вызовите `await vault.Auth.Userpass.LoginAsync(username, password)`. Готовый bearer передайте в конструктор вторым аргументом или через `vault.SetToken(token)` без префикса Bearer. `ClearToken()` очищает локальный токен. Ротация, восстановление и bootstrap возвращают новый токен для явного вызова `SetToken`. Выделяйте отдельный экземпляр на каждую учётную запись. Успешный вход заменяет текущий токен, при отказе сохраняется прежний. Срок сессии доступен в `session.ExpiresAt`.

Можно передать внешний `HttpClient` с заданным `BaseAddress`. Его жизненным циклом управляет вызывающая сторона. Используйте выделенный транспорт без авторизационных заголовков по умолчанию, cookies, перенаправлений и автоматических повторов.

## Работа с KV

```csharp
using System.Net;
using Vault.Sdk;

using var vault = new VaultClient(Environment.GetEnvironmentVariable("VAULT_ADDR")!,
    Environment.GetEnvironmentVariable("VAULT_TOKEN")!);
const string path = "team/service";
try
{
    var version = await vault.Kv.CreateAsync(path, new { port = 5432 }, cas: 0);
    await vault.Kv.UpdateAsync(path, new { port = 5433 }, cas: version);
}
catch (VaultException ex) when (ex.StatusCode == HttpStatusCode.Conflict &&
    ex.ProblemType == "urn:vault-api:problem:cas-mismatch")
{
    // Проверьте текущую версию перед следующей записью.
    throw;
}
```

Передавайте путь внутри mount без начального и конечного слеша. Корневой список возвращает `Kv.ListAsync()`, фильтрованное дерево — `Kv.BrowseAsync()`. Для другого движка используйте `AtMount("custom")` с допустимым ASCII-именем. Метод `ReadAsync(path)` возвращает `JsonElement` в поле Data. Для произвольных чисел используйте `GetRawText()` и передавайте исходный `JsonElement` при записи. Типизированные модели используют настройки System.Text.Json для веб-приложений.

Номер версии записи возвращается как `long?`. Движок без версий может вернуть null. В истории передавайте `NextBefore` как `before` до конца выдачи. Для аудита сохраняйте `Through` первой страницы вместе с фильтрами.

```csharp
var query = new AuditQuery(Limit: 50, Subject: "approle/reader");
var page = await vault.Audit.SearchAsync(query);
while (page.NextBefore is { } cursor)
{
    query = query with { Before = cursor, Through = page.Through };
    page = await vault.Audit.SearchAsync(query);
}
```

## Модули

| Свойство | Операции |
| --- | --- |
| Auth.AppRole | Вход, список, создание и состояние AppRole, выдача и отзыв SecretID |
| Auth.Userpass | Вход, установка и удаление пароля |
| Kv | Чтение, создание, обновление, удаление, история, восстановление и уничтожение версий |
| Users, Roles, Policies | Управление пользователями, токенами, ролями, политиками и привязками |
| System | Состояние, доступность, права, инициализация, доставка долей, распечатывание, запечатывание и восстановление администратора |
| Audit | Поиск и пагинация событий |

Все операции принимают `CancellationToken`. При ошибках HTTP клиент выбрасывает `VaultException` с полями `StatusCode`, `ProblemType` и `Detail`. Для проверки готовности штатный ответ 503 с `ready: false` возвращает объект Readiness. Отмена или потеря ответа после отправки запроса оставляет результат операции неизвестным. SDK самостоятельно запросы не повторяет. Повтор входа AppRole может израсходовать ещё одно использование SecretID.

## Проверки и упаковка

Интеграционные тесты SDK находятся в `src/Vault.Api/tests/Vault.Api.Tests/SdkTests.cs`. Они используют отдельный HTTP-стенд с временной SQLite и проверяют инициализацию, KV, вход, ACL и аудит. Из корня репозитория выполните

```sh
dotnet test src/Vault.Api/Vault.Api.slnx --filter FullyQualifiedName~Sdk
dotnet pack src/Vault.Api/src/Vault.Sdk -c Release
```
