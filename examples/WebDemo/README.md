# WebDemo — веб-приложение на Vault.Sdk

Учебный пример для ВКР: небольшое веб-приложение на ASP.NET Core minimal API, которое получает настройки из Vault через [SDK `Vault.Sdk`](../../docs/sdk.md). Страница показывает все основные приёмы работы с SDK: вход через AppRole, чтение секрета в типизированную модель, запись новой версии с CAS, историю версий, права субъекта и поиск по журналу аудита.

![Страница Vault SDK Demo](images/web-demo.png)

Один процесс обслуживает страницу (`wwwroot/`) и JSON-маршруты `/api/*`. Клиентский JavaScript обращается только к своему серверу; все вызовы `VaultClient` сосредоточены в [`VaultGateway.cs`](VaultGateway.cs).

## Как запустить

Нужны .NET SDK 10, запущенный Vault и `curl`.

1. **Поднимите Vault** — через Docker Compose или из исходников, выполните первый вход и получите токен администратора `admin` (см. [README.ru.md](../../README.ru.md), раздел «Первый вход»). Для Compose адрес — `http://127.0.0.1:8080`, для запуска из исходников — `http://localhost:5010`.

2. **Подготовьте демо-стенд** — скрипт создаст политики, AppRole `web-demo`, роль, секрет `kv/demo/app` и выпустит `SecretID`:

   ```sh
   export VAULT_ADDR=http://localhost:5010
   export VAULT_TOKEN=user.…        # bearer администратора
   ./examples/WebDemo/prepare-demo.sh
   ```

   Скрипт идемпотентен: повторный запуск не ломает существующие записи, а выпускает новый `SecretID`. В конце он печатает готовые `export VAULT_ROLE_ID=…`, `export VAULT_SECRET_ID=…`, `VAULT_SUBJECT=approle/web-demo`. **`SecretID` показывается один раз** — если он потерян, просто запустите скрипт ещё раз и отзовите старый по `accessor` (команда печатается в конце).

3. **Запустите демо-приложение** из корня репозитория:

   ```sh
   export VAULT_ADDR=http://localhost:5010
   export VAULT_ROLE_ID=…
   export VAULT_SECRET_ID=…
   export VAULT_SUBJECT=approle/web-demo
   dotnet run --project examples/WebDemo
   ```

   Откройте [http://localhost:5080](http://localhost:5080).

Если Vault ещё не инициализирован или запечатан, страница всё равно откроется и покажет состояние и понятное сообщение об ошибке — приложение не падает при недоступном Vault.

### Что делает `prepare-demo.sh`

| Что создаётся | Значение по умолчанию | Зачем |
| --- | --- | --- |
| Политика `web-demo-kv` | `kv/demo/*`: `list`, `create`, `read`, `update` | Минимальные права на секрет демо; операции `delete` намеренно нет |
| Политика `web-demo-audit` | точное правило `sys/audit` + `read` | Демо читает собственный журнал аудита |
| AppRole `web-demo` и роль ACL `web-demo` | сессия 900 секунд | Вход приложения; роль связывает AppRole с политиками |
| Секрет `kv/demo/app` | версия 1 с настройками `payments-api` | Данные, которые читает и обновляет демо |
| `SecretID` | срок 86 400 секунд, 50 использований | Реквизит входа; каждое подключение расходует одно использование |

Переменные скрипта: `VAULT_ADDR`, `VAULT_TOKEN` (обязателен), `APPROLE`, `SECRET_PATH`, `ROLE_TTL`, `SECRET_ID_TTL`, `SECRET_ID_USES`.

## Что показывает страница

| Блок страницы | Метод SDK | Запрос к Vault | Что демонстрирует |
| --- | --- | --- | --- |
| Шапка: состояние Vault и сессия | `System.GetSealStatusAsync()`, `System.GetReadinessAsync()`, `System.GetLivenessAsync()`, `Auth.AppRole.LoginAsync()` | `GET /v1/sys/seal-status`, `/v1/sys/health/ready`, `/v1/sys/health/live`, `POST /v1/auth/approle/login` | Вход по AppRole; штатный `503 {"ready":false}` у готовности — не исключение; срок сессии `Session.ExpiresAt` |
| «Настройки сервиса» | `Kv.ReadAsync<AppConfig>(path)`, `Kv.UpdateAsync(path, data, cas)`, `Kv.CreateAsync(…, cas: 0)` | `GET` / `PUT` / `POST /v1/secrets/kv/demo/app` | Типизированное чтение JSON-секрета, метаданные версии, запись с CAS |
| «История версий» | `Kv.HistoryAsync(path, limit, before)` | `GET /v1/secret-versions/kv/demo/app?limit=…&before=…` | Постраничная история по курсору `NextBefore`, статусы версий |
| «Права приложения» | `System.GetCapabilitiesAsync("kv/demo/app")` | `GET /v1/sys/capabilities?path=kv/demo/app` | Что политики разрешают субъекту `approle/web-demo` |
| «Журнал аудита» | `Audit.SearchAsync(new AuditQuery(Subject: "approle/web-demo"))` | `GET /v1/sys/audit?subject=…` | Поиск по журналу; при нехватке права — понятная подсказка про `sys/audit` |

### Запись с CAS и конфликт версий

Поле «Ожидаемая версия (CAS)» заполняется номером прочитанной версии. Если нажать «Записать новую версию», уйдёт `PUT` с `cas: 1` — Vault создаст версию 2, а страница перечитает секрет, историю и аудит:

![Новая версия записана: версия 2 и сообщение о записи](images/web-demo-updated.png)

Если же версия в Vault уже изменилась (например, в поле осталось устаревшее значение), Vault ответит `409 cas-mismatch`, а страница покажет ошибку вместо перезаписи:

![Конфликт версий: 409 cas-mismatch и запись в журнале аудита](images/web-demo-conflict.png)

На скриншоте видно и вторую половину механизма: неудачный `PUT` с кодом 409 попал в журнал аудита, как и успешная запись `204`.

## Переменные окружения

| Переменная | По умолчанию | Назначение |
| --- | --- | --- |
| `VAULT_ADDR` | `http://localhost:5010` | Адрес Vault без `/v1` |
| `VAULT_ROLE_ID`, `VAULT_SECRET_ID` | — | Реквизиты AppRole; приоритетный способ входа |
| `VAULT_TOKEN` | — | Готовый bearer, если AppRole не задана (например, токен пользователя) |
| `VAULT_SECRET_PATH` | `demo/app` | Путь секрета внутри движка `kv` |
| `VAULT_SUBJECT` | `approle/web-demo` | Субъект для фильтра аудита (имя AppRole) |
| `ASPNETCORE_URLS` | `http://localhost:5080` | Адрес самого демо-приложения (`--urls` тоже работает) |

## Как устроен код

- [`VaultGateway.cs`](VaultGateway.cs) — единственное место, где вызывается `Vault.Sdk`. Каждый метод — один приём: вход через `vault.Auth.AppRole.LoginAsync`, чтение `kv.ReadAsync<AppConfig>`, запись `kv.UpdateAsync` / `kv.CreateAsync`, история `kv.HistoryAsync`, права `vault.System.GetCapabilitiesAsync`, аудит `vault.Audit.SearchAsync`. Комментарии в коде поясняют, что делает каждый вызов.
- **Сессия AppRole.** Вход выполняется лениво перед первым запросом; `VaultClient` сам применяет выданный bearer. Если сессия истекла, запрос получает `401 invalid-bearer`, обёртка `CallAsync` один раз входит заново и повторяет операцию: `401` означает, что запрос не был выполнен, поэтому повтор безопасен. Повторный вход расходует ещё одно использование `SecretID` — в скрипте их 50.
- [`Program.cs`](Program.cs) — маршруты `/api/status`, `/api/secret` (`GET`/`POST`), `/api/history`, `/api/capabilities`, `/api/audit`, проверка входных данных и единый преобразователь ошибок: `VaultException` превращается в `{ status, problemType, detail }` с тем же HTTP-статусом. Собственные ошибки демо помечаются `invalid-request`, недоступность Vault — `vault-unreachable`.
- [`wwwroot/`](wwwroot) — одна страница без сборки: `index.html`, `app.js`, `style.css`. Запросы страницы идут только к `/api/*` этого же приложения; токены и `SecretID` в браузер не передаются.
- [`prepare-demo.sh`](prepare-demo.sh) — подготовка стенда через HTTP API Vault (`curl`).

## Ограничения демо

- Страница показывает значения секрета открыто — это учебная витрина, а не рабочий интерфейс администратора.
- Приложение работает по HTTP на localhost; для удалённого доступа нужен HTTPS.
- Настройки читаются по запросу, без кэширования и фонового обновления: так видны актуальные версия и права.
- Демо не заменяет [веб-консоль Vault](../../src/Vault.Web/README.md): та управляет пользователями, ролями и политиками, а этот пример показывает интеграцию приложения через SDK.

## См. также

- [Справочник по SDK](../../docs/sdk.md)
- [HTTP-контракт (OpenAPI)](../../docs/openapi.json)
- [Руководство оператора Vault](../../src/Vault.Api/README.md)
- [Веб-консоль Vault](../../src/Vault.Web/README.md)
- [Пример на C# без веб-сервера](../Status/Program.cs)
