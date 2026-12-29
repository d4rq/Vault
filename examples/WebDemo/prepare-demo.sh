#!/usr/bin/env bash
# Подготовка демо-стенда для examples/WebDemo.
#
# Создаёт (или обновляет) в Vault:
#   - политику web-demo-kv    — list, create, read, update на каталог секрета;
#   - политику web-demo-audit — чтение журнала аудита (sys/audit + read);
#   - AppRole web-demo с ролью web-demo;
#   - секрет kv/demo/database (первую версию) с параметрами подключения к PostgreSQL;
#   - SecretID для AppRole и печатает переменные окружения для запуска демо.
#
# Требуется токен администратора Vault в VAULT_TOKEN и установленный curl.
# Параметры PostgreSQL по умолчанию совпадают с сервисом postgres из compose.yaml.
# Пример:
#   VAULT_ADDR=http://127.0.0.1:8080 VAULT_TOKEN=user.… ./examples/WebDemo/prepare-demo.sh

set -euo pipefail

VAULT_ADDR="${VAULT_ADDR:-http://localhost:5010}"
VAULT_ADDR="${VAULT_ADDR%/}"
APPROLE="${APPROLE:-web-demo}"
SECRET_PATH="${SECRET_PATH:-demo/database}"
DB_HOST="${DB_HOST:-127.0.0.1}"
DB_PORT="${DB_PORT:-5432}"
DB_NAME="${DB_NAME:-webdemo}"
DB_USER="${DB_USER:-webdemo}"
DB_PASSWORD="${DB_PASSWORD:-webdemo-db-password}"
DB_SSLMODE="${DB_SSLMODE:-Disable}"
ROLE_TTL="${ROLE_TTL:-900}"
SECRET_ID_TTL="${SECRET_ID_TTL:-86400}"
SECRET_ID_USES="${SECRET_ID_USES:-50}"

if [[ -z "${VAULT_TOKEN:-}" ]]; then
  echo "Ошибка: задайте VAULT_TOKEN — действующий bearer администратора Vault (без префикса Bearer)." >&2
  exit 1
fi
if ! command -v curl >/dev/null 2>&1; then
  echo "Ошибка: нужен curl." >&2
  exit 1
fi

if [[ "$SECRET_PATH" == */* ]]; then
  POLICY_PATH="kv/${SECRET_PATH%/*}/*"
else
  POLICY_PATH="kv/$SECRET_PATH"
fi

# api МЕТОД ПУТЬ [ТЕЛО] [ОЖИДАЕМЫЕ_КОДЫ] — печатает тело ответа, при неожиданном коде завершает скрипт.
api() {
  local method="$1" path="$2" body="${3:-}" expected="${4:-200}"
  local out status
  out="$(mktemp)"
  local args=(-sS -o "$out" -w '%{http_code}' -X "$method" "$VAULT_ADDR/v1$path"
    -H "Authorization: Bearer $VAULT_TOKEN" -H 'Accept: application/json')
  if [[ -n "$body" ]]; then
    args+=(-H 'Content-Type: application/json' --data "$body")
  fi
  if ! status="$(curl "${args[@]}")"; then
    echo "Ошибка: не удалось выполнить $method $VAULT_ADDR/v1$path" >&2
    rm -f "$out"
    exit 1
  fi
  case " $expected " in
    *" $status "*)
      cat "$out"
      rm -f "$out"
      ;;
    *)
      echo "Ошибка $method /v1$path: HTTP $status" >&2
      cat "$out" >&2
      echo >&2
      case "$status" in
        401) echo "Проверьте VAULT_TOKEN: нужен действующий bearer администратора." >&2 ;;
        403) echo "Нужен токен администратора (или неверный X-Vault-*-Token)." >&2 ;;
        503) echo "Хранилище запечатано или недоступно: сначала инициализируйте его и внесите доли (unseal)." >&2 ;;
      esac
      rm -f "$out"
      exit 1
      ;;
  esac
}

json_field() { # json_field ИМЯ_ПОЛЯ — достаёт строковое значение из компактного JSON
  sed -n "s/.*\"$1\":\"\([^\"]*\)\".*/\1/p"
}

json_escape() { # экранирует строку для подстановки в JSON
  printf '%s' "$1" | sed 's/\\/\\\\/g; s/\"/\\\"/g'
}

echo "Vault: $VAULT_ADDR"

echo "1/6 Политики web-demo-kv и web-demo-audit…"
api PUT /sys/policies/web-demo-kv \
  "{\"rules\":[{\"path\":\"$POLICY_PATH\",\"capabilities\":[\"list\",\"create\",\"read\",\"update\"]}]}" 204 >/dev/null
api PUT /sys/policies/web-demo-audit \
  '{"rules":[{"path":"sys/audit","capabilities":["read"]}]}' 204 >/dev/null

echo "2/6 AppRole $APPROLE…"
role_json="$(api POST "/auth/approle/roles/$APPROLE" "{\"tokenTtlSeconds\":$ROLE_TTL}" '201 409')"
if [[ "$role_json" != *'"roleId"'* ]]; then
  role_json="$(api GET "/auth/approle/roles/$APPROLE" '' 200)"
fi
ROLE_ID="$(printf '%s' "$role_json" | json_field roleId)"
if [[ -z "$ROLE_ID" ]]; then
  echo "Ошибка: не удалось прочитать roleId из ответа Vault." >&2
  exit 1
fi
api PATCH "/auth/approle/roles/$APPROLE" '{"enabled":true}' 204 >/dev/null

echo "3/6 Роль ACL $APPROLE, политики и привязки…"
api POST "/sys/roles/$APPROLE" '' '201 409' >/dev/null
api PUT "/sys/roles/$APPROLE/policies/web-demo-kv" '' 204 >/dev/null
api PUT "/sys/roles/$APPROLE/policies/web-demo-audit" '' 204 >/dev/null
api PUT "/sys/subjects/approle/$APPROLE/roles/$APPROLE" '' 204 >/dev/null

echo "4/6 Секрет kv/$SECRET_PATH (подключение к PostgreSQL $DB_USER@$DB_HOST:$DB_PORT/$DB_NAME)…"
initial="$(printf '{"data":{"host":"%s","port":%s,"database":"%s","username":"%s","password":"%s","sslMode":"%s"},"cas":0}' \
  "$(json_escape "$DB_HOST")" "$DB_PORT" "$(json_escape "$DB_NAME")" "$(json_escape "$DB_USER")" \
  "$(json_escape "$DB_PASSWORD")" "$(json_escape "$DB_SSLMODE")")"
secret_status="$(curl -sS -o /dev/null -w '%{http_code}' "$VAULT_ADDR/v1/secrets/kv/$SECRET_PATH" \
  -H "Authorization: Bearer $VAULT_TOKEN")"
case "$secret_status" in
  200) echo "    секрет уже есть — оставляю как есть (новую версию можно записать из WebDemo с CAS)" ;;
  404)
    api POST "/secrets/kv/$SECRET_PATH" "$initial" 201 >/dev/null
    echo "    создана версия 1"
    ;;
  *)
    echo "Ошибка проверки секрета: HTTP $secret_status" >&2
    exit 1
    ;;
esac

echo "5/6 SecretID для AppRole $APPROLE…"
secret_json="$(api POST "/auth/approle/roles/$APPROLE/secret-ids" \
  "{\"ttlSeconds\":$SECRET_ID_TTL,\"maxUses\":$SECRET_ID_USES}" 201)"
SECRET_ID="$(printf '%s' "$secret_json" | json_field secretId)"
ACCESSOR="$(printf '%s' "$secret_json" | json_field accessor)"
if [[ -z "$SECRET_ID" ]]; then
  echo "Ошибка: не удалось прочитать secretId из ответа Vault." >&2
  exit 1
fi

echo "6/6 Готово."
echo
echo "SecretID показывается один раз (accessor для отзыва: $ACCESSOR)."
echo "Переменные окружения для запуска демо:"
echo
echo "export VAULT_ADDR=\"$VAULT_ADDR\""
echo "export VAULT_ROLE_ID=\"$ROLE_ID\""
echo "export VAULT_SECRET_ID=\"$SECRET_ID\""
echo "export VAULT_SUBJECT=\"approle/$APPROLE\""
echo
echo "Запуск:"
echo "  dotnet run --project examples/WebDemo"
echo "  открыть http://localhost:5080"
echo
echo "PostgreSQL для демо (compose.yaml): $DB_USER@$DB_HOST:$DB_PORT/$DB_NAME"
echo "Если пароль БД изменён, передайте его в DB_PASSWORD и обновите секрет в Vault."
echo
echo "Отозвать SecretID, если он больше не нужен:"
echo "  curl -s -X DELETE \"$VAULT_ADDR/v1/auth/approle/roles/$APPROLE/secret-ids/$ACCESSOR\" -H \"Authorization: Bearer \$VAULT_TOKEN\""
