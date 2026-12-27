# E06 · Configure and test TPBank and SePay

**Design for review** · The owner can set up a recipient before creating an event and answer three questions independently. Do the receiving details match? Can Campuchia read the linked account? Can a signed SePay notification reach this server?

[Acceptance criteria](acceptance.md) · [Delivery plan](../EPICS.md#e06--configure-and-test-tpbank-and-sepay) · [Product rules](../Bill-Sharing-Spec-v0.2.md#6-tpbank-vietqr-and-sepay) · [Vietnamese mockup](../../mockups/index.html)

## What the owner sees

Start with an empty **Sự kiện** list. Open **Tài khoản → Tài khoản nhận tiền**, save TPBank account `0012345678` for **NGUYỄN VĂN AN** and configure **Thử nghiệm**. The following sequence uses a simulated account. The owner can run the two checks in either order.

| After this action | Thông tin nhận tiền | Kết nối API | Webhook nhận tiền |
| --- | --- | --- | --- |
| Save details and both keys | Chưa kiểm tra | Chưa kiểm tra | Chưa kiểm tra |
| **Kiểm tra tài khoản** finds a matching account and name | Đã khớp | Chưa kiểm tra | Chưa kiểm tra |
| **Kiểm tra SePay** reads the active account | Đã khớp | Thành công | Đang chờ thông báo |
| No callback arrives within five minutes | Đã khớp | Thành công | Hết thời gian chờ |
| Retry and send the requested simulation from SePay | Đã khớp | Thành công | Đã nhận và xác thực |
| Switch to **Chính thức** for the first time | Chưa cấu hình | Chưa cấu hình | Chưa cấu hình |

After three passes show **Đã kiểm tra xong cấu hình thử nghiệm. Chưa mở thanh toán.** An unsuccessful check gives a reason and next action beside that result. No test moves money, issues an event QR, creates a receipt or changes an event. Drafts, publishing, manual payments, corrections and refunds continue to work with no configuration or a failed connection.

## Decisions proposed for review

| Decision | Recommendation and consequence |
| --- | --- |
| Recipient per environment | Keep one active environment per owner, initially Test. Save a separate TPBank recipient and pair of credentials in each environment. SePay can generate [different sandbox account details](https://developer.sepay.vn/en/tien-ich-khac/test-mode/tai-khoan-ngan-hang). Switching back restores the saved fields but requires fresh checks. |
| Beneficiary evidence | Compare the linked holder when supplied. A mismatch blocks verification. If SePay omits the name, require the owner to compare it with the linked account outside Campuchia and explicitly confirm. Label this weaker evidence **Chủ tài khoản tự đối chiếu**. It cannot override a mismatch or a failed account lookup. |
| Sample QR | Show a locally generated, non-payable text QR and the recipient summary for inspection, labelled **QR mẫu · Không chuyển tiền**. Keep a scannable bank payment and the full payment screen for E07. |
| Local sandbox testing | Forward signed notifications through the [SePay CLI](../../README.md#test-sepay-webhooks-locally). This proves local processing before deployment. Public delivery requires its own check on the deployed host. |
| Proof of delivery | Give each attempt a unique message with the reserved host code `000`. A matching signed notification proves that attempt. Ordinary transfers and old replays cannot turn the check green. |
| Live verification | [SePay's transaction simulator](https://developer.sepay.vn/en/tien-ich-khac/test-mode/mo-phong-giao-dich) is Test-only. Allow the Live lookup and listener, but leave delivery unverified without genuine matching evidence. If a real transfer is necessary, arrange a separate owner-approved launch check. E06 never requests or initiates that transfer. |

## Owner workflow

Add **Tài khoản** to the [owner header](../../src/Campuchia/wwwroot/index.html) on both list and event pages. Keep **Sự kiện** and sign-out accessible. Use the [editor](../../src/Campuchia/wwwroot/editor.js) dialog conventions, register the new module in the static asset list and restore focus on close. No account controls on the friend page or in friend preview.

1. **Choose the environment.** Label both cards with the active mode. **Cấu hình SePay** shows **Thử nghiệm** and **Chính thức**, the selected mode's saved-key indicators and copyable callback URL. Changing the selector clears typed secrets and previews the target settings. Only **Lưu cấu hình** activates the target. Warn that switching or changing the recipient requires rechecking. Cancel leaves the original settings unchanged.
2. **Edit TPBank.** Show **Chưa cấu hình** initially. Fix the bank to TPBank. Accept a trimmed, NFC-normalized beneficiary of 1–60 characters without control characters and a string of 6–20 ASCII digits, following the mockup. Require both on first save. Preserve spelling, accents and leading zeros. Use a text field with numeric input mode. Show only **•••• 5678** beside an empty replacement field. Omit the number on later saves to retain it. Never submit the mask.
3. **Reveal deliberately.** **Hiện số** requests the full number for the displayed version. **Ẩn số**, edit, close, mode change, page hide or session expiry clears it and any preview. Discard late responses to closed or changed dialogs. Use an accessible pressed state and return masked on reopen. Do not persist fields in browser storage, URLs or history.
4. **Configure SePay.** Link TPBank [in SePay](https://docs.sepay.vn/ket-noi-tpbank.html) separately. Never collect bank passwords or OTPs. Use two empty password fields, **API Token · SePay API v2** and **Khóa bí mật webhook · HMAC-SHA256**. Each may be supplied independently. Blank means keep the selected environment's existing value, or remain unset. Reject whitespace-only, control characters, surrounding whitespace and values over 4 KiB. Preserve exact accepted bytes. Reject credential reuse across purposes or environments. Clear inputs after submission or dismissal, including errors.
5. **Configure incoming notifications in SePay.** Choose the specific account, incoming only, JSON POST and HMAC-SHA256. For local Test select **Nhận qua SePay CLI** and use the displayed HTTPS target in the listener command. For direct delivery enter the public HTTPS URL in SePay. Leave payment-code filters off for the dedicated diagnostic webhook. You can enable [payment recognition](https://developer.sepay.vn/en/sepay-webhooks/cau-hinh-ma-thanh-toan) with prefix `CPC` and exactly nine alphanumeric suffix characters if you also want to test SePay's extraction.
6. **Test saved settings.** Each row shows a text label, icon, last result time in Vietnam time and a contextual retry. Show missing prerequisites next to their action. Announce changes through a status region. Disable duplicate submissions while busy. On connection loss show **Mất kết nối. Tải lại trạng thái trước khi thử lại.** Reload server state before retrying an uncertain write.

## Owner HTTP contract

Use the authorized group in [Program.cs](../../src/Campuchia/Program.cs), [HostAccess.Account](../../src/Campuchia/HostAccess.cs), strict JSON, `X-CSRF-TOKEN` on every owner POST and no-store responses. Paths below are relative to `/api/host/receiving`. No event ID, owner ID, bank override, provider URL or client-provided result is accepted.

| Request | Input and result |
| --- | --- |
| `GET /` | Return the current masked snapshot. Include the inactive mode's callback URL and configured flags for the selector. An unconfigured owner gets revision 0, Test and empty fields. |
| `POST /recipient` | `{ revision, environment, beneficiary, accountNumber? }` updates only the active recipient. Return the masked snapshot. |
| `POST /sepay` | `{ revision, environment, apiToken?, webhookSecret? }` activates the target and updates only supplied credentials in one transaction. Return the masked snapshot. |
| `POST /reveal` | `{ revision, environment }` returns only `{ accountNumber }` for the active configured recipient. |
| `POST /checks/recipient` | `{ revision, environment }` performs the linked-account lookup. Return the snapshot with name evidence and sample availability. |
| `POST /checks/recipient/confirm` | `{ revision, environment, attemptId }` confirms only the current missing-name case after successful lookup. Record actor and time. |
| `POST /checks/sepay` | `{ revision, environment }` runs the API check and starts a separate delivery attempt when possible. Return the snapshot with any pending instructions. Poll `GET /` every five seconds while waiting, on focus and on reopen. |

The snapshot contains `revision`, `environment`, `bank`, `beneficiary`, `lastFour`, per-mode `hasApiToken`, `hasWebhookSecret` and `callbackUrl`, the three checks and derived `verified`. Each check has `state`, a safe `reason` code, `attemptId`, `startedAt` and `finishedAt` as applicable. Only expose the current pending delivery's `code` and `expiresAt`. Use UTC instants on the wire. Render user text as text. Never return credential fragments, provider responses or arbitrary exception messages.

Use `unconfigured` for missing prerequisites and `unchecked` for a configured row awaiting its first run or reset. Starting a check replaces the previous result with `pending`. Only the recipient can enter `awaiting_confirmation`. Terminal results are `passed`, `failed` or `expired`. For example, a successful lookup followed by silence from SePay yields `api.state=passed`, `webhook.state=expired`, `webhook.reason=delivery_timeout` and `verified=false`. Never infer a bad signing key from silence.

Use 400 for invalid fields or missing prerequisites, 401 for missing session, 403 for failed antiforgery, 409 with current masked state for stale actions or overlapping lookups, 413/415 for oversized or non-JSON requests and 503 for unavailable storage or key protection. Return 200 with a failed or pending check when the diagnostic itself ran. Map invalid JSON paths to known fields or `$` to avoid echoing arbitrary input. A failed save changes nothing.

## Two checks, three results

### Shared SePay lookup

**Choose the delivery target on the server.** In Development with no public origin, use `https://localhost:56241` for Test with the [Campuchia launch profile](../../src/Campuchia/Properties/launchSettings.json). Allow the test host to supply its own trusted HTTPS loopback origin and port. Label this destination **Thử nghiệm qua SePay CLI**. Otherwise use the configured public HTTPS origin for direct delivery. Live always requires the public origin. Never infer a target from request headers. Return the effective `callbackUrl` and `deliveryMode` (`cli`, `direct` or `unconfigured`) for each mode. The app never starts the CLI. The developer or test runner owns the forwarding process.

Both buttons perform a fresh server-side [bank account list](https://developer.sepay.vn/vi/sepay-api/v2/tai-khoan-ngan-hang/danh-sach) request. Use the saved [Bearer token for that environment](https://developer.sepay.vn/vi/sepay-api/v2/tao-api-token). Never forward browser headers, follow redirects, accept arbitrary hosts or put bank details in a query. Use a bounded HTTP client with a ten-second overall deadline and no automatic retries.

| Mode | Fixed GET endpoint | Callback path |
| --- | --- | --- |
| Test | `https://userapi-sandbox.sepay.vn/v2/bank-accounts` | `/api/webhooks/sepay/test` |
| Live | `https://userapi.sepay.vn/v2/bank-accounts` | `/api/webhooks/sepay/live` |

Read `data` only on HTTP 200 and `status=success`. Request `per_page=100` and follow consecutive pages using `meta.pagination`. Reject malformed, incomplete or looping pagination. Find exactly one TPBank record by case-insensitive `bank_short_name` and exact string `account_number`. Accept `personal` and `individual` for the Release 1 personal-recipient rule and either numeric `1` or string `"1"` for an active account. Accept `api` and `api+sms` as API-capable connections. Reject accounts marked `va_only: true` because Campuchia targets the primary account number. These checks establish account eligibility. The signed callback establishes delivery. Discard balances, labels, other accounts and raw responses immediately. [SePay bank account connection fields](https://developer.sepay.vn/en/agents/cli/tai-khoan-ngan-hang)

**Kiểm tra tài khoản** requires a recipient and token. Compare `account_holder_name` using NFC, trimmed and collapsed whitespace and invariant case-insensitive comparison. Preserve diacritics and word order. A supplied different name fails with **Tên chủ tài khoản không khớp**. Missing or blank name enters **Chờ đối chiếu tên**. Show the sample after a successful account match with matched or unavailable name. Encode only a plain-text sample label, TPBank, saved name and masked suffix locally. Show the exact number separately on explicit reveal. No payment URI, amount, payment reference, external image request or download action. This check cannot grant an API or webhook pass.

For a missing name, show **SePay không trả về tên chủ tài khoản. Hãy đối chiếu tên và số tài khoản trong SePay.** Offer **Tôi đã đối chiếu và xác nhận** or **Quay lại**. Only confirmation changes this result to passed. Record the evidence as `owner_confirmed` instead of `provider_matched`. A new lookup, recipient change or token rotation cancels the outstanding confirmation.

**Kiểm tra SePay** requires a saved recipient and token. Start the API and callback checks independently. The API result requires the active exact account. If the secret or applicable delivery target is missing, report what to configure in the webhook row and still test the API. If a lookup discovers a changed or inactive account, or contradictory name evidence, clear any earlier recipient pass. A failed lookup of the account or token also invalidates an earlier API pass. Preserve a valid independent delivery result when only running the recipient check.

| Observation | Owner guidance |
| --- | --- |
| 401/403 from SePay | **Kiểm tra API Token, quyền truy cập và môi trường.** |
| Wrong bank, number or missing record | **Không tìm thấy tài khoản TPBank. Kiểm tra số tài khoản và môi trường.** |
| Inactive, unsupported or ambiguous link | **Kiểm tra liên kết tài khoản cá nhân trong SePay.** |
| 429, timeout, 5xx or unusable response | **Chưa thể kiểm tra với SePay. Vui lòng thử lại.** Respect any retry delay. |
| No authenticated notification by deadline | **Chưa nhận được thông báo hợp lệ. Kiểm tra URL, bộ lọc, môi trường và khóa webhook rồi thử lại.** |

### Signed delivery check

1. **Start a bounded attempt.** Before the outbound call, persist a new webhook attempt for the current owner, environment, revision and secret. Use a five-minute window beginning at server time. Generate a unique uppercase code in the format `CPC` + four random base-36 characters + `000` + two random base-36 characters, for example `CPC7K2Q000B9`. Enforce uniqueness in storage and regenerate on collision. Member `000` is always the host and can never have a collection request. Reserve that namespace for diagnostics through E07–E09.
2. **Guide the owner.** In Test, display **Sao chép mã thử** and instructions to simulate an incoming 1,000 ₫ transaction in SePay on the selected sandbox account with only this code in the memo. The [CLI simulation](https://developer.sepay.vn/en/agents/cli/ma-thanh-toan) supplies the entire memo through `--override content=...` to send the 12-character code as the complete memo. Show the remaining time and **Thử lại**. In Live, show the evidence requirement and warning that simulation is unavailable. Never treat a local fixture, a browser confirmation or a sandbox POST as Live evidence. Closing the dialog stops polling only.
3. **Authenticate independently of the browser.** Expose only HTTPS `POST /api/webhooks/sepay/{environment}` outside the host group. Accept exact `test` and `live` paths. Resolve the single configured Google owner through the [account records](../../src/Campuchia/HostAccess.cs) and current allowed email, then the active environment's key. Fail closed for absent or ambiguous ownership. Never select a key by a value from the body, try both secrets or require a session cookie. Validate `SePay:PublicOrigin` for direct delivery. Apply the same signature, timestamp and attempt checks to CLI and direct delivery. With the [HTTP container](../../Dockerfile), terminate TLS at a trusted proxy and accept forwarded scheme only from that proxy.
4. **Verify before parsing.** Bound the raw JSON body to 64 KiB including chunked requests. Require one Unix-seconds `X-SePay-Timestamp` within ±300 seconds of server UTC and one `X-SePay-Signature` of the form `sha256=` plus 64 hex digits. Apply the [SePay signing contract](https://developer.sepay.vn/en/sepay-webhooks/xac-thuc) with .NET HMAC-SHA256 over the original timestamp bytes, a period and the exact body bytes. Compare decoded bytes with a fixed-time library function. Reject missing, duplicate, malformed, stale or invalid headers with 401 and no state change. Never mark a check failed based on an unauthenticated request.
5. **Match the attempt.** Parse the [signed JSON](https://developer.sepay.vn/en/sepay-webhooks/tich-hop-webhook) once, rejecting duplicate keys. Require positive integer `id`, TPBank `gateway`, exact `accountNumber`, `transferType=in`, whole `transferAmount=1000`, and trimmed `content` equal to the current probe code with no extra text. Accept a missing or blank SePay `code` field and reject a populated `code` that conflicts with the memo. Require the attempt to be pending and unexpired at commit. Ignore unrelated provider fields. A different amount, direction, code, account or ordinary friend transfer cannot prove delivery.
6. **Commit before acknowledgment.** Under the SQLite write lock recheck the owner, mode, revision, attempt and deadline. Store the successful attempt, provider ID and server receipt time once. Return HTTP 200 with `{"success":true}` within 30 seconds after commit. An authenticated replay of the same accepted notification is an idempotent success. A reused ID cannot pass another attempt. Return 503 if persistence fails so SePay can retry. Use 404 for unknown paths, 400 for malformed JSON, 413/415 for size or media type. Acknowledge well-formed authenticated nonmatches without saving their content or changing results. E06 must use a dedicated diagnostic webhook, never a production collection feed. E08 must dispatch ordinary notifications to durable receipt handling before acknowledging them.

### State, storage and concurrency

Propose these additions directly in [Schema.sql](../../src/Campuchia/Schema.sql) on fresh databases. Use STRICT tables, foreign keys to `Accounts`, checked environments and UTC timestamps. No migrations, backfills, bank feed or updates to existing event tables.

| Record | Keys and retained fields |
| --- | --- |
| `ReceivingSettings` | One row per `AccountId`. Active environment, monotonic configuration `Revision`, `DestinationVersion` and update time. |
| `ReceivingProfiles` | Primary key `(AccountId, Environment)`. Fixed TPBank, beneficiary and account number stored together or both absent. Store the number as digit-only TEXT. Store nullable, separately protected API token and webhook secret blobs. |
| `ReceivingChecks` | One current row per profile and kind (`recipient`, `api`, `webhook`). Configuration revision, opaque attempt ID, state, safe reason, name evidence, confirmation actor, fingerprint of delivery mode and URL where applicable, start, deadline and finish. |
| `WebhookProbes` | Unique attempt ID and globally unique code. Profile, revision, deadline, optional accepted SePay ID and receipt time. Unique `(Environment, SePayId)` for accepted probes. Retain used codes and IDs to prevent reuse. No raw notification, sender, memo history or balance. |

**Credential handling.** Protect each credential before storing it with ASP.NET Core Data Protection scoped by application, purpose, owner and mode. Use a persistent access-restricted [key ring](https://learn.microsoft.com/en-us/aspnet/core/security/data-protection/configuration/overview?view=aspnetcore-10.0) separate from SQLite with explicit key encryption at rest, for example a deployment certificate kept outside the image. Keep previous keys for decryption during rotation. Fail closed on missing or unreadable protection material. Allow explicit replacement without displaying the old value. Suppress request/response body and outbound header logging, including HTTP client traces, proxy logs and exceptions. Log only safe outcome codes, mode, durations and internal correlation IDs. Never log bank details, callback URLs, secrets, signatures or messages.

**Writes and retries.** In a short transaction compare the submitted revision with the owner's current settings. Increment it once on material change. Omission preserves a key. Treat every nonempty replacement as a rotation. Make identical normalized recipient saves and unchanged mode saves with omitted keys no-ops. Preserve unaffected completed checks at the new revision, cancel pending work on any configuration change and never carry results between modes.

| Change | Recipient | API | Webhook | Destination version |
| --- | --- | --- | --- | --- |
| Change beneficiary or number | Reset | Reset | Reset | Advance |
| Switch environment, including switching back | Reset | Reset | Reset | Advance |
| Replace API token only | Reset | Reset | Keep completed result | Keep |
| Replace webhook secret only | Keep completed result | Keep completed result | Reset | Keep |
| Start a recipient check | Pending | Keep unless contradicted | Keep | Keep |
| Start a SePay check | Keep unless contradicted | Pending | New attempt or missing prerequisite | Keep |

For combined changes take the union of resets. Invalidate verification when switching between CLI and direct delivery or changing URLs by comparing the current mode and URL with a stored fingerprint on the delivery check. Require a new delivery to the current endpoint. Never restore an invalidated pass by changing a value back.

**Avoid holding locks over HTTP.** Reserve the lookup attempt and any delivery attempt in one write transaction. Run the HTTP call outside it. Only one lookup per owner may be in flight. Update only the relevant check rows when the attempt, revision and mode still match. A callback may arrive first. A new SePay test supersedes the previous waiting code. Time out abandoned lookups after the ten-second deadline and deliveries at five minutes, evaluated on every read and write using server time, even across restarts. A failed rerun replaces the previous pass. An expired, failed or superseded attempt never becomes successful through a late result. Ignore out-of-order browser responses after a new request or dialog change.

**Readiness and later epics.** Derive `verified` from a complete, usable active profile with three current passes and the correct callback URL. Missing, unchecked, pending, awaiting confirmation, failed and expired checks all block readiness. Store no independent ready flag. E06 always keeps collection disabled. E07 must recheck readiness and destination version in the issuance transaction, retire affected open requests atomically on a destination change and issue fresh versions only after verification. Token rotation suspends availability until rechecked. Preserve prior receipts and never reuse a retired request. Keep E07 in Test. E08 owns payment processing and E09 owns exceptions. Live collection requires the [release checks](../EPICS.md#release-checks) across all four epics.
