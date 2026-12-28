"""Measure one running E01 container: python tests/Deployment/container_check.py NAME BASE_URL."""
import http.client
import json
import re
import statistics
import subprocess
import sys
import threading
import time
from urllib.parse import urlsplit


name, base_url = sys.argv[1:]
url = urlsplit(base_url)
conn = http.client.HTTPConnection(url.hostname, url.port, timeout=10)
people = ["Hùng", "Lan", "Minh", "An"]
example = {
    "hostId": "h",
    "members": [dict(id=i, name=n) for i, n in zip("hlma", people)],
    "expenses": [
        dict(id=str(i), label=label, amountVnd=amount, participantIds=list(ids))
        for i, (label, amount, ids) in enumerate([
            ("Ăn trưa", 600000, "hlma"), ("Karaoke", 360000, "hlm"), ("Kem", 80000, "lm")
        ])
    ],
}
expected = {
    "totalVnd": 1040000, "collectVnd": 770000, "hostRemainderVnd": 0,
    "members": [dict(id=i, participationVnd=v, costVnd=v) for i, v in zip("hlma", [270000, 310000, 310000, 150000])],
    "splits": [dict(expenseId=str(i), eachVnd=v, remainderVnd=0) for i, v in enumerate([150000, 120000, 40000])],
}
for path in ["/healthz", "/"]:
    conn.request("GET", path)
    response = conn.getresponse()
    assert response.status == 200
    response.read()

samples = []
proc = subprocess.Popen(["docker", "stats", "--format", "{{.CPUPerc}}|{{.MemUsage}}", name],
                        stdout=subprocess.PIPE, text=True)


def read_stats():
    for row in proc.stdout:
        clean = re.sub(r"\x1b\[[0-9;]*[A-Za-z]", "", row.strip())
        if "|" not in clean:
            continue
        cpu, memory = clean.split("|")
        used = memory.split("/")[0].strip()
        samples.append((time.monotonic(), float(cpu.rstrip("%")), used))


reader = threading.Thread(target=read_stats)
reader.start()
try:
    time.sleep(60)
    active = time.monotonic()
    times = []
    payload = json.dumps(example).encode()
    for _ in range(100):
        start = time.perf_counter()
        conn.request("POST", "/api/bills/calculate", payload, {"Content-Type": "application/json"})
        response = conn.getresponse()
        assert response.status == 200 and json.load(response) == expected
        times.append((time.perf_counter() - start) * 1000)
        time.sleep(.05)  # Space submissions across multiple docker stats samples.
    for phase, rows in [("idle", [r for r in samples if r[0] < active]),
                        ("active", [r for r in samples if r[0] >= active])]:
        assert rows
        print(phase, "samples", len(rows), "CPU %", [min(r[1] for r in rows), max(r[1] for r in rows)],
              "memory", sorted({r[2] for r in rows}))
    print("100 verified responses; milliseconds (median, p95, max):",
          [round(v, 2) for v in (statistics.median(times), sorted(times)[94], max(times))])
finally:
    conn.close()
    proc.terminate()
    reader.join()
