# Deploy Campuchia to Synology NAS

Run Campuchia in Synology Container Manager. Cloudflare Tunnel serves the public HTTPS hostname and sends requests to Campuchia over a private Docker network.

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
   .\build-release.ps1
   ```

   For an `aarch64` NAS, run the following instead.

   ```powershell
   cd C:\Development\le-quyen-campuchia
   .\build-release.ps1 -Platform linux/arm64
   ```

   If PowerShell blocks scripts, run `powershell -ExecutionPolicy Bypass -File .\build-release.ps1` in the same directory. Add `-Platform linux/arm64` for an ARM NAS. This setting applies only to that PowerShell process.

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
    "TrustedProxy": "172.30.83.2"
  }
}
```

Campuchia defaults to Production. Use the optional `appsettings.Production.json` for deployment secrets such as the receiving-certificate password. It overrides matching values from `appsettings.json`. ASP.NET Core loads these two filenames in Production, so put any existing deployable secrets in the production override. Set each mounted JSON file's owner to the image UID and mode to `0600`. Create each file before adding its bind mount. After editing either file on the NAS, recreate the container so it starts with the latest configuration. [ASP.NET Core configuration](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/configuration/?view=aspnetcore-10.0)

Create the dedicated bridge network once on the **NAS**. Choose an unused subnet if the example overlaps your Docker, LAN or VPN networks. If you change it, update the connector IP in both the JSON above and the connector configuration in step 4.

```sh
sudo docker network create --subnet 172.30.83.0/24 --ip-range 172.30.83.128/25 campuchia-tunnel
```

In **Container Manager → Project → Create**, name the project `campuchia`, choose `/volume1/docker/campuchia/project` and paste the YAML below. Substitute the imported image tag. Uncomment the optional JSON bind only if the file exists. Skip the Web Station portal and start the project. [Synology project setup](https://kb.synology.com/en-global/DSM/help/ContainerManager/docker_project)

```yaml
services:
  app:
    image: campuchia:REPLACE_WITH_RELEASE_TAG
    restart: unless-stopped
    volumes:
      - /volume1/docker/campuchia/data:/data
      - /volume1/docker/campuchia/logs:/data/logs
      - /volume1/docker/campuchia/session:/home/app/.aspnet/DataProtection-Keys
      - /volume1/docker/campuchia/config/appsettings.json:/app/appsettings.json:ro
      # - /volume1/docker/campuchia/config/appsettings.Production.json:/app/appsettings.Production.json:ro
    networks:
      tunnel:
        aliases:
          - campuchia-app
    logging:
      driver: json-file
      options:
        max-size: "10m"
        max-file: "3"

networks:
  tunnel:
    external: true
    name: campuchia-tunnel
```

Confirm the container is running and `data/campuchia.db` appears on the NAS. The `logs` directory can stay empty until a warning or error is logged.

## 4. Route Cloudflare Tunnel and verify the release

Run the `cloudflared` connector on the NAS as a container. Attach it to `campuchia-tunnel` at `172.30.83.2`, matching `SePay.TrustedProxy`. If the connector already has a Compose project, add this network to it and keep its existing network attachments and credentials. Store the attachment in the connector's Compose file so it survives replacement.

```yaml
services:
  cloudflared:
    networks:
      tunnel:
        ipv4_address: 172.30.83.2
networks:
  tunnel:
    external: true
    name: campuchia-tunnel
```

For a new dashboard-managed connector, keep the tunnel token in a protected file and use `tunnel run --token-file /run/secrets/tunnel-token` with that file mounted read-only. Use a `cloudflared` version that supports `--token-file` and make the file readable by the connector's container user. [Cloudflare connector parameters](https://developers.cloudflare.com/tunnel/reference/run-parameters/)

In Cloudflare, open **Networking → Tunnels**, select your tunnel and add a **Published application** route. Use hostname `campuchia.example.com` and service URL `http://campuchia-app:8080`. Cloudflare terminates public TLS and forwards the original scheme in `X-Forwarded-Proto`. Campuchia accepts that header from the connector's fixed IP. Keep the route reachable by signed-out guests and the SePay sender if you use shared links and direct webhooks. A hostname-wide Cloudflare Access login would block those clients. [Publish an application](https://developers.cloudflare.com/tunnel/get-started/#publish-an-application) · [Cloudflare request headers](https://developers.cloudflare.com/fundamentals/reference/http-headers/#x-forwarded-proto)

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

## 5. Optional SePay Test setup

The host can use private events and manual payments before setting up SePay. Sharing an event with outstanding payments requires usable Test QR requests in this release. Keep real-money QR collection out of this rollout. [Payment QR acceptance criteria](E07/acceptance.md) · [Release checks](EPICS.md#release-checks)

1. Create a dedicated PKCS#12 certificate with a private key and a strong password for Campuchia's receiving key ring. A self-signed certificate is suitable for local key encryption. Store it as `/volume1/docker/campuchia/certificates/receiving.pfx`. Set the file's owner to the image UID and mode to `0600`, and restrict the parent directory to deployment operators. Create `/volume1/docker/campuchia/receiving-keys` writable by the image UID with mode `0700`.
2. Add the public origin and receiving key paths under `SePay` in `config/appsettings.json`, keeping the existing `TrustedProxy` setting.

   ```json
   "SePay": {
     "TrustedProxy": "172.30.83.2",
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

## 6. Back up, upgrade and recover

- **Back up.** Stop the project in Container Manager before copying the entire `data` directory, including any SQLite sidecar files. Copy `logs`, `session`, `config`, the deployed Compose file and any `receiving-keys` and certificate files. Keep the tunnel hostname and connector configuration with your deployment records and protect the tunnel token in your secret store. Preserve ownership and permissions and keep an encrypted off-NAS copy. Restart and check `/healthz`. Test restoring into a separate project with separate data paths on a private network without a public tunnel route.
- **Upgrade.** Review schema compatibility before pointing the new image at the existing database. Stop the project and take a backup, then import the new image with a fresh tag. Update the YAML image tag and redeploy with the same mounts. Repeat the startup, browser and persistence checks, plus the Test receiving check if enabled. Retain the prior image, Compose file and matching backup. The current schema is initialized on startup and there is no schema migration mechanism. A schema-changing release needs an explicit data plan before the upgrade.
- **Roll back.** Stop the failed project and save a copy of its current state. Restore the prior Compose definition and image. Reuse the current data only if it remains compatible with the prior release. Otherwise, restore the matching pre-upgrade backup as a set into clean directories, including keys and any certificate/config files. Verify permissions and repeat the release checks. A point-in-time restore can discard changes made after the backup. Review any payments and event edits made since then before resuming collection.
- **Monitor.** Check container restarts, tunnel health, free space, Container Manager logs and the NAS `logs` directory. Docker console logs rotate with the Compose settings. Apply a NAS retention policy to dated JSON logs and backups. If Test receiving is enabled, review **Đối soát giao dịch** after downtime. Reconciliation starts with the app, repeats every 15 minutes and defaults to a 24-hour lookback.

## Troubleshooting

| Symptom | Check |
| --- | --- |
| Image reports `exec format error` | NAS architecture and imported image platform. |
| Container restarts or reports SQLite access errors | Bind paths, UID, directory permissions, free disk space and the startup logs. |
| Public health check returns 502 | Check both containers are running and attached to `campuchia-tunnel`, and that the route points to `http://campuchia-app:8080`. |
| Public webhook probe returns 400 instead of 415 | Check `X-Forwarded-Proto` and the connector IP in `SePay.TrustedProxy`. Under `Logging → LogLevel` in the mounted JSON, set the `Microsoft.AspNetCore.HttpOverrides` category to `Debug`. Recreate the container and look for **Unknown proxy** in its logs. Verify the peer is the connector before trusting its IP. Remove the debug override afterward. |
| Google rejects sign-in or redirects | Check the browser's exact HTTPS origin, Google redirect URI, configured host email and OAuth test-user settings. If sessions disappear on replacement, check that the session key mount is writable and reused. |
| SePay returns 401 | Check the configured public origin, Test webhook signing method and matching secret, NAS clock, and the reason code in the app logs. Retry with a fresh probe code. |
| SePay returns 503 or `key_unavailable` | Check the receiving-key mount, PFX path, password, file permissions and whether the original certificate is available for keys created before a certificate change. |
