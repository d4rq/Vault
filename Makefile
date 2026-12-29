# Vault — команды для всех сценариев: зависимости, сборка, запуск, тесты,
# Docker Compose, CLI, SDK, примеры, WebDemo и замеры производительности.
# Справка по целям: make help (то же, что make без аргументов).

SHELL := /bin/bash
.DEFAULT_GOAL := help
.SUFFIXES:

DOTNET  ?= dotnet
NPM     ?= npm
PYTHON  ?= python3
DOCKER  ?= docker

WEB_DIR       := src/Vault.Web
SOLUTION      := src/Vault.Api/Vault.Api.slnx
API_PROJECT   := src/Vault.Api/src/Vault.Api.Web
API_DLL       := $(API_PROJECT)/bin/Debug/net10.0/Vault.Api.Web.dll
CLI_PROJECT   := src/Vault.Api/src/Vault.Cli
SDK_PROJECT   := src/Vault.Api/src/Vault.Sdk
CLI_SMOKE     := src/Vault.Api/tests/Vault.Cli.Tests/smoke.py
BENCH_SCRIPT  := docs/benchmarks/vault-sqlite.py
TOOLS_DIR     := $(CURDIR)/tools

CONFIG      ?= Debug
ARGS        ?=
BENCH_ARGS  ?= --paged

.PHONY: help deps build build-backend publish \
        run-api run web-dev web-preview \
        compose-up compose-down compose-tokens compose-logs \
        test-dotnet test-web test-e2e test test-cli test-all \
        cli cli-install sdk-pack example-status demo-setup demo \
        bench clean distclean

##@ Справка

help: ## Показать список целей и пояснения
	@awk 'BEGIN { FS = ":.*## " } /^##@ / { printf "\n%s\n", substr($$0, 5); next } /^[a-zA-Z0-9_.-]+:.*## / { printf "  %-16s %s\n", $$1, $$2 }' $(MAKEFILE_LIST)

##@ Зависимости и сборка

deps: ## Установить зависимости: dotnet restore и npm ci
	$(DOTNET) restore $(SOLUTION)
	$(NPM) --prefix $(WEB_DIR) ci

build: ## Собрать решение .NET и веб-консоль (dist/)
	$(DOTNET) build $(SOLUTION) -c $(CONFIG)
	$(NPM) --prefix $(WEB_DIR) run build

build-backend: ## Собрать веб-консоль сразу в wwwroot бэкенда
	$(NPM) --prefix $(WEB_DIR) run build:backend

publish: ## Опубликовать Vault.Api.Web в Release (консоль собирается внутри publish)
	$(DOTNET) publish $(API_PROJECT) -c Release

##@ Запуск для разработки

run-api: ## Запустить API на http://localhost:5010 (профиль http)
	$(DOTNET) run --project $(API_PROJECT) --launch-profile http

run: build-backend ## Собрать консоль в wwwroot и запустить API с консолью на http://localhost:5010
	$(DOTNET) run --project $(API_PROJECT) --launch-profile http

web-dev: ## Запустить Vite на http://localhost:5173 с прокси /v1 на localhost:5010 (API — в другом терминале)
	$(NPM) --prefix $(WEB_DIR) run dev

web-preview: build ## Посмотреть собранную консоль через vite preview
	$(NPM) --prefix $(WEB_DIR) run preview

##@ Docker Compose

compose-up: ## Собрать образ и запустить Vault и PostgreSQL в Compose (консоль и API на http://127.0.0.1:8080)
	$(DOCKER) compose up --build -d

compose-down: ## Остановить и удалить контейнеры (тома SQLite и PostgreSQL сохраняются)
	$(DOCKER) compose down

compose-tokens: ## Показать одноразовые bootstrap-токены из контейнера
	$(DOCKER) compose exec vault cat /tmp/vault-bootstrap

compose-logs: ## Смотреть журнал контейнера
	$(DOCKER) compose logs -f vault

##@ Проверки и тесты

test-dotnet: ## Тесты .NET, включая интеграционные проверки SDK
	$(DOTNET) test $(SOLUTION) -c $(CONFIG)

test-web: ## Юнит-тесты веб-консоли (node --test)
	$(NPM) --prefix $(WEB_DIR) test

test-e2e: ## Сквозной сценарий консоли в браузере (нужен Chrome/Chromium или BROWSER_EXECUTABLE)
	$(NPM) --prefix $(WEB_DIR) run test:e2e

test: test-dotnet test-web ## Быстрые проверки: .NET и юнит-тесты консоли

test-cli: cli-install ## Сквозная проверка установленной команды vault из ./tools (Python-сценарий)
	$(DOTNET) build $(API_PROJECT) -c Debug
	$(PYTHON) $(CLI_SMOKE) $(TOOLS_DIR)/vault

test-all: test-dotnet test-web test-e2e test-cli ## Все проверки, включая браузерный e2e и CLI

##@ CLI, SDK и примеры

cli: ## Выполнить CLI из исходников: make cli ARGS="status"
	$(DOTNET) run --project $(CLI_PROJECT) -- $(ARGS)

cli-install: ## Собрать пакет Vault.Cli и установить команду vault в ./tools
	$(DOTNET) pack $(CLI_PROJECT) -c Release
	@$(DOTNET) tool uninstall Vault.Cli --tool-path "$(TOOLS_DIR)" >/dev/null 2>&1 || true
	$(DOTNET) tool install Vault.Cli --tool-path "$(TOOLS_DIR)" --source "$(CURDIR)/$(CLI_PROJECT)/bin/Release"
	@echo "Готово: $(TOOLS_DIR)/vault — добавьте $(TOOLS_DIR) в PATH или вызывайте по полному пути."

sdk-pack: ## Собрать NuGet-пакет Vault.Sdk (bin/Release)
	$(DOTNET) pack $(SDK_PROJECT) -c Release

example-status: ## Запустить консольный пример examples/Status (нужен запущенный Vault или VAULT_ADDR)
	$(DOTNET) run --project examples/Status

demo-setup: ## Подготовить стенд WebDemo: политики, AppRole и секрет подключения к PostgreSQL (VAULT_TOKEN администратора и VAULT_ADDR)
	./examples/WebDemo/prepare-demo.sh

demo: ## Запустить сервис документов examples/WebDemo на http://localhost:5080 (нужны VAULT_ROLE_ID и VAULT_SECRET_ID)
	$(DOTNET) run --project examples/WebDemo

##@ Прочее

bench: ## Замер задержек KV на SQLite (BENCH_ARGS="--paged" или пусто; см. docs/benchmarks)
	$(DOTNET) build $(API_PROJECT) -c Debug
	$(PYTHON) $(BENCH_SCRIPT) $(API_DLL) $(BENCH_ARGS)

clean: ## Удалить артефакты сборки (bin, obj, wwwroot, dist)
	@$(DOTNET) clean $(SOLUTION) >/dev/null 2>&1 || true
	rm -rf $(API_PROJECT)/wwwroot $(WEB_DIR)/dist
	rm -rf examples/Status/bin examples/Status/obj examples/WebDemo/bin examples/WebDemo/obj

distclean: clean ## Дополнительно удалить node_modules и установленный ./tools
	rm -rf $(WEB_DIR)/node_modules $(TOOLS_DIR)
