"""Exercise an installed vault command with an isolated Kestrel process and database."""

from http.server import BaseHTTPRequestHandler, HTTPServer
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
from threading import Thread
import time


def scenario(executable, address, directory):
    env = dict(os.environ, VAULT_ADDR=address, VAULT_TOKEN="")

    def run(command, stdin="", expected=0, token=None):
        result = subprocess.run(
            [executable, *command.split(), "--json"],
            env=env if token is None else dict(env, VAULT_TOKEN=token),
            input=stdin, text=True, capture_output=True, timeout=15,
        )
        if result.returncode != expected:
            raise RuntimeError(f"{command} returned {result.returncode}, expected {expected}")
        if expected:
            assert not result.stdout
            problem = json.loads(result.stderr)
            assert problem["exitCode"] == expected
            return problem
        assert not result.stderr
        return json.loads(result.stdout)

    init_token, admin_token = [line.split()[-1] for line in (directory / "bootstrap").read_text().splitlines()]
    assert not run("status")["initialized"]
    shares = run("init --shares 3 --threshold 2", init_token)["unsealShares"]
    for share in shares[:2]:
        run("unseal", share)
    assert run("ready")["ready"]
    env["VAULT_TOKEN"] = run("bootstrap-admin", admin_token)["token"]
    assert run("login")["administrator"]
    key = "team/nested/item"
    payload = '{"number":9007199254740993}'
    assert run(f"kv put {key} - --cas 0", payload)["version"] == 1
    assert run(f"kv put {key} - --cas 1", payload)["version"] == 2
    conflict = run(f"kv update {key} - --cas 1", payload, 6)
    assert conflict["type"] == "urn:vault-api:problem:cas-mismatch"
    run(f"kv destroy {key}", expected=2)
    assert run(f"kv history {key} --limit 1")["nextBefore"] == "2"
    assert run("kv list team/") == ["nested/"]
    run("user create alice")
    password = "  fixture password with spaces  "
    run("user password alice", password)
    user = run("login -method=userpass -username=alice", password, token="")["token"]
    run(f"kv get {key}", expected=4, token=user)
    role = run("approle create worker")["roleId"]
    secret = run("approle secret-id worker")["secretId"]
    run("policy write reader -", '{"rules":[{"path":"kv/team/*","capabilities":["read"]}]}')
    run("role create team")
    run("role bind-policy team reader")
    run("role bind-subject team approle/worker")
    credentials = role + "\n" + secret
    worker = run("login --method approle", credentials, token="")["token"]
    run("login --method approle", credentials, 3, token="")
    assert run(f"kv get {key}", token=worker)["data"]["number"] == 9007199254740993
    run("approle disable worker")
    run(f"kv get {key}", expected=3, token=worker)
    assert run("audit list --subject approle/worker --from 2000-01-01T00:00:00Z")["events"]
    run("seal")
    run(f"kv get {key}", expected=7)


def check_diagnostics(executable):
    known = "urn:vault-api:problem:cas-mismatch"
    marker = "unexpected-response-content"

    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            self.send_response(409)
            self.send_header("Content-Type", "application/problem+json")
            self.end_headers()
            self.wfile.write(json.dumps({"type": self.server.problem, "detail": marker}).encode())

        def log_message(self, *args):
            pass

    with HTTPServer(("127.0.0.1", 0), Handler) as server:
        env = dict(os.environ, VAULT_ADDR=f"http://127.0.0.1:{server.server_port}", VAULT_TOKEN="")
        thread = Thread(target=server.serve_forever)
        thread.start()
        try:
            for server.problem in (known, known + "-" + marker):
                for flags in ([], ["--json"]):
                    result = subprocess.run([executable, "status", *flags], env=env,
                                            capture_output=True, text=True, timeout=15)
                    assert result.returncode == 6 and not result.stdout
                    assert marker not in result.stderr
                    if flags:
                        problem = json.loads(result.stderr)
                        assert problem["status"] == 409
                        assert problem["type"] == (known if server.problem == known else None)
                    elif server.problem == known:
                        assert known in result.stderr
                    else:
                        assert "HTTP 409" in result.stderr
        finally:
            server.shutdown()
            thread.join()


def main():
    if not __debug__:
        raise RuntimeError("Run this smoke test without Python optimization")
    api = Path(__file__).resolve().parents[2] / "src/Vault.Api.Web/bin/Debug/net10.0/Vault.Api.Web.dll"
    executable = sys.argv[1]
    check_diagnostics(executable)
    with tempfile.TemporaryDirectory() as temp:
        directory = Path(temp)
        env = dict(os.environ, ConnectionStrings__Vault="Data Source=vault.db;Pooling=False",
                   Vault__BootstrapFile=str(directory / "bootstrap"), Logging__LogLevel__Default="Information")
        log = directory / "startup.log"
        with log.open("wb") as stream:
            server = subprocess.Popen(
                ["dotnet", str(api), "--urls", "http://127.0.0.1:0"],
                cwd=temp, env=env, stdout=stream, stderr=subprocess.STDOUT,
            )
            try:
                deadline = time.monotonic() + 25
                while server.poll() is None and time.monotonic() < deadline:
                    match = re.search(r"Now listening on: (http://127\.0\.0\.1:\d+)", log.read_text())
                    if match:
                        scenario(executable, match[1], directory)
                        print("PASS: CLI bootstrap, KV, CAS, ACL, Userpass, AppRole, audit and exit codes")
                        return
                    time.sleep(0.1)
                raise RuntimeError("Temporary Vault API failed to start")
            finally:
                server.terminate()
                server.wait(timeout=15)


if __name__ == "__main__":
    main()
