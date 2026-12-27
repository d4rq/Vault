# CLI

Команда `vault` — консольный клиент Vault для скриптов и терминала. Она написана на .NET 10 и использует [Vault.Sdk](sdk.md): каждая команда — один вызов HTTP API, никаких собственных привилегий у CLI нет.

[Обзор и концепции](README.md) · [Веб-консоль](web.md) · [HTTP API](api.md) · [SDK](sdk.md) · [Краткий справочник команд](../cli.md)

## Установка и запуск

Из корня репозитория соберите пакет и установите инструмент в отдельный каталог:

```sh
dotnet pack src/Vault.Api/src/Vault.Cli -c Release
dotnet tool install Vault.Cli --tool-path ./tools --source ./src/Vault.Api/src/Vault.Cli/bin/Release
export PATH="$PWD/tools:$PATH"
vault --help
```

Вместо `--tool-path ./tools` можно указать `--global` (каталог инструментов — `$HOME/.dotnet/tools`). Если в системе уже есть другая команда `vault`, вызывайте `./tools/vault` явно. Без установки команды работают через `dotnet run --project src/Vault.Api/src/Vault.Cli -- <команда>`.

Клиент общается с сервером по адресу из переменной `VAULT_ADDR` (по умолчанию `http://localhost:5010`, без `/v1`) и передаёт bearer из `VAULT_TOKEN` (без префикса `Bearer`). Реквизиты хранятся только в памяти процесса.

| Переменная | Смысл |
| --- | --- |
| `VAULT_ADDR` | Адрес API, например `http://127.0.0.1:8080` или `https://vault.example` |
| `VAULT_TOKEN` | Bearer-токен для команд, которым нужна авторизация |

## Первые команды

![Терминал: vault status и vault kv get payments/database](images/cli-01-status-kv-get.png)

`vault status` работает без токена и печатает состояние хранилища: инициализировано ли оно, запечатано ли, сколько долей и какой порог, сколько долей уже внесено. Пока хранилище запечатано, остальные команды получают `503 sealed` и завершаются с кодом 7.

`vault kv get payments/database` выводит значение последней версии и её метаданные. По умолчанию объекты печатаются форматированным JSON; флаг `--json` включает компактный JSON. Списки имён (`user list`, `policy list`, `kv list` и т. п.) печатаются по одному имени на строку, а `--json` выводит их массивом.

### Вход

Команда `vault login` проверяет переданный токен и показывает его права:

```sh
read -rsp 'Bearer token: ' VAULT_TOKEN && export VAULT_TOKEN
vault login
```

Чтобы получить сессию Userpass или AppRole, выполните одну из команд. Реквизиты вводятся скрыто (или построчно, если stdin перенаправлен); пароль и `SecretID` можно передать через файл или пайп. Флаг `--token-only` печатает только сам токен — удобно для подстановки в переменную:

```sh
VAULT_TOKEN=$(vault login --method userpass --username alice --token-only) && export VAULT_TOKEN
VAULT_TOKEN=$(vault login -method=approle --token-only) && export VAULT_TOKEN
unset VAULT_TOKEN
```

Для Userpass введите пароль (сессия на 15 минут), для AppRole — `RoleID` и `SecretID` (сессия на срок, заданный AppRole; вход расходует одно использование `SecretID`). Без `--token-only` выводится объект `{"token":"…","expiresAt":"…"}`.

### Права на путь

![Терминал: vault capabilities и vault kv history](images/cli-02-capabilities-history.png)

`vault capabilities kv/payments/database` показывает, что текущий субъект может делать с путём: `administrator`, `auditRead`, список `capabilities` и `createBelow` (можно ли создать секрет внутри каталога; для каталога передайте `--directory`). `vault kv history payments/database --limit 3` возвращает страницу истории версий без значений; поле `nextBefore` подсказывает курсор для следующей страницы.

## Секреты

Данные секрета — JSON-объект. Команды, принимающие `DATA`, читают его из файла (`@data.json`) или из stdin (`-`):

```sh
vault kv create payments/smtp @smtp.json --cas 0   # только создать первую версию
vault kv update payments/smtp - --cas 1 < next.json # только добавить версию к существующей
vault kv put payments/smtp @smtp.json --cas 1      # создать, а при secret-exists — обновить
```

- **`kv create`** вызывает `POST` и падает с `409 secret-exists`, если история уже есть.
- **`kv update`** вызывает `PUT`: нужен существующий секрет с доступной последней версией.
- **`kv put`** сначала пробует `POST`, а при ответе `secret-exists` переходит к `PUT`, сохраняя переданный `--cas`. Без `--cas` повтор после обрыва связи может добавить лишнюю версию — проверяйте историю.

Остальные команды:

```sh
vault kv get payments/smtp                       # последняя версия
vault kv get payments/smtp --version 1           # конкретная версия
vault kv history payments/smtp --limit 10        # история постранично
vault kv list payments/                           # имена в каталоге (нужно право list)
vault kv browse                                   # фильтрованное дерево по правам
vault kv delete payments/smtp --version 2        # мягко удалить версию
vault kv undelete payments/smtp --version 2      # восстановить удалённую версию
vault kv destroy payments/smtp --version 2       # уничтожить версию (только администратор)
```

Путь указывается относительно движка `kv` (без ведущего слэша). Другой движок задаётся флагом `--mount NAME`. Успешная запись печатает номер версии: `{ "version": 2 }`.

## Пользователи, роли, политики и AppRole

```sh
# пользователи
vault user create alice                 # → {"name":"alice","token":"user.…"} — токен один раз
vault user list
vault user get alice
vault user disable alice                # приостановить; enable возвращает доступ
vault user enable alice
vault user rotate alice                 # новый токен, старый сразу отзывается
vault user revoke alice                 # отозвать токен
vault user password alice               # задать/сменить пароль Userpass (скрытый ввод)
vault user delete-password alice
vault user delete alice

# роли
vault role create payments-dev
vault role update payments-dev "Разработчики платёжного сервиса"
vault role bind-policy payments-dev payments-kv
vault role bind-subject payments-dev user/alice
vault role bind-subject payments-dev approle/billing-service
vault role get payments-dev

# политики
vault policy write payments-kv @policy.json
vault policy get payments-kv
vault policy list

# AppRole
vault approle create billing-service --ttl 900
vault approle secret-id billing-service --ttl 3600 --uses 2   # SecretID показывается один раз
vault approle get billing-service                              # roleId, secretIds (accessor, остаток входов)
vault approle disable billing-service                          # закрыть вход и отозвать сессии
vault approle enable billing-service
vault approle revoke billing-service <accessor>                # отозвать SecretID
```

Пример `policy.json`:

```json
{"rules":[{"path":"kv/payments/*","capabilities":["list","create","read","update","delete"]}]}
```

Команды управления доступом требуют токен администратора. Назначение роли AppRole выполняется так же, как пользователю, — субъектом `approle/<имя>`.

## Аудит

```sh
vault audit list --limit 20
vault audit list --subject user/alice --method GET --status 403 --json
vault audit list --path /v1/secrets/ --from 2026-12-27T10:00:00+03:00 --to 2026-12-27T18:00:00+03:00
```

Фильтры: `--limit` (по умолчанию 100, до 500), `--subject`, `--method`, `--path` (подстрока), `--status`, `--from`/`--to` (ISO 8601 обязательно с часовым поясом, `--from` включительно, `--to` исключительно), а также курсоры `--before` и `--through`.

Для следующей страницы передайте `--before` со значением `nextBefore` и `--through` со значением `through`, полученными на первой странице, сохранив фильтры. Время в событиях выводится в UTC со смещением `+00:00`.

## Инициализация и обслуживание

```sh
vault init --shares 5 --threshold 3     # спросит токен инициализации, печатает unsealShares
vault unseal                             # спросит одну долю; повторите threshold раз
vault bootstrap-admin                    # спросит bootstrap-токен администратора
vault recover --shares 3                 # спросит 3 доли и заменит токен администратора (200)
vault seal                               # запечатать (нужен токен администратора)
vault ready                              # {"ready":true|false}; штатное false — не ошибка
```

Доли и одноразовые токены выводятся в stdout — не сохраняйте их в общих журналах и истории команд. Команды, ожидающие секретный ввод (доли, пароли, bootstrap-токены), при перенаправлении stdin читают по одной строке на значение; пробелы в пароле сохраняются.

## Автоматизация

- **Потоки:** результат команды — в stdout, ошибки и приглашения ввода — в stderr.
- **Форматы:** по умолчанию форматированный JSON и списки по одному имени на строку; `--json` — компактный JSON.
- **Ошибки:** CLI формирует сообщение локально по коду `type`, а для неизвестных типов сообщает только HTTP-статус (в `--json` — `type: null`). Поле `detail` сервера в диагностику не попадает.
- **Повторы:** CLI не повторяет запросы сам. При обрыве связи после отправки результат операции неизвестен — сверьтесь с историей или состоянием (см. [API: повторы](api.md#повторы-при-неизвестном-результате)).

Коды завершения:

| Код | Значение |
| --- | --- |
| 0 | Команда выполнена |
| 1 | Ошибка API или ввода-вывода |
| 2 | Ошибка параметров или JSON |
| 3 | Требуется аутентификация (401) |
| 4 | Доступ запрещён (403) |
| 5 | Ресурс отсутствует (404) |
| 6 | Конфликт, включая CAS (409) |
| 7 | API недоступен или запечатан (503) |
| 8 | Ошибка соединения или таймаут |
| 130 | Отмена (Ctrl+C) |

Полный список параметров каждой команды — в `vault --help` и в [кратком справочнике](../cli.md). Сквозная проверка CLI описана в [docs/cli.md#сквозная-проверка](../cli.md#сквозная-проверка).
