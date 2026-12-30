# Campuchia · Technical design

Read the [product rules and worked example](spec-v1.0.md) first. Use the [schema](database-schema.md) for columns, constraints and indexes, the [README](../README.md) for local setup and the [deployment guide](deploy-synology.md) for production.

## Runtime and boundaries

One ASP.NET Core 10 process serves plain HTML, CSS and JavaScript, Minimal APIs, live updates and a background reconciliation worker. This keeps the NAS deployment small and lets the editor and payment flows share one C# calculator and SQLite database. The application assumes **one running instance**. Update subscriptions live in memory and startup marks unfinished reconciliation runs interrupted. Replication would require coordination for both.

[Program.cs](../src/Campuchia/Program.cs) assembles the app and maps route groups. [App configuration](../src/Campuchia/Configuration/AppConfiguration.cs) sets up storage, logging, request limits and proxy handling. [Host access](../src/Campuchia/Features/HostAccess/Configuration), [events](../src/Campuchia/Features/Events/Configuration) and [receiving](../src/Campuchia/Features/Receiving/Configuration) each register their own services.

[Request middleware](../src/Campuchia/Infrastructure/Http/RequestMiddleware.cs) applies cache and privacy headers and translates exceptions into HTTP responses. Register public files in [AssetEndpoints](../src/Campuchia/Infrastructure/Http/AssetEndpoints.cs). The editor and shared HTML have their own access checks.

| Entry point | Responsibility |
| --- | --- |
| [Bills](../src/Campuchia/Features/Bills) · `POST /api/bills/calculate` | Stateless validation and calculation of the supplied bill. No draft lookup. |
| [Host access](../src/Campuchia/Features/HostAccess) · `/auth/google`, `/api/host/session` | Sign-in, session validation, editor shell and the protected route group. |
| [Events](../src/Campuchia/Features/Events) · `/api/host/events` | Drafts, corrections, lifecycle, sharing controls and payment history. The partial `Events` class shares the transaction across these operations. |
| [Sharing](../src/Campuchia/Features/Events/Sharing) · `/s/{code}`, `/api/shared/{code}` | Public projection, change signals and per-member QR endpoints. |
| [Receiving](../src/Campuchia/Features/Receiving) · `/api/host/receiving` | Destination, protected credentials and verification. |
| [SePay](../src/Campuchia/Features/Receiving/SePay) · `/api/webhooks/sepay/{environment}` and worker | Authenticate notifications or fetch transactions. Both pass observations to [event settlement](../src/Campuchia/Features/Events/Payments/Events.BankPayments.cs). |

### Owner access

Google sign-in compares the form and cookie CSRF tokens, validates the Google credential and admits the configured verified Google-hosted address. Ownership follows the Google subject. Changing the allowed email invalidates access for old sessions without transferring drafts. A secure HTTP-only cookie represents a seven-day session. SQLite stores the session key hash. Sign-out revokes the session.

Register management routes on the host group so authorization and POST antiforgery validation apply. Obtain the token from the session endpoint and send `X-CSRF-TOKEN`. Scope every lookup to the signed-in account. Unknown and foreign events return 404. Ordinary JSON requests use strict field names, reject duplicate and unexpected fields and have a 256 KiB limit. Validation errors carry a field path and code. On 409, reload the current state and retain pending input for review.

## From draft to saved bill

1. **Create once.** The browser reuses a creation UUID after a lost response. The unique owner/key pair returns the original draft. Event codes are globally unique uppercase ASCII letters or digits. The first publication locks the code permanently. Member numbers are sequential base 36, with `000` reserved for the host. Archive removed members and never reassign their numbers.
2. **Validate and calculate.** The editor previews locally. On save the server validates the roster, expenses and selections and recalculates from the source rows. Member names are trimmed, Unicode-normalized and compared case-insensitively. Limits are 70 characters for titles, 48 for names and 60 for expense labels. Accept 1–999,999,999,999 VND per expense. Keep totals within JavaScript’s exact integer range. Use the quotient and remainder per expense so roster order cannot affect money.
3. **Review financial changes.** Expense additions, edits, deletions and member removals need a preview after publication or when a draft has payment history or reviews. This includes label changes that can replace due IDs. The preview computes both sides without saving. Its protected token binds owner, event, revision, sharing state and normalized command. The save resubmits the command with `X-Correction-Preview`. A changed command or balance requires renewed review. [Correction logic](../src/Campuchia/Features/Events/Events.Corrections.cs)
4. **Commit one command.** Acquire the SQLite writer lock before reloading state. Check the event revision, apply the edit, update journals and dues, retire invalid requests and verify the result. Commit before notifying viewers. Repeating an edit with an old revision returns a conflict. Compare with the saved bill before resubmitting since the original write may have succeeded.

### Three independent states

| State | What changes it |
| --- | --- |
| Sharing | `draft → on ↔ off` checks the expected sharing state separately from the bill revision. Switching off blocks public reads while preserving issued requests. |
| Lifecycle | Completion pauses settlement, QR offers and bank reconciliation. Reopening resumes collection with existing open references when the outstanding amount and receiving account still match. An incoming payment that clears the last due completes the event in the same transaction when no refunds or reviews remain. The payment and automatic completion share one revision increment. Each explicit lifecycle transition advances the revision. A repeat of the current state is safe. |
| Balance | Expense changes, payments, refunds and reversals affect amounts. A hold blocks settlement for that person and survives edits and reopening. Completion never writes a waiver or payment. |

## Ledger and history

**One signed residual per member and expense.** Subtract the effective settled lines for that expense from the current share. Removal or deletion sets the share to zero. Supersede stale open lines and create fresh IDs for nonzero residuals. Preserve linked lines even after reversal. A settled 120,000 share corrected to 90,000 produces −30,000. Correcting it again to 100,000 before refund replaces that line with −20,000.

**Settle the complete open set.** Sum positive and negative lines for one person. Offsetting lines totaling zero require no transfer and remain available for the next settlement. A positive net is collectible, a negative net refundable. Across the event, sum debts and refunds separately. The open total for each person must equal current shares less effective net repayments. Host participation plus rounding plus friends’ shares must equal spending.

Manual commands submit the reviewed due IDs and a positive magnitude. The endpoint determines the sign. Check the entire set, amount, member, status and details under the same lock. An exact retry of an allocated set returns its original entry. A conflicting retry or stale set fails. A manual incoming payment closes any current request. A refund can target an archived member. A reversal appends a linked entry with the original sign and a new reason. Exclude the reversed pair when computing effective payments, then regenerate open lines against today’s bill.

**Reconstruct historical receipts from the original action.** The four journals track changes to members, expenses, selections and dues. A single action UUID groups the changes. Journal IDs increase across all four tables under the writer lock, so timestamps can tie or move backwards. To explain a due, replay through the entire action that created it, reconstructing the roster, expense and selections and applying settlements effective then. Using today’s roster would misstate old receipts after a rename or removal. [Journal writes](../src/Campuchia/Features/Events/Events.Journal.cs) · [Receipt breakdown](../src/Campuchia/Features/Events/Payments/Events.PaymentBreakdown.cs)

## Sharing and payment requests

The public projection includes active members and former members with settlement facts. It orders rows by member code and gives review status priority over refund, due and settled states. Private reasons, provider identifiers, credentials and bank evidence stay out of the projection. Each friend’s details show all issued CPC references for that event, newest first, or “Chưa có” before first issuance. Closed and paused references appear in gray. Full recipient details belong in the payment view.

Check sharing and payment readiness on each page, data, stream and QR request. Unknown, private, disabled and temporarily blocked events return 404. Public responses disable caching, indexing and referrer forwarding. The host preview can fall back to a private breakdown. Revoking access cannot recall downloaded images.

The [browser](../src/Campuchia/wwwroot) treats server-sent events as refresh signals. Fetch current JSON on updates and recheck on focus and during visible five-second polling. Preserve expanded rows by member code. A 404 clears the shared bill. Recheck an open payment before reuse and hide stale instructions after a network failure, payment or changed offer.

### Request identity

`CPCTAP100201` means `CPC` + event `TAP1` + member `002` + version `01`. The two base-36 version digits advance per event and member up to `ZZ`. Never wrap. Two friends can owe the same amount and one friend can owe the same amount again later. The issued reference distinguishes all three requests.

- Publish only when all payable friends have eligible offers. The QR ceiling is 9,999,999,999,999 VND. An exhausted version or unsupported amount blocks public collection. Manual settlement remains available. Completed events and groups with nobody payable bypass this gate.
- Publishing issues requests. A shared GET can also write missing replacements after rechecking under a writer lock. This makes a displayed reference usable for a direct transfer before anyone opens the image. A unique partial index allows one open request per member and event. Preserve unchanged offers. Retire affected ones on balance or destination changes, removal, payment or review.
- The QR key identifies a reference, amount and destination version. Recheck the current offer on open, status, image and download, including after rendering a PNG. A stale offer on an accessible bill returns 409. The client cannot choose the amount or destination. [QR handlers](../src/Campuchia/Features/Events/Payments/Events.PaymentQr.cs)
- [VietQR](../src/Campuchia/Features/Events/Payments/VietQr.cs) renders locally with QRCoder so account details stay off third-party image services. The payload uses TPBank BIN `970423`, account transfer `QRIBFTTA`, VND `704`, exact amount, reference and checksum. Preserve leading zeros. Test downloads embed the warning. The settings sample is a non-payable text QR.

## Receiving verification

Store separate Test and Live profiles with one active per owner. Keep the 6–20 digit account number as text, masked by default. [ReceivingKeys](../src/Campuchia/Features/Receiving/ReceivingKeys.cs) protects the API token and webhook secret separately with ASP.NET Data Protection scoped by owner, environment and purpose. Preserve the [key ring and certificates](../src/Campuchia/Features/Receiving/Configuration/ReceivingKeyProtection.cs), including the password and old certificates through rotation. A database backup alone cannot recover protected credentials.

Issuing a QR requires readable credentials, the linked account UUID and three current passes for the active revision. Reserve an attempt before provider I/O, release the database lock during the request and discard stale results.

| Check | Evidence |
| --- | --- |
| Recipient | Exactly one matching active personal TPBank account using API or API+SMS, excluding virtual-account-only connections. Normalize whitespace and compare the holder name case-insensitively. Missing name requires explicit owner confirmation. A mismatch blocks verification. |
| API | Use the environment’s bearer token to page through `/v2/bank-accounts`. Verify access to the exact account. An API pass alone cannot prove webhook delivery. |
| Webhook | Require a signed incoming transfer on the current callback target with the pending probe as the entire trimmed memo within five minutes. Test requires 1,000 VND. Live accepts any positive amount. The reserved `000` member segment separates probes from bill payments. |

A destination or environment change invalidates verification and retires requests. A changed bank UUID also forces replacement. Replacing the token invalidates recipient and API evidence. Replacing the secret invalidates delivery evidence. A changed callback target requires fresh proof. Temporary verification loss hides payable bills while preserving otherwise valid requests.

## Incoming payments

[Webhook intake](../src/Campuchia/Features/Receiving/SePay/ReceivingWebhook.cs) accepts HTTPS JSON on the exact Test or Live path, limited to 64 KiB and ten seconds for reading. Verify one timestamp and signature within five minutes using HMAC-SHA256 over the timestamp, a dot and the original bytes. Authenticate before deduplication. A successful HTTP acknowledgment can mean a probe, duplicate or ignored transfer. Check the ledger for financial effect.

Both sources use [ApplyBankPayment](../src/Campuchia/Features/Events/Payments/Events.BankPayments.cs) inside a write transaction.

1. Require a positive incoming TPBank transfer to the current account and environment, without a virtual subaccount. Interpret booking time as UTC+7 and reject transfers predating issuance at second precision.
2. Find exactly one eligible issued reference contained in the memo. The extracted SePay code alone cannot identify a payment. Require a running event and match the active member and linked bank UUID. Transfers observed after reopening follow the ordinary matching rules, including transfers booked during the pause and delivered again. Previously published events with sharing off still qualify.
3. Reload the member’s open dues. Ignore cleared or held balances and amounts above either the request or current dues. A qualifying request closed for a balance or destination change yields a `retired` hold. A short payment on an open request yields `underpaid`. Both preserve the receipt without allocating dues and close affected offers.
4. For an exact current match, insert the receipt, conditionally close the request, append a system payment, allocate all open dues and update the event atomically. Notify after commit. Webhook IDs are numeric and API IDs are UUIDs. Unique source IDs handle retries. Request closure, unique payment linkage and current dues prevent cross-source double credit even when IDs differ.

## Reconciliation

The [worker](../src/Campuchia/Features/Receiving/SePay/Reconciliation.cs) runs at startup, on verification signals and on a schedule. `SePay:ReconciliationIntervalMinutes` defaults to 480 (8 hours). It can recover missed callbacks while browsers are closed. It needs current API access, a readable token, an account UUID and eligible requests. Delivery verification can be unavailable during recovery.

- Scan from the latest of the hard cutoff, earliest relevant issuance and the last successful end minus 15 minutes. Without a checkpoint start at the eligible issuance, bounded by the cutoff. The overlap tolerates delayed records. `SePay:ReconciliationLookbackHours` defaults to 48. Older gaps require manual verification.
- Query incoming transactions in ascending bank time, 100 per page. Validate pagination, time window and account. Recheck the profile before each commit and at completion. Record counters with each row. A page failure leaves prior commits intact.
- Only a successful run advances the checkpoint, including an empty success. A retry safely replays prior rows. Honor a future `Retry-After` or retry transient scan failures after 60–75 seconds. Startup marks abandoned runs interrupted. Inspect `ReconciliationRuns` for truncation, skipped work, failures and counts.

### Future retention

At the default interval, a configured profile adds about 1,095 scheduled run rows per year, plus startup, verification and retry runs. Monitor actual growth before adding pruning. If needed, expire older diagnostic runs while retaining active runs, the latest successful checkpoint per receiving account and any run linked from a bank receipt. `WebhookProbes` accumulate with verification attempts. Future cleanup must preserve active checks and account for successful probe IDs used to deduplicate webhook deliveries. Expired `HostSessions` are removed on sign-in. [Schema retention notes](database-schema.md#retention)

## Verification and operations

[Run the checks](../README.md#run-the-checks) against fresh databases. The offline tests use local HTTPS, test identities, simulated provider responses and signed fixtures. Use the [sandbox walkthrough](../README.md#test-sepay-webhooks-locally) for real provider delivery. Verify Google admission, direct HTTPS callbacks, QR decoding and image saving on target phones separately. Coordinate any live transfer with the owner. The original calculation-only container ran at 0.25 CPU and 64 MiB. Size the current service using measurements that include SQLite, QR generation and reconciliation.

Check mobile Vietnamese layouts at 360 px with long names, keyboard navigation and text or icons alongside status colors.

## Known issues and technical debt

Record new findings here with their impact, evidence and next action. Remove resolved items once the fix is verified and update the relevant design rule.

### Product and design limitations

| Issue | Impact and follow-up |
| --- | --- |
| Unresolved payment holds | An underpayment or eligible retired reference can block a member indefinitely, even after reopening. Add audited owner actions to record full settlement or return of uncredited funds. [Intended outcomes](spec-v1.0.md#incoming-transfers) |
| Public link lifetime | Anyone who guesses the four-character code can see a shared bill. Completion leaves access enabled. Decide how long to retain events and whether public links should expire. [Sharing rules](spec-v1.0.md#create-and-share-an-event) |
| Single-instance deployment | A second process would miss in-memory notifications and could mark another worker’s active scan interrupted. Coordinate subscriptions and worker ownership before scaling out. [Runtime](#runtime-and-boundaries) |
| Bounded recovery | Outages beyond the configured lookback can leave older transfers unprocessed. Inspect truncated runs and verify missing transfers manually. [Reconciliation](#reconciliation) |

### Test failures and coverage gaps

**Test environment.** In the restricted Windows sandbox, 44 integration tests failed, many at fixture sign-in with HTTP 500. The Release suite passed all 78 offline integration cases outside the sandbox. Compare environments if this recurs. [Test host](../tests/Campuchia.IntegrationTests/Support/TestHost.cs)

| Missing regression coverage | What to verify |
| --- | --- |
| Competing writes | Force both commit orders for a callback versus manual confirmation or a reviewed edit. Overlap webhook and reconciliation delivery. Check one financial effect and consistent history. |
| Holds | Send two distinct partial transfers totaling the debt, then separately test a retired reference. Verify zero credit, a persistent hold and blocked replacement QR. |
| Partial reconciliation | Fail or rate-limit page two after page one commits. Verify retry timing, preserved checkpoint and exactly one credit per eligible request after restart. |
| QR encoding | Compare the payload with an independently verified example including leading zeros, exact amount, reference and checksum. |
| New-event defaults | Check the signed-in host name, Vietnam-local date and unused event code through the defaults endpoint. |

## Provider references

- [Google ID token verification](https://developers.google.com/identity/gsi/web/guides/verify-google-id-token)
- [Personal TPBank setup](https://docs.sepay.vn/ket-noi-tpbank.html)
- [VietQR payment page](https://developer.sepay.vn/en/sepay-webhooks/tao-qr-va-form-thanh-toan)
- [Simulated VietQR transfers](https://developer.sepay.vn/en/tien-ich-khac/test-mode/mo-phong-tao-ma-vietqr)
- [API tokens and environments](https://developer.sepay.vn/vi/sepay-api/v2/tao-api-token)
- [Bank account lookup](https://developer.sepay.vn/vi/sepay-api/v2/tai-khoan-ngan-hang/danh-sach)
- [Payment code recognition](https://developer.sepay.vn/en/sepay-webhooks/cau-hinh-ma-thanh-toan)
- [Webhook payloads, acknowledgment and deduplication](https://developer.sepay.vn/en/sepay-webhooks/tich-hop-webhook)
- [Webhook authentication](https://developer.sepay.vn/en/sepay-webhooks/xac-thuc)
- [Transaction reconciliation](https://developer.sepay.vn/en/sepay-webhooks/doi-soat-giao-dich)
