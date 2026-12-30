# Campuchia

Campuchia is a Vietnamese bill-sharing app. The host records expenses in VND, chooses who shared each one and can publish the current bill at a permanent event link.

Start with the [product rules and worked bill](document/spec-v1.0.md), then read the [technical design](document/solution.md) and [known issues and technical debt](document/solution.md#known-issues-and-technical-debt). For production, follow the [Synology deployment runbook](document/deploy-synology.md).

## Code map

[Program.cs](src/Campuchia/Program.cs) shows startup order and route groups. [App configuration](src/Campuchia/Configuration) covers storage, logging, request limits and the trusted proxy. Each feature keeps its service registrations and settings in its own `Configuration/` folder when needed.

| Workflow | Start here |
| --- | --- |
| Sign in and protect host routes | [Host access](src/Campuchia/Features/HostAccess) handles Google sign-in, sessions and CSRF validation for writes. |
| Calculate a bill | [Bills](src/Campuchia/Features/Bills) contains bill inputs, validation and the split calculation. |
| Manage an event | [Events](src/Campuchia/Features/Events) handles drafts, lifecycle changes, corrections and the activity journal. |
| Share a bill | [Sharing](src/Campuchia/Features/Events/Sharing) serves the public friend view and streams updates. |
| Collect or record a payment | [Payments](src/Campuchia/Features/Events/Payments) issues VietQRs and applies manual payments, refunds and bank transfers to the event. |
| Set up and receive bank transfers | [Receiving](src/Campuchia/Features/Receiving) verifies the receiving account. Its [SePay integration](src/Campuchia/Features/Receiving/SePay) passes incoming transfers from webhooks and reconciliation to event payments. |

The [SQLite schema](src/Database/Schema.sql) and [schema reference](document/database-schema.md) describe the stored data. The [test projects](tests) follow the same feature groups and share bill fixtures. See [Run the checks](#run-the-checks) for the test commands.

### Browser UI

| Folder in [wwwroot](src/Campuchia/wwwroot) | What lives here |
| --- | --- |
| [host](src/Campuchia/wwwroot/host) | The signed-in editor, manual payments and receiving settings. Start with `index.html` and `editor.js`. |
| [guest](src/Campuchia/wwwroot/guest) | The shared bill page and live updates. Start with `shared.html` and `shared.js`. |
| [common](src/Campuchia/wwwroot/common) | Styles, icons, bill breakdowns, friend views and QR controls used by both pages. |
| [pages](src/Campuchia/wwwroot/pages) | About, privacy and terms pages. |
| [images](src/Campuchia/wwwroot/images) | Brand artwork, favicons and the event illustration. |

Register public files in [AssetEndpoints](src/Campuchia/Infrastructure/Http/AssetEndpoints.cs). [HostEndpoints](src/Campuchia/Features/HostAccess/HostEndpoints.cs) checks the session before serving the editor. [SharingEndpoints](src/Campuchia/Features/Events/Sharing/SharingEndpoints.cs) checks the event code before serving the guest page.

## Build and run locally

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Open [Campuchia.slnx](Campuchia.slnx) in Visual Studio or run the following PowerShell commands from the repository root. The solution build restores NuGet packages and builds the app and both test projects. ASP.NET Core serves the browser files and creates the database on startup.

```powershell
dotnet dev-certs https --trust
dotnet build Campuchia.slnx -c Debug
dotnet run --project src/Campuchia/Campuchia.csproj --no-build --no-launch-profile -- --urls "https://localhost:56241;http://localhost:56242"
```

Open [Campuchia](https://localhost:56241/) over HTTPS. The first command trusts the local development certificate and normally needs to run only once. Use **Ctrl+C** to stop the server. After editing code, repeat the build and run commands.

You can check startup before setting up Google. In a second PowerShell window, the following command should print `200`.

```powershell
(Invoke-WebRequest http://localhost:56242/healthz -UseBasicParsing).StatusCode
```

## Enable Google sign-in

The host editor admits one verified Google email address. If you see **Chưa cấu hình đăng nhập Google**, complete both settings below. The [automated checks](#run-the-checks) run without Google credentials.

1. Create a Google OAuth client of type **Web application**. Register the exact values below. [Google setup guide](https://developers.google.com/identity/gsi/web/guides/get-google-api-clientid)

   | Google setting | Local value |
   | --- | --- |
   | Authorized JavaScript origin | `https://localhost:56241` |
   | Authorized redirect URI | `https://localhost:56241/auth/google` |

2. Open [src/Campuchia/appsettings.json](src/Campuchia/appsettings.json). Enter your web client ID and the primary Gmail address shown on your Google account. Keep your personal values local.

   ```json
   {
     "Google": {
       "ClientId": "YOUR_CLIENT_ID.apps.googleusercontent.com",
       "AllowedEmail": "your.address@gmail.com"
     }
   }
   ```

3. Reload [Sign in](https://localhost:56241/sign-in) and choose that account. The email comparison ignores case and keeps dots and plus tags significant. Google supplies its stable account identifier (`sub`) automatically, so signing in with the same account reopens its existing drafts.

Both Google settings can come directly from the JSON file. ASP.NET Core gives environment variables precedence. If you previously set `Google__ClientId` or `Google__AllowedEmail`, clear the override and restart the app to use the file value.

Choose **Sự kiện → Tạo sự kiện**. Campuchia uses your Google profile name for the host of each new draft. The local database is `src/Campuchia/App_Data/campuchia.db`. To use another directory, set the top-level `DataDirectory` property in `appsettings.json` to its absolute path and restart the app.

See the [database schema reference](document/database-schema.md) for tables, relationships and payment retry behavior.

## Test SePay webhooks locally

Campuchia uses SePay Test mode and the CLI to deliver signed sandbox transactions to localhost. No deployment, public URL or real transfer is needed. See the [receiving verification](document/solution.md#receiving-verification).

### One-time setup

1. Install the [official SePay CLI](https://developer.sepay.vn/en/agents/cli/cai-dat) if needed. On Windows with Node.js and npm, run `npm install -g sepay-cli`. Open a new PowerShell window, check `sepay --version`, then run `sepay login` and approve the browser sign-in. Sandbox work needs no production permissions. Use `sepay auth status` to check the selected profile.
2. In [my.sepay.vn](https://my.sepay.vn), turn on **Test mode** for the same company. Create or select a personal TPBank sandbox account. In Test mode, create an **API Access** token.
3. Create or select an active Test mode webhook for incoming transfers on that account. Select **Nhận qua SePay CLI**, JSON and HMAC-SHA256. Use a dedicated diagnostic webhook with payment-code filters off. Save the sandbox recipient, API token and separate signing secret under **Tài khoản → Tài khoản nhận tiền → Thử nghiệm**. Keep secrets out of commands, logs and Git. [SePay webhook setup](https://developer.sepay.vn/en/tien-ich-khac/test-mode/tao-webhook)
4. Copy the listener command SePay shows after saving the webhook. It looks like this, with your own GUID in place of `<webhook-xid>`.

   ```powershell
   sepay webhook listen --webhook <webhook-xid> --forward localhost:3000
   ```

The GUID after `--webhook` is the **webhook ID (xid)** assigned by SePay. Keep it when editing the command. If you recreate the webhook, copy its new ID. Simulation uses a separate **bank account xid** for the account selected on that webhook. Find both in the ID columns of these lists.

```powershell
sepay webhook list --env sandbox
sepay bank-account list --env sandbox
```

### Forward a signed test notification

**Terminal 1** · Run Campuchia with the [development launch profile](src/Campuchia/Properties/launchSettings.json) after [trusting the HTTPS certificate](#build-and-run-locally).

```powershell
dotnet run --project src/Campuchia/Campuchia.csproj --launch-profile Campuchia
```

**Terminal 2** · In the copied command, keep your webhook GUID, replace `localhost:3000` with the full HTTPS endpoint below and select the sandbox explicitly. Replace all angle-bracket placeholders before running.

```powershell
sepay webhook listen --webhook <webhook-xid> --forward https://localhost:56241/api/webhooks/sepay/test --env sandbox
```

Wait for the [listener](https://developer.sepay.vn/en/agents/cli/webhook-listen) to report the HTTPS target. A bare `localhost:56241` defaults to HTTP, but 56241 serves HTTPS. Keep one listener running. Stop it with **Ctrl+C** when done. The forwarding address belongs in the CLI only.

If forwarding returns HTTP 401, check the Campuchia console for `SePay webhook returned HTTP 401` and its reason code. For `callback_target_unconfigured`, use the **Campuchia** development launch profile and check that any callback origin override is valid. For `signing_headers_missing_or_duplicate`, check that the sandbox webhook uses **HMAC-SHA256**. For `signature_mismatch`, compare the saved Test webhook signing secret with the exact sandbox webhook selected by `--webhook`. For `timestamp_outside_window`, check the local clock and send a fresh simulation.

### Find the application logs

Campuchia keeps console output and writes one JSON object per line in `App_Data/logs/campuchia-YYYY-MM-DD.jsonl` under the app directory. If you set `DataDirectory`, look in its `logs` subdirectory. Files use UTC dates and appear when the first matching event is logged.

Set `Logging:File:MinimumLevel` in `appsettings.json` to control the file threshold. It defaults to `Warning`, which includes warnings, errors and critical events. Use `None` to disable the file. Console filtering is independent. ASP.NET Core diagnostics in the file also have a minimum of `Warning`.

**Terminal 3** · In Campuchia run **Kiểm tra tài khoản**, then **Kiểm tra SePay**. While delivery is pending, substitute the sandbox bank account xid and the current 12-character code from **Sao chép mã thử**.

```powershell
sepay sandbox simulate payment_in --bank-account <bank-account-xid> --amount 1000 --override "content=<current-probe-code>" --env sandbox
```

Use `--override` to set the complete transfer memo. Campuchia checks the signed memo against the current probe even when SePay leaves `code` blank. The `--code` option pre-fills the result and accepts only ten characters. Expect HTTP 200 in the listener and **Đã nhận và xác thực** for the current attempt in Campuchia. An unrelated notification can also receive 200. No bill should change. If nothing arrives, check the company, webhook ID, selected account and webhook filters. For 401, check the Test webhook signing secret and system clock. Retry with a fresh probe code.

SePay can also extract `code` from the memo. In my.sepay.vn, open **Cấu hình Công ty → Cấu hình chung → Cấu trúc mã thanh toán**. Enable **Nhận diện mã thanh toán** and create an active template with prefix `CPC`, minimum and maximum suffix length 9, and character type **Số và chữ**. This is optional for the delivery diagnostic. [SePay payment code settings](https://developer.sepay.vn/en/sepay-webhooks/cau-hinh-ma-thanh-toan)

**Kiểm tra tài khoản** reads the account list using the Test mode API token and compares the saved recipient. Use the number and beneficiary name displayed for the personal TPBank account in Test mode, including leading zeros and the spelling SePay provides. **Nhận thông báo thử** verifies a signed callback and can succeed independently of account lookup. [Test mode bank accounts](https://developer.sepay.vn/en/tien-ich-khac/test-mode/tai-khoan-ngan-hang) · [Test mode API Access](https://developer.sepay.vn/en/tien-ich-khac/test-mode/api-access)

### Automated testing strategy

The default test suite runs offline with simulated API responses and locally signed webhook fixtures. To run the SePay sandbox test, complete the one-time setup and trust the development HTTPS certificate. Use an authorized CLI profile for the sandbox company. Stop any manual listener for the test webhook before running.

Provide these variables to the test process. Supply values through your local secret manager or CI secret settings.

| Variable | Value |
| --- | --- |
| `CAMP_SP_SANDBOX_WEBHOOK_XID` | GUID from the sandbox listener command |
| `CAMP_SP_SANDBOX_ACCOUNT_XID` | Sandbox bank account GUID |
| `CAMP_SP_SANDBOX_ACCOUNT_NUMBER` | Exact sandbox account number, including leading zeros |
| `CAMP_SP_SANDBOX_BENEFICIARY` | Beneficiary name shown in SePay Test mode |
| `CAMP_SP_SANDBOX_API_TOKEN` | Test mode API token |
| `CAMP_SP_SANDBOX_WEBHOOK_SECRET` | The selected webhook's Test mode HMAC secret |

```powershell
$env:CAMP_SP_SANDBOX_RUN = '1'
try {
    dotnet test tests/Campuchia.IntegrationTests --filter FullyQualifiedName~SePaySandboxTests
} finally {
    Remove-Item Env:CAMP_SP_SANDBOX_RUN
}
```

The test starts a fresh HTTPS host and CLI listener, simulates one transfer and asserts that the current attempt is verified without creating an event or payment. The initial CLI sign-in and reauthorization if access is revoked require a person. Verify direct HTTPS delivery separately after deployment. [Sandbox test](tests/Campuchia.IntegrationTests/Receiving/SePaySandboxTests.cs) · [SePay CLI authentication](https://developer.sepay.vn/en/agents/cli/xac-thuc)

### Open individual Test VietQRs

Configure a dedicated mock TPBank recipient in SePay Test mode. Complete the recipient, API and signed delivery checks before sharing an event with an outstanding payment. The public page opens with **Mã QR** beside every payable balance. If verification lapses, the same link becomes available again once every payable balance has a valid request. The download carries the Test warning. [Payment request lifecycle](document/solution.md#request-identity)

For the offline two-viewer browser check, start the fixture in one terminal and run the Python check in another.

```powershell
dotnet run --project tests/Campuchia.IntegrationTests -c Release -- --serve-qr
```

```powershell
python tests/Browser/browser_check.py --qr-only
```

Install Pillow and zxing-cpp in the browser test environment and add `--decode-qr` to decode the downloaded image independently of Campuchia.

### Test automatic payment confirmation and recovery

With the Test account verified, publish a bill and open a friend's QR to create its request. Use SePay Test mode to simulate one incoming transfer for the exact amount and message. To exercise recovery, stop Campuchia and its local Test listener after issuing the QR, simulate the transfer and restart Campuchia against the same database. The startup scan should confirm the payment with the original bank time. Check **Lịch sử hoạt động** on the event and **Đối soát giao dịch** under **Tài khoản**.

The server checks again every 15 minutes and saves each run in SQLite. Set `SePay:ReconciliationLookbackHours` in configuration to change the hard cutoff from 24 hours. Older transfers can be verified and recorded manually by the host. Use **Hoàn tất sự kiện** to stop collection and **Mở lại sự kiện** to resume it with fresh QR requests. See the [recovery rules](document/solution.md#reconciliation).

### Configure a deployed receiving endpoint

Set `SePay__PublicOrigin` to the app's public HTTPS origin. If a reverse proxy terminates TLS, set `SePay__TrustedProxy` to its IP address and configure the proxy to set `X-Forwarded-Proto`. Use the resulting settings URL for a dedicated diagnostic webhook.

For deployed credential storage, set `SePay__KeyDirectory` to a persistent, access-restricted directory separate from SQLite, `SePay__KeyCertificate` to the path of a mounted PKCS#12 certificate and `SePay__KeyCertificatePassword` through deployment secrets. Keep the certificate, keys and database outside the container image. Preserve old certificates when rotating keys and configure their paths under `SePay:PreviousKeyCertificates`. On Windows in Development the app can protect local keys with DPAPI.

### Troubleshoot account verification

Look in the Campuchia server console or the deployment's application logs. For Docker, use `docker logs <container>`. Filter for `Campuchia.SePay` and `Campuchia.Receiving`. The entries show the environment, an internal reason, and a trace ID. Account-list HTTP errors include the provider status and page. Completed checks include the check name, result and attempt ID. Use the trace ID to connect those entries.

The logs omit provider response bodies, exception messages, account numbers, beneficiary names, API tokens and webhook secrets. If a provider response has an unexpected format, use a sanitized account-list response for diagnosis. Preserve JSON types, field names, enum values and pagination, and replace private values before sharing.

## Run the checks

Run both xUnit projects from the repository root, or open **Test → Test Explorer** in Visual Studio and choose **Run All**.

```powershell
dotnet test Campuchia.slnx
```

To run a single suite, use the corresponding command.

| Project | Coverage | Command |
| --- | --- | --- |
| [Campuchia.UnitTests](tests/Campuchia.UnitTests) | Calculation, rounding and validation | `dotnet test tests/Campuchia.UnitTests` |
| [Campuchia.IntegrationTests](tests/Campuchia.IntegrationTests) | HTTP contracts, authentication, SQLite persistence, retries and account isolation | `dotnet test tests/Campuchia.IntegrationTests` |

The integration suite starts its own HTTPS server on a free loopback port with a temporary database and test identities. It runs independently of the local app.

### Browser checks

These checks use Python, Playwright and an installed Edge browser. The C# test server listens at `https://127.0.0.1:50679` and uses two test identities and a fresh SQLite database for each launch.

In one terminal, start the test server from the repository root.

```powershell
dotnet run --project tests/Campuchia.IntegrationTests -c Release -- --serve-drafts
```

Once it is listening, run the following in another terminal. Install Playwright once per Python environment.

```powershell
python -m pip install playwright
python tests/Browser/browser_check.py
```

For installed Chrome, use `python tests/Browser/browser_check.py --channel chrome`. Stop the test server with **Ctrl+C** and restart it before repeating the suite.

The fixture uses simulated identities. Verify [Google sign-in](#enable-google-sign-in) separately with the configured host and an unlisted account.
