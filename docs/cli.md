# Vault.Cli

Инструмент `vault` для .NET 10 вызывает Vault.Api через Vault.Sdk. Для обращения к серверу сначала запустите API. Из корня репозитория можно выполнить команду напрямую.

```sh
dotnet run --project src/Vault.Api/src/Vault.Cli -- --help
dotnet run --project src/Vault.Api/src/Vault.Cli -- status
```

## Установка

Из корня репозитория соберите пакет и установите в отдельный каталог.

```sh
dotnet pack src/Vault.Api/src/Vault.Cli -c Release
dotnet tool install Vault.Cli --tool-path ./tools --source ./src/Vault.Api/src/Vault.Cli/bin/Release
export PATH="$PWD/tools:$PATH"
vault --help
vault status
```

Для установки в профиль пользователя вместо `--tool-path ./tools` укажите `--global`. В Linux и macOS каталог пользовательских инструментов — `$HOME/.dotnet/tools`. Если уже установлена другая команда `vault`, используйте явный путь `./tools/vault` при локальной установке.

Адрес сервера задаёт `VAULT_ADDR` (по умолчанию `http://localhost:5010`, без `/v1`). Укажите HTTPS для удалённого сервера. Для команд с авторизацией задайте `VAULT_TOKEN` без префикса Bearer. Клиент хранит реквизиты только в памяти текущего процесса. Команда `login` с методом token проверяет права переданного токена.

## Вход

Для готового bearer в Bash введите токен без префикса, затем проверьте его права.

```bash
read -rsp 'Bearer token: ' VAULT_TOKEN
export VAULT_TOKEN
vault login
```

Чтобы получить сессию Userpass или AppRole, выполните одну из первых двух команд. Последняя команда удаляет переменную из текущей оболочки. Серверный срок действия токена сохраняется.

```bash
VAULT_TOKEN=$(vault login --method userpass --username alice --token-only) && export VAULT_TOKEN
VAULT_TOKEN=$(vault login -method=approle --token-only) && export VAULT_TOKEN
vault capabilities kv/team/db
unset VAULT_TOKEN
```

При входе через AppRole введите RoleID и SecretID по очереди. Для Userpass введите пароль. В терминале ввод скрыт, при перенаправлении stdin каждый реквизит занимает одну строку. Пробелы в пароле сохраняются. При входе через AppRole или Userpass обычный вывод содержит token и expiresAt. Для `--token-only` используется отдельный текстовый формат без `--json`. Успешный вход AppRole расходует одно использование SecretID.

## Секреты

```sh
vault kv put team/db @data.json --cas 0
vault kv get team/db --json
vault kv update team/db - --cas 1 < next.json
vault kv list team/
vault kv browse
vault kv history team/db --limit 10
vault kv get team/db --version 1
```

Файл или stdin содержит сам объект данных JSON. Путь задаётся относительно `kv`, другой mount выбирается через `--mount`. Команда `put` пытается создать версию через POST и переходит к PUT только при ответе `secret-exists`, сохраняя исходный CAS. Для права только на обновление используйте `kv update`, для создания — `kv create`. При сетевой ошибке проверьте историю перед повтором. `kv delete` мягко удаляет версию, `kv undelete` восстанавливает её, `kv destroy` необратимо уничтожает значение указанной версии.

## Доступ и аудит

```sh
vault user create alice
vault user password alice
vault approle create backend --ttl 900
vault policy write team @policy.json
vault role create reader
vault role bind-policy reader team
vault role bind-subject reader approle/backend
vault role bind-subject reader user/alice
vault approle secret-id backend --ttl 3600 --uses 1
vault audit list --subject approle/backend --limit 20 --json
```

Пример содержимого `policy.json`

```json
{"rules":[{"path":"kv/team/*","capabilities":["list","read"]}]}
```

Для следующей страницы аудита передайте `--before` со значением nextBefore и `--through` со значением through первой страницы. Время фильтров `--from` и `--to` указывайте с часовым поясом, например `2026-12-13T10:00:00+03:00`.

## Инициализация

Для нового хранилища выполните `vault init --shares 5 --threshold 3` с токеном инициализации. Сохраните выданные доли раздельно. Трижды вызовите `vault unseal`, каждый раз вводя очередную долю. Введите отдельный bootstrap-токен администратора в `vault bootstrap-admin`. Команда `vault recover --shares 3` принимает три доли и заменяет токен администратора. Команды выдачи реквизитов и чтения значений выводят чувствительные данные в stdout.

## Автоматизация

По умолчанию объекты печатаются как форматированный JSON, списки имён — по одному имени на строку. Флаг `--json` выводит компактный JSON, в том числе для списков. Ошибки и приглашения идут в stderr. `vault ready` выводит поле ready, включая штатное состояние false.

При ошибке API клиент формирует сообщение локально. Для известных типов Problem Details он сохраняет поле `type`. Для неизвестных типов клиент сообщает только HTTP-статус, а в режиме `--json` возвращает `type: null`. Поле `detail` из ответа сервера в диагностику не попадает.

| Код | Результат |
|---|---|
| 0 | Команда выполнена |
| 1 | Ошибка API или ввода-вывода |
| 2 | Ошибка параметров или JSON |
| 3 | Требуется аутентификация |
| 4 | Доступ запрещён |
| 5 | Ресурс отсутствует |
| 6 | Конфликт, включая CAS |
| 7 | API недоступен, включая запечатанное состояние |
| 8 | Ошибка соединения или таймаут |
| 130 | Отмена |

## Сквозная проверка

После локальной установки инструмента из корня проекта выполните

```sh
dotnet build src/Vault.Api/src/Vault.Api.Web
python3 src/Vault.Api/tests/Vault.Cli.Tests/smoke.py ./tools/vault
```

Сценарий запускает API на свободном локальном порту с временной SQLite. Проверяются инициализация, точность чисел, CAS, права доступа, Userpass, AppRole, аудит и коды завершения.
