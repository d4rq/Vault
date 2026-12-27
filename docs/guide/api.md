# HTTP API

HTTP API — базовый интерфейс Vault: с ним работают веб-консоль, CLI и SDK, и с ним же может общаться любой собственный клиент. Контракт описан в [docs/openapi.json](../openapi.json); в режиме Development тот же файл отдаётся по `GET /openapi/v1.json`.

[Обзор и концепции](README.md) · [Веб-консоль](web.md) · [CLI](cli.md) · [SDK](sdk.md)

## Основы

- **Базовый адрес** — адрес сервера без `/v1`: `http://localhost:5010` при запуске из исходников, `http://127.0.0.1:8080` в Docker Compose. Все маршруты начинаются с `/v1`.
- **Тела запросов и ответов** — JSON в camelCase, время в ISO 8601 с часовым поясом (`+00:00`). Для запросов с телом нужен заголовок `Content-Type: application/json`.
- **Аутентификация** — заголовок `Authorization: Bearer <токен>`. Токен выдаёт один из способов входа: администратор создаёт пользователя (`POST /v1/sys/users/{name}`), ротация токена, вход через Userpass или AppRole, восстановление администратора по кворуму долей.
- **Специальные заголовки** — только для первичной настройки и доставки долей: `X-Vault-Bootstrap-Token`, `X-Vault-Admin-Bootstrap-Token`, `X-Vault-Share-Token`.
- **Версия записи KV** возвращается в заголовке ответа `X-Vault-Secret-Version` (у `POST` и `PUT` тела нет).
- **Кэширование** отключено: все ответы приходят с `Cache-Control: no-store`.

### Ошибки

Ошибки приходят с типом `application/problem+json`:

```json
{
  "type": "urn:vault-api:problem:capability-denied",
  "status": 403,
  "detail": "Capability is not granted for this path."
}
```

Ориентируйтесь на HTTP-статус и стабильный код в `type`; `detail` предназначен для показа человеку. Для отказов в аутентификации сервер также отвечает заголовком `WWW-Authenticate` с названием схемы (`Bearer`, `Vault-Userpass`, `Vault-AppRole`).

| HTTP | Типичные коды `type` | Когда |
| --- | --- | --- |
| 400 | `invalid-request`, `invalid-share`, `invalid-share-set`, `invalid-seal-parameters` | Неверное тело, путь, CAS или доли |
| 401 | `invalid-bearer`, `invalid-userpass-credentials`, `invalid-approle-credentials` | Нет или недействительны реквизиты |
| 403 | `capability-denied`, `administrator-required`, `invalid-bootstrap`, `invalid-admin-bootstrap` | Не хватает прав или неверный bootstrap-токен |
| 404 | `resource-not-found`, `version-unavailable`, `secret-id-not-found`, `share-package-unavailable` | Нет записи, версии или пакета долей |
| 409 | `cas-mismatch`, `secret-exists`, `already-initialized`, `not-initialized`, `conflict` | Конфликт состояния |
| 413 | `request-too-large` | Тело больше допустимого (например, запись KV — 256 КиБ) |
| 415 | `unsupported-media-type` | Тело не JSON |
| 429 | `login-rate-limited` | Больше 10 попыток входа Userpass за минуту с одного IP |
| 500 | `audit-unavailable`, `internal-error` | Сбой обязательной записи аудита или внутренняя ошибка |
| 503 | `sealed` | Хранилище запечатано |

## Пошаговый сценарий через `curl`

Ниже — путь от пустого сервера до чтения секрета приложением. Для наглядности используются переменные оболочки:

```sh
export VAULT=http://localhost:5010
```

### 1. Проверить состояние

```sh
curl -s $VAULT/v1/sys/seal-status
```

Новое хранилище отвечает так (запечатано, потому что не инициализировано):

```json
{"initialized":false,"sealed":true,"shares":0,"threshold":0,"progress":0}
```

### 2. Инициализировать хранилище

Токен инициализации сервер печатает в терминал (или пишет в файл `Vault__BootstrapFile`):

```sh
curl -s -X POST $VAULT/v1/sys/init \
  -H 'Content-Type: application/json' \
  -H "X-Vault-Bootstrap-Token: $VAULT_INIT_TOKEN" \
  -d '{"shares":5,"threshold":3}'
```

```json
{"unsealShares":["AdxGrGxMDquunCUaDoaIXjNbn6BlXDDKtslWiym6a0pp","…ещё 4 доли…"]}
```

Допустимо `1 <= threshold <= shares <= 255`. Доли выдаются только в этом ответе — сохраните их раздельно. Повторная попытка инициализации вернёт `409 already-initialized`.

### 3. Распечатать хранилище

Отправьте по одному запросу на каждую из `threshold` разных долей:

```sh
curl -s -X POST $VAULT/v1/sys/unseal \
  -H 'Content-Type: application/json' \
  -d '{"share":"AdxGrGxMDquunCUaDoaIXjNbn6BlXDDKtslWiym6a0pp"}'
```

```json
{"initialized":true,"sealed":true,"shares":5,"threshold":3,"progress":1}
```

Третий успешный запрос вернёт `"sealed":false`. Повтор уже внесённой доли прогресс не повышает, неверная доля сбрасывает прогресс. После перезапуска сервера хранилище снова запечатано.

### 4. Создать администратора

Введите отдельный `Vault admin bootstrap token` из того же терминала или файла:

```sh
curl -s -X POST $VAULT/v1/sys/bootstrap-admin \
  -H "X-Vault-Admin-Bootstrap-Token: $VAULT_ADMIN_BOOTSTRAP"
```

```json
{"name":"admin","token":"user.6c3ca489…"}
```

Сохраните токен: он показывается один раз, в базе хранится только его хеш.

```sh
export VAULT_TOKEN=user.6c3ca489…
```

### 5. Описать доступ: политика, роль, пользователь

```sh
# политика: полный доступ к секретам каталога payments
curl -s -o /dev/null -w '%{http_code}\n' -X PUT $VAULT/v1/sys/policies/payments-kv \
  -H "Authorization: Bearer $VAULT_TOKEN" -H 'Content-Type: application/json' \
  -d '{"rules":[{"path":"kv/payments/*","capabilities":["list","create","read","update","delete"]}]}'
# 204

# роль и привязка политики
curl -s -o /dev/null -w '%{http_code}\n' -X POST $VAULT/v1/sys/roles/payments-dev \
  -H "Authorization: Bearer $VAULT_TOKEN"
curl -s -o /dev/null -w '%{http_code}\n' -X PUT \
  $VAULT/v1/sys/roles/payments-dev/policies/payments-kv \
  -H "Authorization: Bearer $VAULT_TOKEN"

# пользователь alice: сервер один раз выдаёт его bearer-токен
curl -s -X POST $VAULT/v1/sys/users/alice \
  -H "Authorization: Bearer $VAULT_TOKEN"
# {"name":"alice","token":"user.6975558f…"}

# назначить роль пользователю
curl -s -o /dev/null -w '%{http_code}\n' -X PUT \
  $VAULT/v1/sys/subjects/user/alice/roles/payments-dev \
  -H "Authorization: Bearer $VAULT_TOKEN"
```

Пути в правилах политик начинаются с движка (`kv/payments/*`), а не с `/v1/secrets/`. Подробнее о правилах — в [обзоре концепций](README.md#субъекты-роли-политики).

### 6. Записать и прочитать секрет

```sh
# создать версию 1; cas: 0 — только если истории ещё нет
curl -si -X POST $VAULT/v1/secrets/kv/payments/database \
  -H "Authorization: Bearer $VAULT_TOKEN" -H 'Content-Type: application/json' \
  -d '{"data":{"host":"db.payments.internal","port":5432,"username":"payments","password":"demo-password-v1"},"cas":0}'
# HTTP/1.1 201 Created
# X-Vault-Secret-Version: 1

# добавить версию 2, только если последняя — 1
curl -si -X PUT $VAULT/v1/secrets/kv/payments/database \
  -H "Authorization: Bearer $VAULT_TOKEN" -H 'Content-Type: application/json' \
  -d '{"data":{"host":"db.payments.internal","port":5432,"username":"payments","password":"demo-password-v2"},"cas":1}'
# HTTP/1.1 204 No Content
# X-Vault-Secret-Version: 2
```

Прочитать последнюю версию от имени `alice`:

```sh
export ALICE_TOKEN=user.6975558f…
curl -s $VAULT/v1/secrets/kv/payments/database \
  -H "Authorization: Bearer $ALICE_TOKEN"
```

```json
{
  "data": {
    "host": "db.payments.internal",
    "port": 5432,
    "username": "payments",
    "password": "demo-password-v2"
  },
  "metadata": {
    "version": 2,
    "createdAt": "2026-12-27T15:44:42.0106071+00:00",
    "deletedAt": null,
    "destroyedAt": null
  }
}
```

Если попытаться записать версию 3 с устаревшим `cas: 1`, сервер ответит `409 cas-mismatch`. Чтение конкретной версии — `?version=1`. Если последняя версия удалена, чтение без номера версии вернёт `404 version-unavailable`.

### 7. Удаление, восстановление, уничтожение, история

```sh
# мягко удалить версию 2
curl -s -o /dev/null -w '%{http_code}\n' -X DELETE \
  "$VAULT/v1/secrets/kv/payments/database?version=2" \
  -H "Authorization: Bearer $ALICE_TOKEN"          # 204

# история версий (без значений), страницами по 50
curl -s "$VAULT/v1/secret-versions/kv/payments/database?limit=50" \
  -H "Authorization: Bearer $ALICE_TOKEN"
# {"versions":[{"version":3,"createdAt":"…","deletedAt":null,"destroyedAt":null},
#              {"version":2,"createdAt":"…","deletedAt":"…","destroyedAt":null},
#              {"version":1,"createdAt":"…","deletedAt":null,"destroyedAt":null}],
#  "nextBefore":"…"}          ← поле есть, только если есть следующая страница

# восстановить удалённую версию
curl -s -o /dev/null -w '%{http_code}\n' -X POST \
  $VAULT/v1/secret-versions/kv/2/payments/database \
  -H "Authorization: Bearer $ALICE_TOKEN"          # 204

# уничтожить версию (только администратор, необратимо)
curl -s -o /dev/null -w '%{http_code}\n' -X DELETE \
  $VAULT/v1/secret-versions/kv/2/payments/database \
  -H "Authorization: Bearer $VAULT_TOKEN"          # 204
```

### 8. Листинг и дерево

```sh
# непосредственные дети каталога (нужна операция list)
curl -s "$VAULT/v1/secrets/kv/payments?list=true" \
  -H "Authorization: Bearer $ALICE_TOKEN"
# {"keys":["database","stripe"]}

# фильтрованное дерево: видны только доступные субъекту имена
curl -s "$VAULT/v1/secrets/kv?browse=true" \
  -H "Authorization: Bearer $ALICE_TOKEN"
# {"keys":["payments/"]}
```

Имена каталогов оканчиваются на `/`. Метод `LIST /v1/secrets/kv/payments` (расширение `x-vault-list` в OpenAPI) эквивалентен `GET ?list=true`. Режим `browse=true` имеет приоритет над `list=true` и показывает путь к непустому каталогу или читаемому секрету, даже если `list` на родительском каталоге не выдан. Курсор `before` из `nextBefore` передавайте с тем же `limit`, чтобы получить следующую страницу истории.

### 9. AppRole для приложения

```sh
# создать AppRole: сессия 900 секунд
curl -s -X POST $VAULT/v1/auth/approle/roles/billing-service \
  -H "Authorization: Bearer $VAULT_TOKEN" -H 'Content-Type: application/json' \
  -d '{"tokenTtlSeconds":900}'
# {"name":"billing-service","roleId":"52a361a0…","enabled":true,"tokenTtlSeconds":900}

# выдать роль доступа приложению
curl -s -o /dev/null -w '%{http_code}\n' -X PUT \
  $VAULT/v1/sys/subjects/approle/billing-service/roles/payments-dev \
  -H "Authorization: Bearer $VAULT_TOKEN"

# выпустить SecretID: 3600 секунд, 2 входа; значение показывается один раз
curl -s -X POST $VAULT/v1/auth/approle/roles/billing-service/secret-ids \
  -H "Authorization: Bearer $VAULT_TOKEN" -H 'Content-Type: application/json' \
  -d '{"ttlSeconds":3600,"maxUses":2}'
# {"secretId":"…","accessor":"86663ed8-abcd-4709-8cff-381b9609d34f","expiresAt":"…"}
```

Вход приложения:

```sh
curl -s -X POST $VAULT/v1/auth/approle/login \
  -H 'Content-Type: application/json' \
  -d '{"roleId":"52a361a0…","secretId":"…"}'
# {"token":"…","expiresAt":"2026-12-27T15:59:45+00:00"}
```

Каждый успешный вход расходует одно использование `SecretID`. Отозвать `SecretID` по `accessor` — `DELETE /v1/auth/approle/roles/{name}/secret-ids/{accessor}`. Отключить AppRole целиком — `PATCH /v1/auth/approle/roles/{name}` с `{"enabled":false}`: новые входы прекращаются, выданные сессии отзываются.

### 10. Userpass для человека

```sh
# администратор задаёт пароль (от 15 до 256 символов)
curl -s -o /dev/null -w '%{http_code}\n' -X PUT \
  $VAULT/v1/auth/userpass/users/alice/password \
  -H "Authorization: Bearer $VAULT_TOKEN" -H 'Content-Type: application/json' \
  -d '{"password":"demo-password-alice"}'
# 204

# вход по паролю; сессия действует 15 минут
curl -s -X POST $VAULT/v1/auth/userpass/login \
  -H 'Content-Type: application/json' \
  -d '{"username":"alice","password":"demo-password-alice"}'
# {"token":"…","expiresAt":"…"}
```

### 11. Аудит

```sh
curl -s "$VAULT/v1/sys/audit?limit=2&subject=user/alice&statusCode=403" \
  -H "Authorization: Bearer $AUDITOR_TOKEN"
```

```json
{
  "events": [
    {
      "time": "2026-12-27T15:44:45.217+00:00",
      "subjectType": "user",
      "subjectName": "alice",
      "method": "GET",
      "path": "/v1/sys/users",
      "statusCode": 403,
      "requestId": "0HNR4618FI3FM:00000020"
    }
  ],
  "nextBefore": "1234",
  "through": "1240"
}
```

Параметры: `limit` (1–500, по умолчанию 100), `subject` (`alice` или `user/alice`), `method`, `path` (подстрока), `statusCode`, `from`/`to` (ISO 8601 с зоной; `from` включительно, `to` исключительно), `before` и `through`. Для следующей страницы передайте `through` с первой страницы и `before=nextBefore`. Чтение аудита доступно администратору и субъектам с точным правилом `sys/audit` + `read`.

### 12. Запечатать и восстановить администратора

```sh
# запечатать (нужен токен администратора): ключ данных удаляется из памяти
curl -s -o /dev/null -w '%{http_code}\n' -X POST $VAULT/v1/sys/seal \
  -H "Authorization: Bearer $VAULT_TOKEN"          # 204

# восстановить токен администратора: ровно threshold разных долей, без токена
curl -s -X POST $VAULT/v1/sys/generate-root \
  -H 'Content-Type: application/json' \
  -d '{"shares":["<доля 1>","<доля 2>","<доля 3>"]}'
# {"name":"admin","token":"user.…"}
```

Перед `generate-root` хранилище должно быть распечатано. Старый токен `admin` немедленно отзывается.

### Инициализация с возобновляемой доставкой

Если терять ответ `init` нельзя, доли можно раздать получателям в зашифрованном виде — каждый забирает свой пакет сам:

1. `POST /v1/sys/init/delivery` с `X-Vault-Bootstrap-Token` и телом `{"threshold":2,"recipients":[{"id":"<uuid>","publicKey":"<RSA SPKI base64>","retrievalToken":"<hex>"}]}` → `204`.
2. Получатель забирает пакет: `GET /v1/sys/init/delivery/{recipientId}` с `X-Vault-Share-Token` → `{"algorithm":"RSA-OAEP-256","ciphertext":"…"}` и расшифровывает его своим приватным ключом (RSA-OAEP-SHA256).
3. После сохранения доли получатель подтверждает получение: `POST /v1/sys/init/delivery/{recipientId}/ack` с тем же заголовком и телом `{"proof":"<hex>"}` → `204`.

Подробный порядок с параметрами криптографии и командами OpenSSL — в [руководстве оператора](../../src/Vault.Api/README.md#инициализация-с-возобновляемой-доставкой).

## Справочник маршрутов

### Система, здоровье и права

| Маршрут | Доступ | Назначение |
| --- | --- | --- |
| `GET /v1/sys/seal-status` | без токена | Состояние: `initialized`, `sealed`, `shares`, `threshold`, `progress` |
| `GET /v1/sys/health/live` | без токена | `200 {"live":true}` — процесс отвечает |
| `GET /v1/sys/health/ready` | без токена | `200 {"ready":true}` после unseal, иначе `503 {"ready":false}` |
| `POST /v1/sys/init` | `X-Vault-Bootstrap-Token` | Инициализация: `{"shares":N,"threshold":T}` → `unsealShares` |
| `POST /v1/sys/unseal` | без токена | Внести долю: `{"share":"<base64>"}` → статус с `progress` |
| `POST /v1/sys/seal` | администратор | Запечатать: `204` |
| `POST /v1/sys/bootstrap-admin` | `X-Vault-Admin-Bootstrap-Token` | Создать `admin`: `201 {"name":"admin","token":"…"}` |
| `POST /v1/sys/generate-root` | без токена (нужен unseal) | Восстановить токен `admin`: `{"shares":[…]} ` → `200 {"name":"admin","token":"…"}` |
| `GET /v1/sys/capabilities?path=kv/payments/database[&directory=true]` | любой аутентифицированный | Права субъекта: `administrator`, `auditRead`, `capabilities`, `createBelow` |
| `POST /v1/sys/init/delivery` | `X-Vault-Bootstrap-Token` | Инициализация с доставкой пакетов: `204` |
| `GET /v1/sys/init/delivery/{recipientId}` | `X-Vault-Share-Token` | Получить зашифрованный пакет доли |
| `POST /v1/sys/init/delivery/{recipientId}/ack` | `X-Vault-Share-Token` | Подтвердить сохранение доли: `204` |

### Секреты KV

| Маршрут | Право | Ответ |
| --- | --- | --- |
| `POST /v1/secrets/kv/{path}` | `create` | `201`, `X-Vault-Secret-Version`; тело `{"data":{…},"cas":0}` |
| `PUT /v1/secrets/kv/{path}` | `update` | `204`, `X-Vault-Secret-Version`; тело `{"data":{…},"cas":N}` |
| `GET /v1/secrets/kv/{path}[?version=N]` | `read` | `200 {"data":{…},"metadata":{"version","createdAt","deletedAt","destroyedAt"}}` |
| `DELETE /v1/secrets/kv/{path}[?version=N]` | `delete` | `204`, мягкое удаление версии (без номера — последней) |
| `LIST /v1/secrets/kv/{dir}` или `GET …?list=true` | `list` | `200 {"keys":[…]}` — непосредственные дети |
| `GET /v1/secrets/kv[/{dir}]?browse=true` | `list` / `read` | `200 {"keys":[…]}` — фильтрованное дерево по правам |
| `GET /v1/secret-versions/kv/{path}[?limit=N&before=C]` | `read` | `200 {"versions":[…],"nextBefore":"…"}` — история без значений |
| `POST /v1/secret-versions/kv/{version}/{path}` | `update` | `204` — восстановить удалённую версию |
| `DELETE /v1/secret-versions/kv/{version}/{path}` | администратор | `204` — уничтожить версию |

Правила путей и CAS: сегмент — строчные латинские буквы, цифры, `.`, `_`, `-`, первый символ буква или цифра, длина сегмента до 64, путь внутри `kv` до 509 символов; кодируйте каждый сегмент через URL-кодирование. `cas` — целое от `0` до `9223372036854775807`; отсутствие поля или `null` отключает проверку. `data` — обязательно объект JSON. Тело записи ограничено 256 КиБ.

### Доступ (ACL)

Все маршруты требуют токен администратора, кроме `capabilities`.

| Маршрут | Назначение |
| --- | --- |
| `GET /v1/sys/users`, `GET /v1/sys/users/{name}` | Список имён и карточка пользователя (метаданные, роли, эффективные права `grants`) |
| `POST /v1/sys/users/{name}` | Создать пользователя: `201 {"name","token"}` |
| `PATCH /v1/sys/users/{name}` | Изменить `enabled` и/или `metadata`: `{"enabled":false,"metadata":{"team":"ops"}}`; `{}` очищает метаданные |
| `POST /v1/sys/users/{name}/token/rotate` | Ротировать токен: `200 {"name","token"}`; старый токен сразу отзывается |
| `POST /v1/sys/users/{name}/token/revoke` | Отозвать токен: `204` |
| `DELETE /v1/sys/users/{name}` | Удалить пользователя, его сессии и привязки: `204` |
| `GET /v1/sys/roles`, `GET /v1/sys/roles/{role}` | Список ролей и карточка роли (описание, политики, субъекты) |
| `POST /v1/sys/roles/{role}`, `PATCH /v1/sys/roles/{role}` | Создать роль (`201`) или изменить описание (`{"description":"…"}`, `204`) |
| `DELETE /v1/sys/roles/{role}` | Удалить роль и её привязки: `204` |
| `GET /v1/sys/policies`, `GET /v1/sys/policies/{name}` | Список политик и карточка политики (правила, роли) |
| `PUT /v1/sys/policies/{name}`, `DELETE /v1/sys/policies/{name}` | Записать правила `{"rules":[{"path","capabilities"}]}` (`204`) или удалить политику |
| `PUT` / `DELETE /v1/sys/roles/{role}/policies/{policy}` | Привязать или отвязать политику от роли: `204` |
| `PUT` / `DELETE /v1/sys/subjects/{type}/{name}/roles/{role}` | Назначить или снять роль субъекту; `type` — `user` или `approle`: `204` |

### Аутентификация

| Маршрут | Доступ | Назначение |
| --- | --- | --- |
| `POST /v1/auth/userpass/login` | без токена | `{"username","password"}` → `200 {"token","expiresAt"}` |
| `PUT /v1/auth/userpass/users/{name}/password` | администратор | Задать или заменить пароль: `204` |
| `DELETE /v1/auth/userpass/users/{name}/password` | администратор | Отключить вход по паролю: `204` |
| `GET /v1/auth/approle/roles`, `GET /v1/auth/approle/roles/{name}` | администратор | Список и карточка AppRole: `roleId`, `enabled`, `tokenTtlSeconds`, `roles`, `secretIds` |
| `POST /v1/auth/approle/roles/{name}` | администратор | Создать AppRole: `{"tokenTtlSeconds":900}` (1–3600) → `201` с `roleId` |
| `PATCH /v1/auth/approle/roles/{name}` | администратор | Включить или отключить: `{"enabled":false}` → `204` |
| `POST /v1/auth/approle/roles/{name}/secret-ids` | администратор | Выпустить SecretID: `{"ttlSeconds":3600,"maxUses":1}` → `201 {"secretId","accessor","expiresAt"}` |
| `DELETE /v1/auth/approle/roles/{name}/secret-ids/{accessor}` | администратор | Отозвать SecretID: `204` |
| `POST /v1/auth/approle/login` | без токена | `{"roleId","secretId"}` → `200 {"token","expiresAt"}` |

### Аудит

| Маршрут | Доступ | Назначение |
| --- | --- | --- |
| `GET /v1/sys/audit` | администратор или правило `sys/audit` + `read` | Поиск событий; параметры описаны [выше](#11-аудит) |

## Повторы при неизвестном результате

Клиент Vault не повторяет запросы автоматически: при обрыве связи после отправки результат операции неизвестен. Что делать перед повтором:

- **Чтение (`GET`, `LIST`)** можно безопасно повторить с теми же параметрами; повтор создаст отдельное событие аудита.
- **Запись KV**: повтор с исходным `cas` не создаст лишнюю версию поверх уже записанной (получите `409 cas-mismatch`), а без `cas` — создаст. Перед повтором проверьте историю и текущую версию.
- **Удаление, восстановление, уничтожение** с явным номером версии сверяйте по истории; удаление без номера могло затронуть другую версию, если её успели записать.
- **Одноразовые ответы** — `init`, `bootstrap-admin`, создание пользователя, выдача `SecretID`, ротация токена, `generate-root` — при потере ответа не повторяются «вслепую»: токен можно ротировать или восстановить по кворуму, утерянный `SecretID` — отозвать по `accessor` и выпустить новый, повторный вход AppRole расходует ещё одно использование `SecretID`.
- **`seal` и `unseal`** сначала проверьте через `GET /v1/sys/seal-status`.

Полные рекомендации — в [руководстве оператора](../../src/Vault.Api/README.md#повторы-при-неизвестном-результате).
