# E08 · Confirm incoming transfers automatically

**Solution design** · Only the host can finish or reopen an event. While it is running, Campuchia can settle a friend’s current unpaid dues once, either from a signed webhook or by checking SePay automatically. The app tracks what was owed and which dues were paid. It never gives anyone a spendable credit.

[Acceptance criteria](acceptance.md) · [Schema proposal](../database-schema.md#e08-schema-changes) · [Delivery plan](../EPICS.md#e08--confirm-incoming-transfers-automatically) · [Original payment rules](../Bill-Sharing-Spec-v0.2.md#6-tpbank-vietqr-and-sepay)

The Test-only scope below describes the original E08 rollout. The current implementation processes signed payment notifications and reconciles issued requests in the active environment, with separate account credentials and checkpoints for Test and Live. See the [deployment guide](../deploy-synology.md#5-optional-sepay-setup) for Live setup.

## Review example

Lan owes **310.000 ₫** across three expenses. Minh owes the same amount. An owes **150.000 ₫**. Lan’s issued message is `CPCTAP100101`.

| What happens in order | Result |
| --- | --- |
| Lan sends exactly 310,000. The webhook arrives first. | One payment settles Lan’s lines of 150,000, 120,000 and 40,000. Her QR closes. Minh and An still owe 460,000. |
| Reconciliation returns the transfer with a different identifier. Another real transfer then uses the same message. | Ignore both. No unpaid dues remain for Lan. Keep the one payment, its original time and her paid checkmark. |
| Minh and An pay. | All three friends are paid. The event still shows **Đang diễn ra**. |
| The host chooses **Hoàn tất sự kiện**. | The event shows **Đã hoàn tất**. No further collection, payment processing or reconciliation for this event. |
| The host selects **Mở lại sự kiện**, then adds the 120,000 taxi for the host, Lan and Minh. | Lan and Minh each owe 40,000. Their next QRs use version `02`. An remains paid. A replay of the first payment cannot settle the taxi. |

## Decisions proposed for review

| Rule | Consequence |
| --- | --- |
| The host controls completion independently of settlement and sharing. | Allow completion with unpaid dues after a clear warning. Keep the bill and history intact and read-only until reopened. |
| Require one current issued request and exact positive unpaid dues. | The first valid settlement clears all open lines atomically. Any later observation of the paid request is ignored, even without a bank reference. |
| Overpayments are handled by the payer and host outside Campuchia. | A transfer of 320,000 against 310,000 credits zero. No automatic settlement, refund, review, excess balance or carry-forward. After resolving it, the owner can confirm the exact dues manually. |
| Reconcile automatically at startup and every 15 minutes. | Bound every run by a configurable hard lookback, default **24 hours**. Save one outcome per run, including failure or skip. |

These E08 rules supersede the older automatic completion, duplicate-payment review and overpayment examples in the [product spec](../Bill-Sharing-Spec-v0.2.md#8-acceptance-tests). Keep E05 refunds for later bill corrections. Keep the existing underpayment and eligible retired-code holds for [E09](../EPICS.md#e09--resolve-underpayments-and-retired-requests). Test only, with **Thử nghiệm · Không chuyển tiền thật** on every payment view.

## Running, done and reopened events

A saved event starts running. Keep lifecycle separate from `ShareStatus` and the count of paid friends. For the event list, editor and public projection, replace the payment-derived completion logic in [FriendView.Build](../../src/Campuchia/FriendView.cs) with the stored lifecycle. A running draft keeps **Bản nháp**. A completed draft stays private. Running published events show **Đang diễn ra**, including at 3/3 paid. Show payment progress separately.

| Owner action | Server behavior |
| --- | --- |
| **Hoàn tất sự kiện** | Show outstanding amounts, refunds and pending reviews in a confirmation dialog. Explain that payments will stop and outstanding dues will be preserved. Cancel changes nothing. On confirmation set `CompletedAt` and close every open request as `event_done` in one transaction. Never clear dues to simulate payment. |
| View a completed event | Owner can inspect history and manage link visibility. Retain the existing sharing choice. The public link, when on, shows a read-only final breakdown with **Đã hoàn tất**, actual paid and outstanding figures and no collection prompt. Bypass QR readiness for this read-only view. Reject edits, payment, reversal, refund, review processing and all QR operations until reopened. |
| **Mở lại sự kiện** | Clear `CompletedAt`, increment the collection cycle, preserve dues and all previous decisions. Resume the ordinary sharing and verification checks. Issue a fresh version only on an explicit open for a positive eligible debt. No payment from a previous cycle can be applied, including money sent while closed. The owner may verify it separately. |

Use `POST /api/host/events/{id}/complete` and `POST /api/host/events/{id}/reopen` with the expected event revision, owner session and antiforgery checks. Require a saved event, recheck ownership and current state under the writer lock, and return the latest owner view. An already satisfied action is a no-op. A stale command that would change state returns 409 with fresh figures. On each actual transition increment the revision once, update the timestamp and signal viewers after commit. No automatic close or reopen on edit, settlement, reversal, refund, clock change, restart or receipt.

The completion dialog separates its header, summary and footer actions. Warn **Các khoản chưa thanh toán sẽ được giữ lại. Sự kiện sẽ ngừng nhận thanh toán cho đến khi bạn mở lại.** Closing a running event with a pending review freezes it along with the rest of the bill. Stop payment polling and remove payment controls on completion. Keep ordinary event refresh signals available so an open page can reflect an owner’s reopen action. Reopening preserves that hold.

## Test setup and delivery contract

Start with the [local SePay setup](../../README.md#test-sepay-webhooks-locally) and an isolated mock TPBank account. Use one incoming JSON webhook with HMAC-SHA256 for the Test profile. Route it through the existing listener to `POST /api/webhooks/sepay/test`. In Test mode enable [payment code recognition](https://developer.sepay.vn/en/sepay-webhooks/cau-hinh-ma-thanh-toan) for `CPC` plus exactly nine letters or digits. Leave code filters off on this dedicated sandbox account so missing codes can be exercised. A filtered notification may be absent even when the transaction API contains the payment.

Use the existing **delivery acknowledgment** contract for this mixed probe and payment endpoint. If the webhook offers **Dùng để xác thực thanh toán**, leave it off for this shared Test endpoint. A successful delivery can represent a probe, a hold or an ignored notification. Only Campuchia’s committed ledger proves settlement. Ensure the Test token can read transactions for the selected bank account. Enable **Tự động gửi lại khi server trả lỗi** for failure tests. Review the [SePay payload and response](https://developer.sepay.vn/en/sepay-webhooks/tich-hop-webhook) and [retry conditions](https://developer.sepay.vn/en/sepay-webhooks/xu-ly-loi) when configuring the sandbox.

### Request boundary

1. Keep [ReceivingWebhook.Receive](../../src/Campuchia/ReceivingWebhook.cs) and the existing [route](../../src/Campuchia/Program.cs). Require the exact environment path, HTTPS, JSON and at most 65,536 bytes even when streamed. Bound the read time. The caller supplies no owner, event, payment decision or credentials in a query. No host cookie is required.
2. In [Receiving.Accept](../../src/Campuchia/Receiving.cs), resolve exactly one configured Google owner, active environment, callback target and readable nonempty signing secret. Reject inactive environments. Authenticate **before** parsing, payment lookup or deduplication. Retain [SePay HMAC verification](https://developer.sepay.vn/en/sepay-webhooks/xac-thuc) over the single original `X-SePay-Timestamp`, a dot and the raw body. Require one `X-SePay-Signature` in `sha256=<64 hex digits>` form, constant-time comparison and absolute clock skew at most 300 seconds.
3. Reject invalid JSON, duplicate properties and non-object roots. Preserve the difference between a missing optional value and a malformed required field. Ignore extra provider fields. Treat all bank strings as data. The signing clock establishes freshness. The bank booking time is separate.
4. Check the authenticated transaction ID against accepted probes and bank receipts before either branch can write. Dispatch diagnostics before collection. A CPC token with the reserved member segment `000` in either code or memo identifies a diagnostic. This rule also catches an expired code with trailing text. Only the exact current, unexpired probe for this owner, environment, target, account and 1,000 incoming VND can pass its check. Keep E06’s exact trimmed memo rule with matching or blank extracted code. Expired, conflicting, replayed and malformed probe attempts cannot become payments or holds. Never pass a probe from a payment. The active Live endpoint retains diagnostic behavior only.
5. For Test collection, require a positive integer `id`, `transferType`, `gateway`, text `accountNumber`, positive integer `transferAmount` and `transactionDate`. Parse whole VND as checked 64-bit integers. Parse `yyyy-MM-dd HH:mm:ss` in Vietnam time and store UTC. Accept absent or empty optional `referenceCode`, `code` and `subAccount`. An absent memo cannot prove a payment. Reject non-string values in optional text fields except JSON null. Reject a blank gateway or account. Use the private bank reference only as supporting evidence.

| Outcome | HTTP response and durable effect |
| --- | --- |
| Unknown route, insecure request, unsupported media, oversized body | 404, 400, 415 or 413 respectively. No writes. |
| Failed authentication, missing owner, inactive profile or unconfigured target | 401, including a replay with invalid headers. No writes. |
| Malformed signed collection payload, invalid direction value, ID, amount or date | 400. No successful acknowledgment or financial change. |
| Authenticated outgoing, unrelated destination, unsupported virtual account or nonmatching diagnostic | 200 `{"success":true}`. Ignore without importing bank activity or changing a bill. |
| Accepted probe, new credit, review or authenticated retry | 200 `{"success":true}` only after the appropriate transaction commits, within 30 seconds. No matching details in the reply. |
| Storage unavailable, lock timeout or failed invariant | Roll back. Return 503 without success while a response is possible. Never acknowledge an uncertain commit as successful. |

Keep the current five-second SQLite busy timeout. Budget less than 30 seconds for the whole request, including body read and lock acquisition. No remote calls or image rendering during settlement. Keep response bodies generic and uncached.

## Settling unpaid dues exactly once

Both channels call one settlement operation. The [webhook](https://developer.sepay.vn/en/sepay-webhooks/tich-hop-webhook) supplies an integer ID. The [API](https://developer.sepay.vn/en/sepay-api/v2/giao-dich/danh-sach) supplies a UUID. Store the winning source and its ID. We do not need to prove that two differently identified observations represent the same physical transfer to prevent a second credit.

### Eligibility and matching

Apply the following gates in order in a single immediate SQLite transaction. An ignored row changes no event, receipt, due, review, QR, revision or public status. A reconciliation run may count it as ignored. A valid ignored webhook receives a delivery acknowledgment.

1. Verify the source and destination. Require incoming Test funds to the authenticated owner’s TPBank account with exact text digits and no VA. Check the verified bank account UUID as well for an API row. A previously processed ID in the same environment and source is a retry. Ignore it. Log a safe reason code if the same ID carries conflicting facts. Never equate provider IDs across channels.
2. Require a full 12-character uppercase ASCII `CPC` reference in `code` and one matching token in `content`, delimited by whitespace, punctuation or string boundaries. Reject glued, truncated, repeated and conflicting tokens. Use the unique issued `PaymentRequests.Reference`. Do not infer a friend from amount, name or a predicted version. An offer without a saved request cannot settle. Ignore unrelated, ambiguous and unissued references.
3. Load the request and its owner’s event inside the lock. Ignore completed events, earlier collection cycles, pre-issuance bookings at bank timestamp precision, paid requests, requests closed for completion or review, and inactive or archived members. Sharing off alone does not close an issued request. Never require an open browser.
4. Read **all** lines for this event and member where `PaymentEntryId IS NULL AND SupersededAt IS NULL`. Include negative correction lines. Ignore an empty set, a zero or negative sum, or a member already on hold. Never count another person’s dues. Verify the signed sum against current shares less effective payments using [VerifyDues](../../src/Campuchia/Events.PaymentBreakdown.cs).
5. Apply the table in order. For an automatic settlement, the request must be open, for the current verified destination snapshot and the current cycle. Check the existing event total limit. An internal discrepancy is a rollback and retryable error.

| First applicable condition | Decision |
| --- | --- |
| Transfer exceeds the requested amount or current unpaid dues | Ignore. The payer and host handle the excess independently. Do not book any part or open a dispute. |
| Current-cycle request retired by a bill or destination change, still identifiable at the authorized account, with positive unpaid dues | Never settle against a replacement. Save the first eligible `retired` hold and suspend the affected QR. |
| Current request, transfer below the exact total | Save one `underpaid` hold and close the QR as `review`. No partial credit. Never combine smaller transfers. |
| Current request, transfer = request amount = signed total of all open lines > 0 | Settle every line once. No residual debt on these lines. |

**Why the request matters.** After Lan pays 310,000, her unpaid set is empty. A later edit can create another 310,000 due. The earlier payment still refers to a closed version. Even the same person, amount and bank reference cannot authorize paying those new lines from an old transfer.

### Transaction and race behavior

- Keep authentication and probe routing in [Receiving](../../src/Campuchia/Receiving.cs). Pass the validated observation and transaction to a shared operation in [Events](../../src/Campuchia/Events.Payments.cs). API calls finish before acquiring the write lock. Never fabricate a callback, call the manual HTTP route or open a nested transaction.
- Use `BeginTransaction(deferred: false)` for settlements, manual actions, corrections and owner completion. Recheck state after acquiring the lock. For a credit conditionally close exactly one open request as `paid`. Insert the source receipt and one positive `sepay` entry linked to the request. Conditionally link every selected still-open due to this entry, journal each update with one action ID, and check count and sum. If any write loses its precondition, roll back the entire operation and reread before deciding whether to ignore or retry.
- Reuse the write portion of `CommitPayment`. Verify due allocations and historical breakdown. For a hold, keep every due open and merge the hold into [SettlementReader](../../src/Campuchia/FriendView.cs) even without payment history. Preserve prior payments and refunds. Close any current affected QR via [CloseInvalidRequests](../../src/Campuchia/Events.PaymentQr.cs). A review remains in force until E09 resolution.
- A credit or first hold changes the event revision and time once. Update the scan counters for an API result in the same transaction. Commit before acknowledging or notifying [ShareUpdates](../../src/Campuchia/ShareUpdates.cs). On crash before commit nothing financial survives. After commit the closed request and cleared dues prevent a second effect.
- A manual payment requires a reason and the complete current due IDs as in E04. If it wins, close and link any open request. A later callback or API observation is ignored without attaching new evidence, even after reversal. A reversal issues fresh due IDs and any new QR uses a fresh reference. If the automatic payment wins, the stale manual form conflicts. Preserve exact retries of successful manual actions. Only manual entries can be reversed.
- If completion commits first, discard any pending callback or fetched API row. If payment commits first, keep the payment and require the owner to review the changed revision before completing. An edit that changes dues retires the affected QR. An edit that preserves the total and destination can keep it and settle the latest open lines. Reconfirm a stale correction preview.

[Schema details and constraints](../database-schema.md#e08-schema-changes) cover the new fields, immutable receipt evidence, unique keys and reconciliation history. Use a fresh database with the current schema.

## What people see

**Guests and owner preview.** A completed event overrides payment prompts on every surface. Clear the dialog and show **Đã hoàn tất** on completion. Keep [the shared bill](../../src/Campuchia/wwwroot/shared.js), [preview](../../src/Campuchia/wwwroot/editor.js) and [QR dialog](../../src/Campuchia/wwwroot/payment-qr.js) on the same server projection. No new public fields. Paid rows are green with **✓ Đã thanh toán**. Review rows are purple with a clock and **Đang kiểm tra · Vui lòng không chuyển thêm**. Keep expense details expandable. Remove `qrKey`, the row action, payment fields, image, object URL and **Lưu ảnh** together. Keep the dialog open with the new status. A saved PNG remains outside the app’s control.

**Counts and actions.** Only `due` rows count toward friends still to pay. A running event stays **Đang diễn ra** even with zero payable rows. Completed events show zero actionable payments. The owner's **Còn phải thu** includes the full outstanding debt of held members. Their rows are excluded from settled progress. Block ordinary confirmation, refund recording and reversal for the affected member in UI and server checks. Keep corrections available on running events. Preserve the hold across edits, removal and reload.

**Current data.** Keep the E07 visible five-second QR check, focus, visibility return, restored page, reconnect and **Kiểm tra trạng thái**. Extend the five-second fallback to visible shared lists and open previews even with no dialog. Coalesce requests per view, stop when hidden or closed, use five-second fetch deadlines and discard outdated responses, including pending downloads. Revalidate on return before showing a QR. Never issue a replacement while polling. On a healthy connection target **within ten seconds of commit** for every active view, including a missed update signal. Bank delivery time is separate. Preserve expanded rows and keyboard focus. Keep the E07 pending warning, offline retry and 404 clearing behavior.

**Owner tools.** Refresh visible saved event totals and open payment history using existing authenticated GETs on focus and the same five-second schedule. Refresh **Sự kiện** when shown. Compare saved revisions before replacing editor state. Preserve unsaved input and show **Số dư đã thay đổi. Vui lòng kiểm tra lại.** when a pending action is stale. Require fresh figures before submitting. A changed preview must be reconfirmed. Never silently rebase a pending command.

Extend `GET /api/host/events/{id}/payments` and [payments.js](../../src/Campuchia/wwwroot/payments.js) with **SePay · Tự động**. Use a left join to accounts so system rows remain visible. Show amount, member, booking and recording times, original allocation and optional bank reference to the owner. Disable `canReverse` for automatic entries and enforce this on POST. Reject `sepay` and system-only fields in host input. No receipt, reason, reference, callback, sender or credential data in shared JSON, streams, error messages, URLs or logs. Preserve owner checks, antiforgery and E07 shared access checks. For a visible paid or held member, stale QR open, status and image routes return 409 without details. A completed event with sharing on rejects QR operations with 409 `event_done`. Hidden events still return 404.

## Automatic recovery after a webhook outage

**Example.** At 18:00 Wednesday the app starts after being offline since Monday. With the default limit, the earliest permitted query is Tuesday 18:00. A Wednesday 09:05 payment can settle automatically. A Tuesday 09:05 payment is outside the window. Record the skipped interval and allow the host to verify older payments manually. Never keep paging backwards to Monday.

### Scope and schedule

- Start a .NET `BackgroundService` after database initialization. Run immediately on startup, when Test access becomes usable again and every 15 minutes. Use the same algorithm each time. Do not block HTTP startup or depend on a browser or CLI listener. Keep signed callbacks as the immediate path.
- Resolve the configured owner and active verified Test destination. Extend [SePay.Find](../../src/Campuchia/SePay.cs) to retain the [bank account UUID](https://developer.sepay.vn/vi/sepay-api/v2/tai-khoan-ngan-hang/danh-sach) and snapshot it on issuance. Require a readable token with transaction access. A changed UUID retires the old destination. Never scan Live. Recheck profile revision, owner and account before each write. Discard stale results after a change.
- Select only running events with issued payment requests for eligible unpaid dues. Exclude prior cycles and completed events before scheduling work. Skip the provider call if no eligible requests exist. The bank API is account-wide, so an unrelated or completed event’s transfer can appear in a page for another event. Ignore it without persisting a receipt or changing the event. Recheck lifecycle under the writer lock even for rows already fetched.
- Use [SePay transaction reconciliation](https://developer.sepay.vn/en/sepay-webhooks/doi-soat-giao-dich). Delivery history, CLI filters and the provider retry period establish no guaranteed retention window. The hard limit is a Campuchia setting. A dropped or disabled webhook can still have a retrievable bank transaction.

### Hard limit and checkpoint

Set `SePay:ReconciliationLookbackHours` to a positive whole number, default **24**. Reject zero, negative, malformed or overflowing values. Never interpret them as unlimited. Use UTC instants at whole-second precision and convert to Vietnam time only for API parameters.

1. Capture `end` once at the start of the run. Let `cutoff = end − configured hours`. Find the earliest relevant request issuance and the latest successful `PeriodTo` for the same owner, Test environment and bank account UUID.
2. For the first run start from earliest relevant issuance. Otherwise use the later of earliest issuance and the last successful end minus a proposed 15-minute overlap for delayed postings. Always set `start = max(cutoff, candidate start)`. Clamp an older checkpoint even after a crash, account reactivation or long outage. If the checkpoint is in the future, report clock skew and never query a reversed window. For example, a successful scan ending at 17:40 followed by a run at 18:00 normally checks from 17:25 through 18:00.
3. Keep `[start, end]` fixed for every page. Enforce the bounds again on returned booking times. Never issue an unbounded `since_id` query or split an older gap into extra runs. Each retry recomputes the cutoff from its own start. A booking exactly at the cutoff is eligible. One second earlier is excluded.
4. Set `Truncated` if relevant unscanned history predates the cutoff. A clipped overlap alone is not a gap. Show **Chỉ kiểm tra giao dịch trong 24 giờ gần nhất** using the configured hours. The host can independently verify earlier payments and confirm exact dues under E04. This limit applies to reconciliation. Signed incoming webhooks still require fresh signing headers, a valid booking for the current request and all the usual eligibility checks.

### API query

Use the server-side Bearer token and fixed [sandbox host](https://developer.sepay.vn/en/sepay-api/v2/gioi-thieu) with the [v2 transaction list](https://developer.sepay.vn/en/sepay-api/v2/giao-dich/danh-sach). Encode the following parameters. Do not log URLs or responses.

```http
GET https://userapi-sandbox.sepay.vn/v2/transactions
    ?bank_account_id=<verified-account-uuid>
    &transfer_type=in
    &transaction_date_from=<inclusive-start-in-Vietnam-time>
    &transaction_date_to=<inclusive-end-in-Vietnam-time>
    &transaction_date_sort=asc
    &per_page=100
    &page=<page-number>
```

Validate `meta.pagination` and read every page. Never filter by `webhook_success`. Map `bank_account_id`, `bank_brand_name`, `account_number`, `transfer_type`, `va_id`, `transaction_date`, `amount_in`, `transaction_content`, `code` and `reference_number` into the same settlement rules. Ignore diagnostic rows. No API row can pass a signed probe. Never retain the personal feed.

### Every run has a result

Insert a [ReconciliationRuns](../database-schema.md#reconciliationruns) row before provider access. Retain trigger, account scope, actual window, configured limit, truncation, start and finish times, status, counts and safe failure reason. Record skips even if no query runs. Only one scan runs per profile. Under the proposed single-server deployment, mark any unfinished run interrupted on startup before taking new work.

Update the counters for each processed row atomically with its effect. Record a successful empty scan. Advance the checkpoint only through a successful run after every page commits. On failure keep the old checkpoint and already settled dues. A retry rechecks those dues under the same hard limit. No existing result is overwritten by a later attempt.

Pace calls with account checks under [SePay’s rate limit](https://developer.sepay.vn/en/sepay-api/v2/xac-thuc). Use bounded reads, deadlines, `Retry-After` on 429 and backoff on transient failures. Show **Đối soát giao dịch** with last success, active scan, capped history or safe failure guidance in owner settings. Flag token and permission errors separately from signed delivery. Do not expose the transaction list.

The first view shows **Đang chờ ngân hàng xác nhận. Giữ nguyên số tiền và nội dung chuyển khoản.** After an explicit status check while pending, show **Chưa nhận được xác nhận. Nếu bạn đã chuyển khoản, vui lòng không chuyển lại. Hãy liên hệ người tạo nhóm.** Browser polling reads only Campuchia. A previously saved image may still be used outside the app. The ten-second display target starts when a valid credit commits.

## Release boundary

Log only safe outcome and failure codes, environment, trace ID and latency. Track counts of credits, reviews, ignored deliveries, retries and failures. No public replay endpoint or background reprocessing of held money in E08.

Complete the [verification plan](acceptance.md#verification-and-evidence). Before any future Live release, finish E09, review filters and retention for the personal account, verify the Live recipient, API and signed delivery independently, and exercise recovery, failure alerts and reconciliation with a host-approved test. E08 authorizes no Live changes.
