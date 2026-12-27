# Deploy Campuchia to Synology NAS

Run Campuchia in Synology Container Manager. Cloudflare Tunnel serves the public HTTPS hostname and sends requests to a published port on the NAS's LAN address.

Replace `campuchia.example.com` and `/volume1/docker/campuchia` with your hostname and NAS path. Run **NAS** shell commands over SSH with a DSM administrator account.

## 1. Prepare the NAS and hostname

1. Install **Container Manager**, confirm DSM clock sync is enabled and run `uname -m` over SSH. Keep the result for the build.
2. Have a hostname in Cloudflare and a tunnel ready. The route is added in step 4. [Cloudflare Tunnel setup](https://developers.cloudflare.com/tunnel/get-started/)

## 2. Build and import a release image

Build the image on your Windows workstation and import it into Container Manager. You need Git, the .NET 10 SDK, and Docker Desktop with its Linux engine running. Commit the changes you want to release first, including the Dockerfile changes, so the image tag identifies the source commit.

| NAS `uname -m` | Build platform |
| --- | --- |
| `x86_64` | `linux/amd64` |
| `aarch64` | `linux/arm64` |

1. Open PowerShell and run the command for your NAS. The script checks the checkout, runs the tests, builds the image, and exports a `.tar` file. This can take several minutes. An ARM64 build needs an ARM64-capable Docker builder. [Docker multi-platform builds](https://docs.docker.com/build/building/multi-platform/)

   For an `x86_64` NAS, run the following.

   ```powershell
   cd C:\Development\le-quyen-campuchia
   .\scripts\build-release.ps1
   ```

   For an `aarch64` NAS, run the following instead.

   ```powershell
   cd C:\Development\le-quyen-campuchia
   .\scripts\build-release.ps1 -Platform linux/arm64
   ```

   If PowerShell blocks scripts, run `powershell -ExecutionPolicy Bypass -File .\scripts\build-release.ps1` from the repository root. Add `-Platform linux/arm64` for an ARM NAS. This setting applies only to that PowerShell process.

2. Check the displayed platform matches your NAS and record the image tag and numeric user for step 3. The current image uses UID `1654`. Sign in to DSM and open **Container Manager → Image → Action → Import → Add from file**. Upload the displayed `.tar` file and wait for the image and tag to appear. Keep the archive for recovery. [Synology image import](https://kb.synology.com/en-global/DSM/help/ContainerManager/docker_image)

## 3. Create the project

Use a local NAS volume and a fresh `data` directory for the first deployment. Keep the SQLite directory together so its database and any journal or WAL files survive replacement.

| NAS path under `/volume1/docker/campuchia` | Container path | Purpose |
| --- | --- | --- |
| `data/` | `/data` | Read/write SQLite data, including `campuchia.db` and its sidecar files |
| `logs/` | `/data/logs` | Read/write daily application JSON logs |
| `session/` | `/home/app/.aspnet/DataProtection-Keys` | Read/write keys for sign-in and antiforgery cookies |
| `config/appsettings.json` | `/app/appsettings.json` | Read-only app settings |
| `config/appsettings.Production.json` | `/app/appsettings.Production.json` | Optional read-only production overrides and secrets |
| `receiving-keys/` and `certificates/receiving.pfx` | See step 5 | SePay only. Keep both to preserve access to saved credentials |

On the **NAS**, create the directories and give the app's numeric UID access to its writable mounts. Substitute the UID from step 2 if it differs. Restrict the parent DSM shared folder to deployment and backup operators.

```sh
cd /volume1/docker
sudo mkdir -p campuchia/project campuchia/data campuchia/logs campuchia/session campuchia/config
sudo chown 1654 campuchia/data campuchia/logs campuchia/session
sudo chmod 0700 campuchia/data campuchia/logs campuchia/session campuchia/config
```

Save the following as `/volume1/docker/campuchia/config/appsettings.json`. Register `https://campuchia.example.com` as the Google Web application client's authorized JavaScript origin and `https://campuchia.example.com/auth/google` as its redirect URI. Enter the client ID and the host's verified primary Google email. If the OAuth app is in Testing, add the host as a test user where required. [Google setup guide](https://developers.google.com/identity/gsi/web/guides/get-google-api-clientid)

```json
{
  "Google": {
    "ClientId": "REPLACE_WITH_CLIENT_ID.apps.googleusercontent.com",
    "AllowedEmail": "owner@example.com"
  },
  "Logging": {
    "File": {
      "MinimumLevel": "Warning"
    }
  },
  "SePay": {
    "TrustedProxy": "192.168.0.2"
  }
}
```

Campuchia defaults to Production. Use the optional `appsettings.Production.json` for deployment secrets such as the receiving-certificate password. It overrides matching values from `appsettings.json`. ASP.NET Core loads these two filenames in Production, so put any existing deployable secrets in the production override. Set each mounted JSON file's owner to the image UID and mode to `0600`. Create each file before adding its bind mount. After editing either file on the NAS, recreate the container so it starts with the latest configuration. [ASP.NET Core configuration](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/configuration/?view=aspnetcore-10.0)

Set `SePay.TrustedProxy` to the connector's IP as seen by Campuchia. This setting applies to the entire app, including Google sign-in and the host session, even when SePay is disabled. The example assumes the connector runs on a separate LAN device at `192.168.0.2`. If the connector runs on the NAS or in another container, verify the observed IP using the HTTPS probe and troubleshooting steps below.

In **Container Manager → Project → Create**, name the project `campuchia`, choose `/volume1/docker/campuchia/project` and paste the YAML below. Substitute the imported image tag and replace `192.168.0.1` with the **NAS's LAN IP**. Uncomment the optional JSON bind only if the file exists. For an existing project, replace the YAML and redeploy it. [Synology project setup](https://kb.synology.com/en-global/DSM/help/ContainerManager/docker_project)

```yaml
services:
  app:
    image: campuchia:REPLACE_WITH_RELEASE_TAG
    restart: unless-stopped
    ports:
      - "192.168.0.1:18080:8080"
    volumes:
      - /volume1/docker/campuchia/data:/data
      - /volume1/docker/campuchia/logs:/data/logs
      - /volume1/docker/campuchia/session:/home/app/.aspnet/DataProtection-Keys
      - /volume1/docker/campuchia/config/appsettings.json:/app/appsettings.json:ro
      # - /volume1/docker/campuchia/config/appsettings.Production.json:/app/appsettings.Production.json:ro
```

Compose creates its default network and publishes NAS port `18080` to Campuchia's HTTP port `8080`. Keep `18080` on the LAN and leave router port forwarding disabled for it. [Docker port publishing](https://docs.docker.com/engine/network/port-publishing/)

Confirm the container is running and `data/campuchia.db` appears on the NAS. `Logging.File.MinimumLevel` in `appsettings.json` controls which entries Campuchia writes to the mounted `logs` directory. The directory can stay empty until an entry reaches that level. Container Manager captures console output separately using the NAS Docker logging defaults.

## 4. Route Cloudflare Tunnel and verify the release

From the device or network where `cloudflared` runs, check that `http://192.168.0.1:18080/healthz` returns HTTP 200. Use the actual NAS LAN IP and the host port from your Compose file.

For a new dashboard-managed connector, keep the tunnel token in a protected file and use `tunnel run --token-file /run/secrets/tunnel-token` with that file mounted read-only. Use a `cloudflared` version that supports `--token-file` and make the file readable by the connector's container user. [Cloudflare connector parameters](https://developers.cloudflare.com/tunnel/reference/run-parameters/)

In Cloudflare, open **Networking → Tunnels**, select your tunnel and add or edit the **Published application** route. Use hostname `campuchia.example.com` and service URL `http://192.168.0.1:18080`, with your NAS address. Cloudflare terminates public TLS and forwards the original scheme in `X-Forwarded-Proto`. Campuchia accepts that header from the IP in `SePay.TrustedProxy`. Keep the route reachable by signed-out guests and the SePay sender if you use shared links and direct webhooks. A hostname-wide Cloudflare Access login would block those clients. [Publish an application](https://developers.cloudflare.com/tunnel/get-started/#publish-an-application) · [Cloudflare request headers](https://developers.cloudflare.com/fundamentals/reference/http-headers/#x-forwarded-proto)

1. From an intended client network, run the checks below. Expect **200** for health and **415** for the webhook probe. The probe omits the JSON content type to verify that the request reached Campuchia and passed its HTTPS check without processing a transaction.

   ```sh
   curl -i https://campuchia.example.com/healthz
   curl -i -X POST https://campuchia.example.com/api/webhooks/sepay/test
   ```

2. Open `https://campuchia.example.com/` and sign in with the configured Google account. Create a disposable draft, save an edit, reload and check that it persisted.
3. Publish a test event with no outstanding payments and open its share link in a signed-out browser. Make an edit in the host browser and confirm the shared page refreshes through the tunnel via Server-Sent Events.
4. Recreate the container using the same image and mounts, then check the draft, share link and current host session again. On DSM versions with standalone `docker-compose`, substitute it for `docker compose`. During a maintenance window, confirm that both Campuchia and the connector recover after a NAS reboot.

   ```sh
   cd /volume1/docker/campuchia/project
   sudo docker compose -p campuchia up -d --force-recreate
   ```

## 5. Optional SePay setup

The host can use private events and manual payments before setting up SePay. To publish an event with outstanding payments, verify the recipient, API access and webhook delivery for the selected environment. Test issues labeled sandbox QRs. Live issues real-money VietQRs and can confirm matching transfers automatically. The Live release requires database definitions that allow both environments in `PaymentRequests`, `BankReceipts` and `ReconciliationRuns`. An existing Test-only database needs an explicit data plan before upgrading. [Database schema](database-schema.md) · [Release checks](EPICS.md#release-checks)

1. In a private folder on a machine with OpenSSL, run these commands to create a self-signed RSA certificate and package it with its private key as `receiving.pfx`. The first command prompts for a private-key passphrase. The second asks for that passphrase and then for a new PFX export password. Use the export password in step 3.

   ```sh
   openssl req -x509 -newkey rsa:3072 -sha256 -days 3650 -subj "/CN=Campuchia SePay Key Protection" -keyout receiving.key -out receiving.crt
   openssl pkcs12 -export -inkey receiving.key -in receiving.crt -out receiving.pfx
   openssl pkcs12 -in receiving.pfx -info -noout
   ```

   Copy only `receiving.pfx` to `/volume1/docker/campuchia/certificates/receiving.pfx`. Give the container's effective UID read access to the file and restrict access to it on the NAS. Create `/volume1/docker/campuchia/receiving-keys` and give that same UID write access. Keep an encrypted backup of the PFX and its password with the key ring. This certificate protects stored SePay credentials. Cloudflare continues to provide public HTTPS. [OpenSSL certificate command](https://docs.openssl.org/3.0/man1/openssl-req/) · [OpenSSL PKCS#12 command](https://docs.openssl.org/3.0/man1/openssl-pkcs12/)
2. Add `PublicOrigin` and the receiving key paths to the existing `SePay` section in `config/appsettings.json`. Keep your working `TrustedProxy` value. Set `PublicOrigin` to your public HTTPS scheme and hostname, for example `https://pay.phamhung.vn`. Leave the path out. Campuchia appends `/api/webhooks/sepay/test` or `/api/webhooks/sepay/live` and displays the result in the read-only webhook field.

   ```json
   "SePay": {
     "TrustedProxy": "192.168.0.2",
     "PublicOrigin": "https://campuchia.example.com",
     "KeyDirectory": "/receiving-keys",
     "KeyCertificate": "/certificates/receiving.pfx"
   }
   ```

3. Put the PFX password in the optional `config/appsettings.Production.json`. Enable its bind mount from step 3, add the two mounts below to the service's existing `volumes` list, and redeploy. Repeat the HTTPS checks.

   ```json
   {
     "SePay": {
       "KeyCertificatePassword": "REPLACE_WITH_PFX_PASSWORD"
     }
   }
   ```

   ```yaml
   - /volume1/docker/campuchia/receiving-keys:/receiving-keys
   - /volume1/docker/campuchia/certificates/receiving.pfx:/certificates/receiving.pfx:ro
   ```

4. In SePay Test mode, select the sandbox personal TPBank account and create a direct URL webhook for incoming transfers using JSON and HMAC-SHA256. Use `https://campuchia.example.com/api/webhooks/sepay/test` and leave payment-code filters off for the diagnostic. In Campuchia, enter the sandbox recipient, Test API token and the webhook's signing secret under **Tài khoản → Tài khoản nhận tiền → Thử nghiệm**. [SePay webhook setup](https://developer.sepay.vn/en/sepay-webhooks/tao-webhook)
5. Run **Kiểm tra tài khoản** and **Kiểm tra SePay**. Simulate a Test transfer of 1,000 ₫ with the current **Sao chép mã thử** code as the entire memo. Require HTTP 200 in SePay's delivery log and **Đã nhận và xác thực** in Campuchia. Then open a Test QR on a shared test bill, simulate its exact amount and memo, and check that the friend view and host payment history show one confirmation. [Local sandbox simulation command](../README.md#forward-a-signed-test-notification)

For Live, select **Chính thức**, save the Live recipient and credentials, and configure the incoming HMAC-SHA256 webhook at `/api/webhooks/sepay/live` on your public origin. Configure SePay to recognize `CPC` followed by nine alphanumeric characters so the notification includes the payment code. Verify the Live profile before publishing. The Live delivery check accepts any positive amount with the current probe code as the entire memo. A QR payment still requires the exact balance and its own payment code for automatic settlement. [SePay payment code configuration](https://developer.sepay.vn/en/sepay-webhooks/cau-hinh-ma-thanh-toan)

## 6. Back up, upgrade and recover

- **Back up.** Stop the project in Container Manager before copying the entire `data` directory, including any SQLite sidecar files. Copy `logs`, `session`, `config`, the deployed Compose file and any `receiving-keys` and certificate files. Keep the tunnel hostname and connector configuration with your deployment records and protect the tunnel token in your secret store. Preserve ownership and permissions and keep an encrypted off-NAS copy. Restart and check `/healthz`. Test restoring into a separate project with separate data paths on a private network without a public tunnel route.
- **Upgrade.** Review schema compatibility before pointing the new image at the existing database. Stop the project and take a backup, then import the new image with a fresh tag. Update the YAML image tag and redeploy with the same mounts. Repeat the startup, browser and persistence checks, plus the Test receiving check if enabled. Retain the prior image, Compose file and matching backup. The current schema is initialized on startup and there is no schema migration mechanism. A schema-changing release needs an explicit data plan before the upgrade.
- **Roll back.** Stop the failed project and save a copy of its current state. Restore the prior Compose definition and image. Reuse the current data only if it remains compatible with the prior release. Otherwise, restore the matching pre-upgrade backup as a set into clean directories, including keys and any certificate/config files. Verify permissions and repeat the release checks. A point-in-time restore can discard changes made after the backup. Review any payments and event edits made since then before resuming collection.
- **Monitor.** Check container restarts, tunnel health, free space, Container Manager logs and the NAS `logs` directory. Apply a NAS retention policy to dated JSON logs and backups. If Test receiving is enabled, review **Đối soát giao dịch** after downtime. Reconciliation starts with the app, repeats every 15 minutes and defaults to a 24-hour lookback.

## Troubleshooting

| Symptom | Check |
| --- | --- |
| Image reports `exec format error` | NAS architecture and imported image platform. |
| Container restarts or reports SQLite access errors | Bind paths, UID, directory permissions, free disk space and the startup logs. |
| Public health check returns 502 | Check that Campuchia is running and that the connector can reach the NAS's LAN IP and published port. Verify the Cloudflare route uses that same address and port. |
| `GET /api/host/session` returns 500 after sign-in | Look for `AntiforgeryOptions.Cookie.SecurePolicy` and a non-SSL request in the container logs. Run the public webhook probe in step 4. A 400 means Campuchia sees HTTP and cannot issue the secure antiforgery cookie. After fixing proxy trust, verify the probe returns 415 and the signed-in session returns 200. |
| Public webhook probe returns 400 instead of 415 | Check `X-Forwarded-Proto` and the connector IP in `SePay.TrustedProxy`. The app enables forwarding only when this setting contains a valid IP. For diagnosis, use `127.0.0.1` temporarily if the setting is missing. Under `Logging → LogLevel` in the mounted JSON, set the `Microsoft.AspNetCore.HttpOverrides` category to `Debug`. Recreate the container, repeat the probe and look for **Unknown proxy** in the container console. Verify the peer is the connector before trusting its IP. If multiple clients appear under the same address, restrict access to the backend to the connector first. Remove the debug override and recreate the container. |
| Google returns to Campuchia and sign-in fails | In browser DevTools, open **Network**, enable **Preserve log**, retry and inspect `POST /auth/google`. A 400 points to the callback form, credential or Google CSRF cookie. A 401 points to ID token verification, including the configured client ID and NAS clock. A 403 with an access-denied message points to the allowed email or account type. A 503 with a Google connection message points to outbound connectivity. A 503 with JSON containing `unavailable` points to SQLite. Check Container Manager's logs for warnings from `Campuchia.HostAccess`. Keep cookie and credential values private. |
| NAS log directory is empty | The image uses `/data` for SQLite and `/data/logs` for application logs. Check the mount targets and write permissions. A JSON log file appears only after an entry reaches the configured threshold. |
| Google DNS lookup hangs inside the container | In the app's terminal, run `timeout 10 getent ahostsv4 www.googleapis.com`. If it times out, check the NAS DNS settings in **Control Panel → Network → General**. You can set `dns` on the `app` service in Compose to a resolver reachable from the NAS. Redeploy the project and repeat the lookup. [Compose DNS settings](https://docs.docker.com/reference/compose-file/container-spec/#dns) |
| Startup fails with `SQLite Error 14: unable to open database file` | Check that the NAS source mounted at `/data` is a directory writable by Campuchia's runtime UID `1654`. DSM permissions for a Container Manager account are separate from the container process's permissions. To keep File Station access, grant a dedicated DSM group read/write access to the data directory and its existing files, then add that group's numeric GID to the service with `group_add`. A fresh Docker named volume at `/data` is another option if File Station access is unnecessary. Back up an existing database before changing mounts. |
| Sessions disappear after container replacement | Check that the session key mount is writable and reused. |
| SePay returns 401 | Check the configured public origin, Test webhook signing method and matching secret, NAS clock, and the reason code in the app logs. Retry with a fresh probe code. |
| SePay returns 503 or `key_unavailable` | Check the receiving-key mount, PFX path, password, file permissions and whether the original certificate is available for keys created before a certificate change. |
