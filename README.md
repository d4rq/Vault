# Vault

**Документация по интерфейсам:** [Веб-консоль](docs/guide/web.md) · [HTTP API](docs/guide/api.md) · [CLI](docs/guide/cli.md) · [SDK](docs/guide/sdk.md)

[Обзор и концепции](docs/guide/README.md) · [Быстрый запуск](#docker-compose) · [OpenAPI](docs/openapi.json) · [История изменений](CHANGELOG.md) · [English](README.en.md) · [MIT](LICENSE)

Одноузловое хранилище секретов на ASP.NET Core 10 и SQLite. Оператор открывает хранилище по кворуму долей, назначает доступ к путям и просматривает аудит. Приложения и пользователи получают секреты через веб-консоль, HTTP API, .NET SDK или команду `vault`.

В поставку входит один движок — версионный KV. Он поддерживает проверку ожидаемой версии (CAS), историю, мягкое удаление, восстановление и уничтожение отдельных версий. Войти можно по bearer-токену, через Userpass или AppRole.

> **Экспериментальный проект в рамках ВКР.** Используйте учебные данные на доверенной машине. Проект независим от HashiCorp Vault и OpenBao. У него собственный HTTP-контракт. Команда `vault` может совпадать с уже установленной утилитой.

![История версий и восстановление удалённой версии](docs/images/versions.png)

[Посмотреть журнал аудита](docs/images/audit.png)

## Возможности

- **Версионный KV** — проверка ожидаемой версии (CAS), история, мягкое удаление, восстановление и безвозвратное уничтожение отдельных версий.
- **Управление доступом** — политики путей и роли. Вход по bearer-токену, через Userpass и AppRole.
- **Ручное открытие** — после каждого перезапуска нужен кворум долей ключа.
- **Поиск по аудиту** — фильтры по субъекту, методу, пути, статусу и времени.
- **Четыре интерфейса** — веб-консоль, HTTP API, CLI и .NET SDK работают с одним серверным контрактом и одним ACL.

## Docker Compose

Из корня репозитория запустите контейнер. Вторая команда показывает одноразовые токены. Выполняйте её в закрытом терминале без записи сеанса.

```sh
docker compose up --build -d
docker compose exec vault cat /tmp/vault-bootstrap
```

Откройте [консоль](http://127.0.0.1:8080/) и выполните [первый вход](#первый-вход) с токенами из файла. Если файл ещё не появился, дождитесь ответа [API](http://127.0.0.1:8080/v1/sys/seal-status) и повторите вторую команду. После создания администратора удалите файл командой `docker compose exec vault rm /tmp/vault-bootstrap`.

Команда `docker compose down` сохраняет SQLite в именованном томе. После повторного запуска внесите доли и войдите с действующим токеном. Для базы с администратором файл начальных токенов уже не создаётся.

## Запуск из исходников

Выполняйте команды из корня репозитория. Нужны .NET SDK 10 и Node.js с npm. Для сборки в Docker используется Node.js 24.

```sh
npm --prefix src/Vault.Web ci
npm --prefix src/Vault.Web run build:backend
dotnet run --project src/Vault.Api/src/Vault.Api.Web --launch-profile http
```

Откройте [консоль](http://localhost:5010/). Проверить состояние можно через [seal-status](http://localhost:5010/v1/sys/seal-status). При старте сервер применяет миграции к SQLite. Путь по умолчанию — `vault.db` в рабочем каталоге процесса. Для отдельной базы задайте переменную `ConnectionStrings__Vault` со значением `Data Source=/absolute/path/vault.db`.

### Первый вход

1. Для новой базы выберите «Инициализировать» и введите `Vault bootstrap token` из файла Compose или терминала API. Укажите число долей и порог, например 5 и 3. Сохраните доли раздельно, пока они показаны.
2. Через «Внести долю ключа» введите нужное число разных долей. После каждого перезапуска API повторяйте этот шаг.
3. Выберите «Создать администратора» и введите отдельный `Vault admin bootstrap token`. Сохраните выданный токен пользователя `admin` и войдите с ним.
4. Создайте секрет в разделе «Секреты». Для доступа другого субъекта создайте политику, привяжите её к роли и назначьте роль пользователю или AppRole.

Для среды с общими логами до первого запуска настройте закрытый файл через `Vault__BootstrapFile`. Подробности о получении токенов, доставке долей и восстановлении есть в [руководстве оператора](src/Vault.Api/README.md).

## Документация по интерфейсам

| Интерфейс | Руководство | Что внутри |
| --- | --- | --- |
| Веб-консоль | [docs/guide/web.md](docs/guide/web.md) | Первый вход, секреты и версии, пользователи, роли, политики, AppRole, аудит, состояние хранилища — со скриншотами экранов. |
| HTTP API | [docs/guide/api.md](docs/guide/api.md) | Базовый адрес, авторизация, формат ошибок, пошаговый сценарий через `curl` и справочник маршрутов. |
| CLI | [docs/guide/cli.md](docs/guide/cli.md) | Установка команды `vault`, вход, работа с секретами, доступом и аудитом, коды завершения. |
| SDK | [docs/guide/sdk.md](docs/guide/sdk.md) | Подключение библиотеки `Vault.Sdk` к приложению .NET, работа с KV, доступом, аудитом и ошибками. |

Общие концепции хранилища описаны в [обзоре руководства](docs/guide/README.md). Краткие справочники: [CLI](docs/cli.md) и [SDK](docs/sdk.md). Для собственного HTTP-клиента — [OpenAPI 3.1.1](docs/openapi.json) и [правила повторов](src/Vault.Api/README.md#повторы-при-неизвестном-результате).

### Клиенты и примеры

Для проверки запущенного через Compose сервера выполните команды из корня проекта. Авторизация для просмотра состояния не требуется.

```sh
export VAULT_ADDR=http://127.0.0.1:8080
dotnet run --project src/Vault.Api/src/Vault.Cli -- status
dotnet run --project examples/Status
```

[Пример на C#](examples/Status/Program.cs) использует SDK. Для сервера из исходников замените адрес на `http://localhost:5010`.

Прикладной пример — [examples/WebDemo](examples/WebDemo/README.md): сервис документов в PostgreSQL, который входит в Vault по AppRole и подключается к базе логином и паролем из секрета `kv/demo/database`. Compose поднимает для него PostgreSQL, а `prepare-demo.sh` создаёт политики, AppRole и секрет.

| Задача | Точка входа |
| --- | --- |
| Запустить консоль в режиме Vite или собрать Docker-образ | [Веб-консоль](src/Vault.Web/README.md) |
| Проверить состояние без установки инструмента | `dotnet run --project src/Vault.Api/src/Vault.Cli -- status` |
| Установить `vault`, войти и работать со скриптами | [CLI](docs/guide/cli.md) |
| Подключить библиотеку к приложению .NET 10 | [SDK](docs/guide/sdk.md) |
| Реализовать собственный HTTP-клиент | [OpenAPI 3.1.1](docs/openapi.json) и [правила повторов](src/Vault.Api/README.md#повторы-при-неизвестном-результате) |

## Сборка и проверки

```sh
dotnet build src/Vault.Api/Vault.Api.slnx
dotnet test src/Vault.Api/Vault.Api.slnx
npm --prefix src/Vault.Web ci
npm --prefix src/Vault.Web test
npm --prefix src/Vault.Web run test:e2e
```

Тесты .NET включают интеграционные проверки SDK. Для браузерного сценария нужен Chrome или Chromium, путь можно задать через `BROWSER_EXECUTABLE`. Отдельный [сквозной тест CLI](docs/cli.md#сквозная-проверка) использует Python 3 и установленный локально пакет. Оба сценария поднимают собственный API с временной SQLite.

## Команды Makefile

В корне есть `Makefile`, который покрывает все сценарии из этого руководства. `make` без аргументов печатает список целей.

```sh
make deps         # dotnet restore и npm ci
make build        # решение .NET и веб-консоль (dist/)
make run          # собрать консоль в wwwroot и запустить API на http://localhost:5010
make test         # быстрые проверки: dotnet test и юнит-тесты консоли
make test-all     # ещё браузерный e2e и сквозная проверка CLI
make bench        # замер задержек KV на SQLite (см. docs/benchmarks)
make compose-up   # Docker Compose: сборка и запуск на http://127.0.0.1:8080
```

Остальные цели — `run-api`, `web-dev`, `web-preview`, `publish`, `build-backend`, `compose-down`, `compose-tokens`, `compose-logs`, `test-dotnet`, `test-web`, `test-e2e`, `test-cli`, `cli`, `cli-install`, `sdk-pack`, `example-status`, `demo-setup`, `demo`, `clean`, `distclean` — описаны в `make help`. Переменные `VAULT_ADDR`, `VAULT_TOKEN`, `VAULT_ROLE_ID`, `VAULT_SECRET_ID`, `BROWSER_EXECUTABLE`, `ARGS`, `BENCH_ARGS` и `CONFIG` передаются из окружения или как переменные make: например, `make cli ARGS="status"` или `make test CONFIG=Release`.

## Архитектура и ограничения

```mermaid
flowchart LR
    Web["Веб-консоль"] --> API["Vault.Api · /v1"]
    CLI["CLI vault"] --> SDK[".NET SDK"]
    App["Приложение"] --> SDK
    SDK --> API
    API --> DB[("SQLite")]
```

Один процесс ASP.NET Core обслуживает HTTP API `/v1` и веб-консоль. Ключ шифрования данных существует только в памяти процесса и восстанавливается кворумом долей — поэтому после каждого запуска хранилище нужно открыть заново. Значения секретов зашифрованы, а имена путей, политики и метаданные аудита видны в SQLite. Защищайте базу и резервные копии. Автоматического переключения на резервный узел нет. Если ответ на запись потерян, проверьте историю версий перед повтором.

Подробнее: [архитектура](docs/architecture.md) · [модель угроз](docs/threat-model.md) · [руководство оператора](src/Vault.Api/README.md) · [веб-консоль](src/Vault.Web/README.md)

## Устройство и материалы ВКР

- [Руководство пользователя: веб-консоль, HTTP API, CLI и SDK](docs/guide/README.md) — основные концепции, пошаговые сценарии и скриншоты
- [Архитектура и точки расширения](docs/architecture.md)
- [Исследовательский вопрос и план оценки](docs/research/README.md)
- [Измерения задержек KV на SQLite](docs/benchmarks/vault-sqlite.md)

## Лицензия

[MIT](LICENSE)
