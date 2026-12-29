# WebDemo — сервис документов на Vault.Sdk и PostgreSQL

Учебный пример для ВКР: прикладное веб-приложение на ASP.NET Core minimal API, которое хранит документы в PostgreSQL. Параметры подключения к базе не зашиты в настройки приложения: `host`, `port`, `database`, `username`, `password` и `sslMode` лежат в JSON-секрете Vault `kv/demo/database`. Приложение входит в Vault по AppRole, читает секрет через [`Vault.Sdk`](../../docs/sdk.md) и только с его логином и паролем подключается к PostgreSQL.

![Страница сервиса документов](images/web-demo.png)

Один процесс обслуживает страницу (`wwwroot/`) и JSON-маршруты `/api/*`. Без работающего Vault и его секрета приложение к базе не подключится — это и есть главная демонстрация: секрет используется по назначению, а не просто показывается на экране.

## Как это устроено

1. Приложение входит в Vault через AppRole `web-demo` (`vault.Auth.AppRole.LoginAsync`) и получает сессию на 900 секунд.
2. Перед каждым обращением к базе приложение читает секрет `kv/demo/database` (`vault.Kv.ReadAsync<DatabaseSecret>`).
3. По полученным `host`, `port`, `database`, `username`, `password`, `sslMode` открывает соединение `NpgsqlConnection` к PostgreSQL.
4. Документы хранятся в таблице `documents` (`id`, `title`, `content`, `created_at`, `updated_at`); таблица создаётся автоматически при первом обращении (`CREATE TABLE IF NOT EXISTS`).
5. Если оператор записал новую версию секрета, следующий же запрос использует новые параметры — без перезапуска приложения. Если в новой версии неверный пароль, PostgreSQL вернёт ошибку, и приложение покажет `database-auth-failed`.
6. Дополнительно страница показывает историю версий секрета, права субъекта `approle/web-demo` и журнал аудита его запросов.

## Как запустить

Нужны .NET SDK 10, Docker Compose (Vault и PostgreSQL) и `curl`.

1. **Поднимите Vault и PostgreSQL** из корня репозитория:

   ```sh
   docker compose up --build -d
   docker compose exec vault cat /tmp/vault-bootstrap
   ```

   Выполните первый вход и получите токен администратора `admin` (см. [README.md](../../README.md), раздел «Первый вход»). Для запуска Vault из исходников вместо Compose адрес Vault — `http://localhost:5010`.

   Сервис `postgres` из [compose.yaml](../../compose.yaml) публикуется на `127.0.0.1:5432`, создаёт базу `webdemo` и пользователя `webdemo` с паролем `webdemo-db-password` (переопределяется переменной `WEBDEMO_DB_PASSWORD`; если меняете пароль, передайте тот же в `DB_PASSWORD` при подготовке секрета).

2. **Подготовьте демо-стенд** — скрипт создаст политики, AppRole `web-demo`, роль, секрет `kv/demo/database` с параметрами PostgreSQL и выпустит `SecretID`:

   ```sh
   export VAULT_ADDR=http://127.0.0.1:8080
   export VAULT_TOKEN=user.…        # bearer администратора
   ./examples/WebDemo/prepare-demo.sh
   ```

   Скрипт идемпотентен: повторный запуск не ломает существующие записи, а выпускает новый `SecretID`. В конце он печатает готовые `export VAULT_ROLE_ID=…`, `export VAULT_SECRET_ID=…`, `VAULT_SUBJECT=approle/web-demo`. **`SecretID` показывается один раз** — если он потерян, просто запустите скрипт ещё раз и отзовите старый по `accessor` (команда печатается в конце).

3. **Запустите приложение** из корня репозитория:

   ```sh
   export VAULT_ADDR=http://127.0.0.1:8080
   export VAULT_ROLE_ID=…
   export VAULT_SECRET_ID=…
   export VAULT_SUBJECT=approle/web-demo
   dotnet run --project examples/WebDemo
   ```

   Откройте [http://localhost:5080](http://localhost:5080).

Если Vault ещё не инициализирован или запечатан, либо PostgreSQL недоступен, страница всё равно откроется и покажет состояние и понятное сообщение об ошибке — приложение не падает.

### Что делает `prepare-demo.sh`

| Что создаётся | Значение по умолчанию | Зачем |
| --- | --- | --- |
| Политика `web-demo-kv` | `kv/demo/*`: `list`, `create`, `read`, `update` | Минимальные права на секрет демо; операции `delete` намеренно нет |
| Политика `web-demo-audit` | точное правило `sys/audit` + `read` | Демо читает собственный журнал аудита |
| AppRole `web-demo` и роль ACL `web-demo` | сессия 900 секунд | Вход приложения; роль связывает AppRole с политиками |
| Секрет `kv/demo/database` | версия 1: `host`, `port`, `database`, `username`, `password`, `sslMode` | Реквизиты PostgreSQL; по умолчанию `127.0.0.1:5432`, база и пользователь `webdemo`, пароль `webdemo-db-password` |
| `SecretID` | срок 86 400 секунд, 50 использований | Реквизит входа; каждое подключение расходует одно использование |

Переменные скрипта: `VAULT_ADDR`, `VAULT_TOKEN` (обязателен), `APPROLE`, `SECRET_PATH` (по умолчанию `demo/database`), `DB_HOST` (`127.0.0.1`), `DB_PORT` (`5432`), `DB_NAME` (`webdemo`), `DB_USER` (`webdemo`), `DB_PASSWORD` (`webdemo-db-password`), `DB_SSLMODE` (`Disable`), `ROLE_TTL`, `SECRET_ID_TTL`, `SECRET_ID_USES`.

## Что показывает страница

| Блок страницы | Метод SDK / запрос | Запрос к Vault | Что демонстрирует |
| --- | --- | --- | --- |
| Шапка: состояние Vault и сессия | `System.GetSealStatusAsync()`, `System.GetReadinessAsync()`, `System.GetLivenessAsync()`, `Auth.AppRole.LoginAsync()` | `GET /v1/sys/seal-status`, `/v1/sys/health/ready`, `/v1/sys/health/live`, `POST /v1/auth/approle/login` | Вход по AppRole; штатный `503 {"ready":false}` у готовности — не исключение; срок сессии `Session.ExpiresAt` |
| «Документы» | `Kv.ReadAsync<DatabaseSecret>(path)` + `Npgsql` | `GET /v1/secrets/kv/demo/database` перед каждым запросом к БД | Прикладная работа: CRUD документов в PostgreSQL по логину и паролю из секрета Vault |
| «Подключение к PostgreSQL» | `Kv.ReadAsync<DatabaseSecret>(path)` + `SELECT version()` | `GET /v1/secrets/kv/demo/database` | Параметры подключения без пароля, состояние соединения и версия PostgreSQL |
| «Секрет подключения к БД» | `Kv.ReadAsync(path)`, `Kv.UpdateAsync(path, data, cas)`, `Kv.CreateAsync(…, cas: 0)` | `GET` / `PUT` / `POST /v1/secrets/kv/demo/database` | Типизированное чтение JSON-секрета, запись новой версии с CAS; пароль не возвращается в браузер |
| «История версий секрета» | `Kv.HistoryAsync(path, limit, before)` | `GET /v1/secret-versions/kv/demo/database?limit=…&before=…` | Постраничная история по курсору `NextBefore`, статусы версий |
| «Права приложения» | `System.GetCapabilitiesAsync("kv/demo/database")` | `GET /v1/sys/capabilities?path=kv/demo/database` | Что политики разрешают субъекту `approle/web-demo` |
| «Журнал аудита» | `Audit.SearchAsync(new AuditQuery(Subject: "approle/web-demo"))` | `GET /v1/sys/audit?subject=…` | Поиск по журналу; при нехватке права — понятная подсказка про `sys/audit` |

### Документы в PostgreSQL

Форма создаёт запись через `POST /api/documents`, кнопки строки меняют её (`PUT /api/documents/{id}`) и удаляют (`DELETE /api/documents/{id}`). Список приходит из `GET /api/documents`. Каждый из этих запросов заново читает секрет из Vault: если Vault запечатан или пароль в секрете не совпадает с паролем PostgreSQL, операция завершится понятной ошибкой (`sealed`, `database-auth-failed`, `database-unavailable`).

Проверить таблицу напрямую в PostgreSQL:

```sh
docker compose exec postgres psql -U webdemo -d webdemo -c 'TABLE documents;'
```

### Запись с CAS, смена пароля и конфликт версий

При изменении секрета поле `password` пустое — значит «оставить текущий пароль»: сервер подставит пароль из последней версии секрета и запишет новую версию с переданным `cas`. Так можно менять `host`/`port`/`database`/`username` или пароль, не копируя его в браузер.

Новая версия секрета сразу используется при следующем запросе к PostgreSQL:

![Новая версия секрета записана, документы снова доступны](images/web-demo-updated.png)

Если ожидаемая версия в поле «CAS» устарела, Vault ответит `409 cas-mismatch`, а страница покажет ошибку вместо перезаписи. Неудачный `PUT` тоже попадает в журнал аудита:

![Конфликт версий: 409 cas-mismatch и запись в журнале аудита](images/web-demo-conflict.png)

## HTTP-маршруты демо

| Маршрут | Назначение |
| --- | --- |
| `GET /api/status` | Состояние Vault, режим входа, срок сессии, путь секрета |
| `GET /api/secret` | Параметры секрета без пароля (`host`, `port`, `database`, `username`, `sslMode`, `passwordSet`), номер версии |
| `POST /api/secret` | Новая версия секрета с CAS: `{ data, cas }`; пустой `password` сохраняет текущий |
| `GET /api/database` | Подключение к PostgreSQL по секрету: параметры без пароля, состояние, версия сервера |
| `GET /api/documents` | Список документов из PostgreSQL |
| `POST /api/documents` | Создать документ: `{ title, content }` |
| `PUT /api/documents/{id}` | Изменить документ: `{ title, content }` |
| `DELETE /api/documents/{id}` | Удалить документ |
| `GET /api/history?limit=…&before=…` | История версий секрета |
| `GET /api/capabilities` | Права субъекта на путь секрета |
| `GET /api/audit?limit=…` | Последние события аудита субъекта |

Ошибки приходят в JSON `{ status, problemType, detail }`. Проблемы Vault сохраняют `urn:vault-api:problem:*`, у демо есть свои коды: `invalid-request`, `document-not-found`, `database-unavailable`, `database-auth-failed`, `database-secret-invalid`, `database-error`.

## Переменные окружения

| Переменная | По умолчанию | Назначение |
| --- | --- | --- |
| `VAULT_ADDR` | `http://localhost:5010` | Адрес Vault без `/v1` |
| `VAULT_ROLE_ID`, `VAULT_SECRET_ID` | — | Реквизиты AppRole; приоритетный способ входа |
| `VAULT_TOKEN` | — | Готовый bearer, если AppRole не задана (например, токен пользователя) |
| `VAULT_SECRET_PATH` | `demo/database` | Путь секрета внутри движка `kv` |
| `VAULT_SUBJECT` | `approle/web-demo` | Субъект для фильтра аудита (имя AppRole) |
| `ASPNETCORE_URLS` | `http://localhost:5080` | Адрес самого веб-приложения (`--urls` тоже работает) |

Параметры PostgreSQL приложению не задаются переменными окружения — только секретом Vault. Переменные PostgreSQL в `compose.yaml` нужны самому сервису `postgres`, а `DB_*` в `prepare-demo.sh` — чтобы создать секрет с теми же значениями.

## Как устроен код

- [`VaultGateway.cs`](VaultGateway.cs) — единственное место, где вызывается `Vault.Sdk`: вход по AppRole, чтение и запись секрета с CAS, история, права и аудит. При `401` один раз входит заново и повторяет операцию.
- [`DatabaseSecret.cs`](DatabaseSecret.cs) — модель секрета подключения к БД и правила проверки его полей.
- [`DocumentStore.cs`](DocumentStore.cs) — работа с PostgreSQL через `Npgsql`: чтение секрета из Vault перед каждым запросом, сборка строки подключения, создание таблицы `documents`, список, создание, изменение и удаление документов, преобразование ошибок PostgreSQL в понятные коды.
- [`Program.cs`](Program.cs) — маршруты `/api/*`, проверка входных данных и единый преобразователь ошибок.
- [`wwwroot/`](wwwroot) — одна страница без сборки: `index.html`, `app.js`, `style.css`. Запросы страницы идут только к `/api/*` этого же приложения; пароль БД и `SecretID` в браузер не передаются.
- [`prepare-demo.sh`](prepare-demo.sh) — подготовка стенда через HTTP API Vault (`curl`).
- [`compose.yaml`](../../compose.yaml) — сервисы Vault и PostgreSQL для локального запуска.

## Ограничения демо

- Страница открыто показывает содержимое документов — это учебная витрина, а не рабочий интерфейс. Пароль от PostgreSQL на странице не показывается.
- Приложение работает по HTTP на localhost; для удалённого доступа нужен HTTPS.
- В демо приложение подключается к PostgreSQL пользователем `webdemo`, который в compose является владельцем базы. В реальном проекте используют отдельную роль с минимальными правами и TLS (`sslmode=verify-full`).
- `SecretID` живёт не дольше суток (ограничение API Vault) и ограничен числом входов; при истечении перезапустите `prepare-demo.sh`, обновите `VAULT_SECRET_ID` и перезапустите демо. Ограничения времени жизни действуют и на сессию AppRole (900 секунд).
- Настройки подключения читаются из Vault по запросу, без кэширования: так видны актуальные версия секрета и права.
- Демо не заменяет [веб-консоль Vault](../../src/Vault.Web/README.md): та управляет пользователями, ролями и политиками, а этот пример показывает интеграцию приложения через SDK и использование секрета для доступа к БД.

## См. также

- [Справочник по SDK](../../docs/sdk.md)
- [HTTP-контракт (OpenAPI)](../../docs/openapi.json)
- [Руководство оператора Vault](../../src/Vault.Api/README.md)
- [Веб-консоль Vault](../../src/Vault.Web/README.md)
- [Пример на C# без веб-сервера](../Status/Program.cs)
