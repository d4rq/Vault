"""Measure Vault API requests against a disposable SQLite database."""
import argparse
import http.client
import json
import os
from pathlib import Path
import socket
import sqlite3
import statistics
import subprocess
import tempfile
import threading
import time


def measure(label, count, operation):
    samples = []
    for _ in range(count):
        start = time.perf_counter()
        elapsed = operation()
        samples.append(elapsed if elapsed is not None else (time.perf_counter() - start) * 1000)
    print(f"{label}: n={count} p50={statistics.median(samples):.2f} ms "
          f"p95={statistics.quantiles(samples, n=20, method='inclusive')[18]:.2f} ms", flush=True)


def run(dll, paged):
    with tempfile.TemporaryDirectory(prefix="vault-bench-") as directory:
        db = Path(directory) / "vault.db"
        bootstrap = Path(directory) / "bootstrap"
        with socket.socket() as sock:
            sock.bind(("127.0.0.1", 0))
            port = sock.getsockname()[1]
        env = dict(os.environ, ASPNETCORE_URLS=f"http://127.0.0.1:{port}",
                   ConnectionStrings__Vault=f"Data Source={db};Default Timeout=5",
                   Vault__BootstrapFile=str(bootstrap), Logging__LogLevel__Default="Warning")
        with (Path(directory) / "node.log").open("w+") as log:
            node = subprocess.Popen(["dotnet", str(dll)], cwd=directory, env=env, stdout=log, stderr=log)
            client = http.client.HTTPConnection("127.0.0.1", port, timeout=10)
            try:
                def request(method, path, body=None, token=None, expected=200, **headers):
                    if body is not None:
                        headers["Content-Type"] = "application/json"
                    if token:
                        headers["Authorization"] = "Bearer " + token
                    client.request(method, "/v1" + path, json.dumps(body) if body is not None else None, headers)
                    response = client.getresponse()
                    data = response.read()
                    if response.status != expected:
                        raise RuntimeError(f"{method} {path}: expected {expected}, got {response.status}")
                    return json.loads(data) if data else None

                for _ in range(100):
                    if node.poll() is not None:
                        log.seek(0)
                        raise RuntimeError(log.read())
                    try:
                        request("GET", "/sys/seal-status")
                        break
                    except ConnectionError:
                        client.close()
                        time.sleep(.05)
                else:
                    raise RuntimeError("API did not start")

                tokens = {}
                for line in bootstrap.read_text().splitlines():
                    label, value = line.split(": ", 1)
                    tokens[label.split(" (", 1)[0]] = value
                share = request("POST", "/sys/init", {"shares": 1, "threshold": 1},
                                **{"X-Vault-Bootstrap-Token": tokens["Vault bootstrap token"]})["unsealShares"][0]
                request("POST", "/sys/unseal", {"share": share})
                admin = request("POST", "/sys/bootstrap-admin", expected=201,
                                **{"X-Vault-Admin-Bootstrap-Token": tokens["Vault admin bootstrap token"]})["token"]
                user = request("POST", "/sys/users/reader", token=admin, expected=201)["token"]
                request("POST", "/sys/roles/reader", token=admin, expected=201)
                rules = [{"path": f"kv/team{i:03d}/*", "capabilities": ["read"]} for i in range(0, 100, 2)]
                rules += [{"path": f"kv/team{i:03d}/missing{j:02d}", "capabilities": ["read"]}
                          for i in range(100) for j in range(2)]
                rules += [{"path": "kv", "capabilities": ["list"]},
                          {"path": "kv/hot/key", "capabilities": ["read"]},
                          {"path": "kv/measured/value", "capabilities": ["read"]}]
                # The API caps rules per policy. Bind every policy to the same reader role.
                for i in range(0, len(rules), 32):
                    name = f"reader{i}"
                    request("PUT", f"/sys/policies/{name}", {"rules": rules[i:i + 32]}, admin, 204)
                    request("PUT", f"/sys/roles/reader/policies/{name}", token=admin, expected=204)
                request("PUT", "/sys/subjects/user/reader/roles/reader", token=admin, expected=204)
                request("POST", "/secrets/kv/measured/value", {"data": {"text": "synthetic"}}, admin, 201)

                def row(key, version, deleted=False):
                    stamp = "2026-01-01 00:00:00+00:00"
                    return key, version, bytes(160), stamp, stamp if deleted else None

                with sqlite3.connect(db) as seed:
                    seed.execute("PRAGMA journal_mode=WAL")
                    seed.executemany("INSERT INTO KvSecretVersions (Path,Version,Ciphertext,CreatedAt,DeletedAt) VALUES (?,?,?,?,?)",
                                     (row(f"team{i:03d}/item{j:03d}", v, v == 15 and j % 10 == 0)
                                      for i in range(100) for j in range(200) for v in range(1, 16)))
                    seed.executemany("INSERT INTO KvSecretVersions (Path,Version,Ciphertext,CreatedAt,DeletedAt) VALUES (?,?,?,?,?)",
                                     (row("hot/key", v) for v in range(1, 5001)))
                    if seed.execute("SELECT 1 FROM sqlite_master WHERE name='KvCurrentVersions'").fetchone():
                        seed.execute("""INSERT OR REPLACE INTO KvCurrentVersions (Path, Version)
                                        SELECT Path, MAX(Version) FROM KvSecretVersions GROUP BY Path""")
                    seed.execute("ANALYZE")

                scenarios = [
                    ("LIST root", "LIST", "/secrets/kv"),
                    ("browse root", "GET", "/secrets/kv?browse=true"),
                    ("browse team", "GET", "/secrets/kv/team000?browse=true"),
                    ("history 15", "GET", "/secret-versions/kv/team000/item001"),
                    ("history 5000", "GET", "/secret-versions/kv/hot/key"),
                    ("protected read", "GET", "/secrets/kv/measured/value"),
                ]
                if paged:
                    scenarios.append(("history 100/5000", "GET", "/secret-versions/kv/hot/key?limit=100"))
                for label, method, path in scenarios:
                    for _ in range(3):
                        request(method, path, token=user)
                    def sample():
                        request(method, path, token=user)

                    measure(label, 30, sample)

                def contended_read():
                    acquired = threading.Event()

                    def writer():
                        with sqlite3.connect(db) as owner:
                            owner.execute("BEGIN IMMEDIATE")
                            acquired.set()
                            time.sleep(.075)

                    thread = threading.Thread(target=writer)
                    thread.start()
                    try:
                        if not acquired.wait(5):
                            raise RuntimeError("writer did not acquire the reservation")
                        start = time.perf_counter()
                        request("GET", "/secrets/kv/measured/value", token=user)
                        return (time.perf_counter() - start) * 1000
                    finally:
                        thread.join()

                measure("protected read, writer holds reservation for 75 ms", 30, contended_read)
            finally:
                client.close()
                node.terminate()
                node.wait(timeout=10)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("dll", type=lambda path: Path(path).resolve())
    parser.add_argument("--paged", action="store_true")
    args = parser.parse_args()
    run(args.dll, args.paged)
