# Vault

**Interface guides:** [Web console](docs/guide/web.md) · [HTTP API](docs/guide/api.md) · [CLI](docs/guide/cli.md) · [SDK](docs/guide/sdk.md)

[Overview and concepts](docs/guide/README.md) · [Quick start](#quick-start) · [OpenAPI](docs/openapi.json) · [Changelog](CHANGELOG.md) · [Русский](README.md) · [MIT](LICENSE)

Vault is a single-node secrets manager for development and teaching. Store versioned JSON documents, grant an application access to one path, and inspect its requests in the audit log. A single ASP.NET Core 10 process serves the Russian-language web console and HTTP API. SQLite stores the data.

> **Experimental thesis project.** Use disposable data on a trusted local machine. This project is independent of HashiCorp Vault and OpenBao. It has its own HTTP contract and clients.

![Version history for payments/database with a deleted version available for recovery](docs/images/versions.png)

## Features

- **Versioned KV** supports conditional writes (CAS), history, soft deletion, recovery and permanent destruction of individual versions.
- **Access control** combines path policies and roles. Users and applications can sign in with bearer tokens, Userpass or AppRole.
- **Manual unseal** requires a quorum of key shares after every restart.
- **Audit search** filters by subject, method, path, status and time. [View the audit console](docs/images/audit.png).

## Quick start

Run these commands from the repository root with Docker Compose. The second command displays single-use credentials. Use a private terminal without session recording.

```sh
docker compose up --build -d
docker compose exec vault cat /tmp/vault-bootstrap
```

Open [the console](http://127.0.0.1:8080/) once the API is listening. If the file is missing during startup, wait for [seal status](http://127.0.0.1:8080/v1/sys/seal-status) and retry the second command. A fully configured database skips bootstrap.

1. Select **Инициализировать** and enter the Vault bootstrap token. Choose five shares with a threshold of three. Save the shares separately while they are visible.
2. Select **Внести долю ключа** three times, providing a different share each time.
3. Select **Создать администратора** and enter the separate Vault admin bootstrap token. Save the issued admin token and sign in with it.
4. Remove the temporary file with `docker compose exec vault rm /tmp/vault-bootstrap`. Open **Секреты** and choose **Создать секрет** to create a test entry.

`docker compose down` keeps SQLite in the project volume. After restarting, repeat step 2 and sign in. Losing the quorum prevents recovery from the database alone.

### Run from source

Use .NET SDK 10 and Node.js 24 with npm. By default the local API prints bootstrap tokens to its terminal. Use a private terminal or [configure a bootstrap file](src/Vault.Api/README.md#запуск-с-общими-логами).

```sh
npm --prefix src/Vault.Web ci
npm --prefix src/Vault.Web run build:backend
dotnet run --project src/Vault.Api/src/Vault.Api.Web --launch-profile http
```

Open [localhost:5010](http://localhost:5010/) and follow steps 1–3 above. This instance uses its own SQLite database.

## Try the clients

Check the Compose instance from the repository root. Both commands work before sign-in.

```sh
export VAULT_ADDR=http://127.0.0.1:8080
dotnet run --project src/Vault.Api/src/Vault.Cli -- status
dotnet run --project examples/Status
```

The [SDK example](examples/Status/Program.cs) reads the same status through the .NET client.

```csharp
using var vault = new Vault.Sdk.VaultClient("http://127.0.0.1:8080");
var status = await vault.System.GetSealStatusAsync();
Console.WriteLine($"Sealed = {status.Sealed}");
```

See the [CLI guide](docs/cli.md) for conditional writes and the [SDK guide](docs/sdk.md) for typed reads and AppRole login. An applied example lives in [examples/WebDemo](examples/WebDemo/README.md) (Russian): a document service backed by PostgreSQL that signs in through AppRole and connects to the database with the username and password from the `kv/demo/database` secret. Compose starts PostgreSQL for it, and `prepare-demo.sh` creates its policies, AppRole and secret. The CLI executable shares its name with other tools. Use an explicit path and keep credentials separate.

## Architecture and limits

```mermaid
flowchart LR
    Browser[Web console] --> API[ASP.NET Core]
    CLI --> SDK[.NET SDK]
    App[Application] --> SDK
    SDK --> API
    API --> DB[(SQLite)]
```

One process holds the unsealed key in memory. Secret values are encrypted, while paths, permissions and audit metadata remain visible in SQLite. Protect the database and backups. There is no cluster failover. If a write response is lost, check the version history before retrying.

[Russian user guide: console, API, CLI and SDK](docs/guide/README.md) · [Architecture](docs/architecture.md) · [Operator guide and recovery](src/Vault.Api/README.md) · [Console](src/Vault.Web/README.md) · [Threat model](docs/threat-model.md)

## Tests

With dependencies installed, run the following from the repository root. Browser tests require Chrome or Chromium. Set `BROWSER_EXECUTABLE` for a custom path.

```sh
dotnet build src/Vault.Api/Vault.Api.slnx
dotnet test src/Vault.Api/Vault.Api.slnx
npm --prefix src/Vault.Web test
npm --prefix src/Vault.Web run test:e2e
```

The [CLI smoke test](docs/cli.md#сквозная-проверка) uses Python 3 and a locally installed tool.

## Make targets

The root `Makefile` wraps every workflow from this guide. Run `make` (or `make help`) to see all targets.

```sh
make deps         # dotnet restore and npm ci
make build        # .NET solution and web console (dist/)
make run          # build console into wwwroot and serve API + console at http://localhost:5010
make test         # quick checks: dotnet test and console unit tests
make test-all     # plus browser e2e and the CLI smoke test
make bench        # SQLite KV latency benchmark
make compose-up   # Docker Compose build and start at http://127.0.0.1:8080
```

Other targets — `run-api`, `web-dev`, `web-preview`, `publish`, `build-backend`, `compose-down`, `compose-tokens`, `compose-logs`, `test-dotnet`, `test-web`, `test-e2e`, `test-cli`, `cli`, `cli-install`, `sdk-pack`, `example-status`, `demo-setup`, `demo`, `clean`, `distclean` — are described in `make help`. `VAULT_ADDR`, `VAULT_TOKEN`, `VAULT_ROLE_ID`, `VAULT_SECRET_ID`, `BROWSER_EXECUTABLE`, `ARGS`, `BENCH_ARGS` and `CONFIG` can be passed from the environment or as make variables, for example `make cli ARGS="status"` or `make test CONFIG=Release`.

## Research and next steps

The thesis examines how a single-node design affects access control, recovery and KV performance. Current [SQLite measurements](docs/benchmarks/vault-sqlite.md) cover one client. The [research plan](docs/research/README.md) describes concurrent workloads and recovery timing. Detailed guides and research notes are in Russian.

## License

[MIT](LICENSE)
