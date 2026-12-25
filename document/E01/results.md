# E01 acceptance results

## Calculation, API and browser

The Release build passed the calculation cases in [the acceptance checklist](acceptance.md). The HTTP suite sent the same cases to the container and compared every returned field to the pure C# result. Lunch, karaoke and ice cream totaled 1.040.000 ₫, with 770.000 ₫ to collect. Two separate 100.001 ₫ receipts for three friends produced 4 ₫ of host rounding and 199.998 ₫ to collect.

The checks covered normalized names, invalid IDs and selections, whole-VND amounts, malformed JSON, repeated requests, the JavaScript exact-integer ceiling, and the 256 KiB limit with both fixed-length and chunked bodies. Errors preserved the accepted bill.

Edge 159 ran the Vietnamese editor cases at 360 × 740. The checks exercised the local preview, member additions after expenses, expanded breakdowns, edits, cancellation, confirmed deletion, double submission, keyboard entry and focus, independent tabs and reload. After a response was lost, the open tab retained the form and retried the identical candidate across a container restart. Both calculations returned identical results. The tab made zero requests during a 60-second idle observation. A separate visual check at 360 px used a 48-character accented name and a 999.999.999.999 ₫ expense.

## Linux container measurements

The Windows amd64 host ran Docker Desktop with a Linux amd64 engine. The Release image `campuchia:e01` (ID `123fec51964f`) used ASP.NET Core 10.0.16, UID 1654, port 8080 and zero mounted volumes. The editor and health endpoint both returned HTTP 200.

Each trial sampled Docker stats for 60 seconds at idle, then sent 100 sequential three-expense requests over a reused loopback connection with a 50 ms pause between requests. All 300 responses matched the complete expected breakdown. CPU percentages use Docker's scale of 100% per logical core. Memory and CPU peaks are observed samples. Latencies include reading and verifying the response and exclude the pause.

| CPU quota | RAM limit | Idle CPU range | Idle RAM range (MiB) | Active peak CPU | Active peak RAM (MiB) | Median / p95 / max (ms) |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 0.50 | 128 MiB | 0.01–3.18% | 21.31–22.45 | 10.92% | 26.66 | 1.17 / 1.72 / 2.73 |
| 0.25 | 128 MiB | 0.01–1.80% | 19.76–20.95 | 4.15% | 22.02 | 1.16 / 1.52 / 2.13 |
| 0.25 | 64 MiB | 0.01–2.03% | 19.29–20.99 | 3.58% | 22.39 | 1.16 / 1.61 / 2.31 |

Use **0.25 CPU and 64 MiB** for this local workload, the smallest tested configuration. It had about 42 MiB above the observed active peak, completed the browser and restart checks, and recorded zero memory-limit or OOM events. All three containers had zero automatic restarts. Logs contained only application startup and shutdown messages. The trials cover one interactive bill on this host.

## Reproduce locally at the E01 revision

These commands describe the original E01 test environment. For the current xUnit and browser suites, follow the [README](../../README.md#run-the-checks).

Run from the repository root. The editor is available at [localhost:8080](http://127.0.0.1:8080).

```powershell
docker build -t campuchia:e01 .
docker run -d --name campuchia-e01 -p 127.0.0.1:8080:8080 --cpus=0.25 --memory=64m campuchia:e01
dotnet run --project tests/Checks -c Release -- http://127.0.0.1:8080
python tests/browser_check.py http://127.0.0.1:8080 --restart campuchia-e01 --idle
python tests/container_check.py campuchia-e01 http://127.0.0.1:8080
```

The C# suite uses the .NET 10 SDK. The browser check uses Python with Playwright and an installed Edge browser. Pass `--channel chrome` for installed Chrome. The resource check uses the Python standard library and Docker CLI. Keep the host port fixed when exercising restart and retry.
