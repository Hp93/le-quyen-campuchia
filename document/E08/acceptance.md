# E08 · Acceptance criteria for automatic transfer confirmation

**Acceptance criteria.** Verify these outcomes against E08. Use synthetic fixtures and SePay Test mode only. No real transfers.

[Solution design](solution.md) · [Decisions for review](solution.md#decisions-proposed-for-review) · [E08 scope](../EPICS.md#e08--confirm-incoming-transfers-automatically) · [Spec tests](../Bill-Sharing-Spec-v0.2.md#8-acceptance-tests)

## Review walkthrough

1. Open the example bill on two signed-out phones. Open Lan’s **310.000 ₫** Test QR on both. In another session open the owner’s payment history.
2. Deliver signed transaction 81001 below. Within ten seconds of commit both phones show **✓ Đã thanh toán** with no image or save action. The owner sees one system payment, **310.000 ₫** received and **460.000 ₫** left to collect.
3. Close every page. Replay 81001 concurrently, restart the server against the same database and replay it again. Reopen the bill. The payment, bank receipt, balances, update time and QR versions are unchanged.
4. Deliver the same amount and reference with new ID 81002. Lan remains paid. Her original dues are cleared. Ignore the second transfer without a new credit or review.
5. On a fresh copy, send **200.000 ₫** then **110.000 ₫** for Lan. One hold, zero credited and no replacement QR. Minh and An can still pay.
6. On another fresh copy, stop the app after opening Lan’s QR. Make the simulated transfer with the listener disconnected. Start Campuchia with no browser open. Verify the original payment is recorded automatically via the transaction API. A later matching webhook has no effect. Settle the other two friends, then complete and reopen the event as the owner.

## Repeatable setup

Start every independent case on a fresh SQLite database with a controlled clock. Reuse [E07 fixtures T, B and Q](../E07/acceptance.md#fixtures-and-evidence). Use the real settlement reader and HTTPS endpoints. Do not inject a paid or review view to prove receipt processing. In webhook-only cases keep the fake transaction list empty unless specified.

| Fixture | Saved state |
| --- | --- |
| B | Verified Test recipient `0012345678`. Published `TAP1` with Hùng `000`, Lan `001`, Minh `002` and An `003`. Total 1,040,000, host 270,000 and collect 770,000. No issued requests. |
| Q | B after explicitly opening Lan `CPCTAP100101`, Minh `CPCTAP100201` and An `CPCTAP100301`, for 310,000, 310,000 and 150,000. Save the three keys. Issue at 09:00 Vietnam time on 27 December 2026. |
| P | Q after committing 81001. Lan’s three due lines of 150,000, 120,000 and 40,000 link to one entry. |
| M | Q after manual **Chuyển khoản đã xác minh** for Lan, 310,000, 09:05 Vietnam time, reference `TEST81001` and a private reason. |
| H | Q after 200,000 for Lan with a distinct ID. One member hold. No payment entries. |

### Signed fixture

Send the following synthetic JSON to `POST /api/webhooks/sepay/test`. For each attempt generate fresh `X-SePay-Timestamp` and `X-SePay-Signature` from the exact UTF-8 bytes using the test secret and [SePay’s signing format](https://developer.sepay.vn/en/sepay-webhooks/xac-thuc). Start delivery at 09:05:30 Vietnam time. Sign independently of application code. Change one variable at a time and sign again except when testing tampering. Use a new ID for each distinct transfer.

```json
{
  "id": 81001,
  "gateway": "TPBank",
  "transactionDate": "2026-12-27 09:05:12",
  "accountNumber": "0012345678",
  "subAccount": "",
  "transferType": "in",
  "transferAmount": 310000,
  "code": "CPCTAP100101",
  "content": "CPCTAP100101",
  "referenceCode": "TEST81001"
}
```

**Evidence for every case.** Compare HTTP status and body, bank receipt decision and links, effective entries, open and allocated dues, journal actions, request states, event revision and time, owner history and shared projection. Verify changes after reopening the database. For a successful webhook delivery expect HTTP 200 with `{"success":true}` within 30 seconds and only after commit. Verify actual settlement separately.

## L · Owner-controlled completion

| ID | Exercise | Required result |
| --- | --- | --- |
| L01 | Settle everyone on Q. Also test a published zero-cost event and a running draft. | Published events still show **Đang diễn ra**, with zero payable friends. The paid example shows 3/3 settled. The draft stays **Bản nháp**. Nothing sets `CompletedAt` automatically. |
| L02 | Open **Hoàn tất sự kiện** on Q and cancel. Then confirm. Repeat with an outstanding refund or review. | Show actual outstanding obligations and warning. Cancel writes nothing. Confirm sets completion time, increments revision once and closes every open request as `event_done`. No payment, waiver, refund or allocation. Existing holds and history remain. |
| L03 | On a completed Q event send a valid webhook, submit a manual payment and try to edit, reverse, refund or access QR open, image and status. Repeat on a completed paid event. | Authenticated notification is acknowledged and ignored. Owner writes requiring a running event conflict. The public breakdown remains read-only when shared, shows **Đã hoàn tất** and has no actions or QR fields. QR operations return 409 `event_done` while shared. Sharing off still returns 404. |
| L04 | Reopen the completed Q event, then inspect and explicitly open Lan’s request. Replay a payment made while closed. Repeat after another close and reopen. | Each reopen increments the cycle once. Original 310,000 is still due. No automatic issuance. Lan receives `CPCTAP100102` and then `CPCTAP100103` on explicit opens. Earlier-cycle transfers cause no credit, review or suspension. The current exact request can settle. |
| L05 | Reopen a fully paid event. Add the taxi only after reopening. Repeat with a private draft. | Paid history survives. Reopening alone creates no new debt or QR. The taxi creates only the two 40,000 dues. Sharing choice never changes automatically. The draft remains private. |
| L06 | Attempt both commands as guest, another owner or without antiforgery protection. Retry a successful command and submit a stale completion from before a reopen. | Deny unauthorized commands. Repeated target state is a no-op. Reject a stale state change with 409 and current data. No duplicate revision, time change, notification or version consumption. |
| L07 | Race completion against payment, QR opening and an API page already in flight. Force both commit orders. | If completion wins, nothing can credit or issue a QR. If payment wins, retain exactly one payment and reject the stale completion for renewed confirmation. An already issued QR closes in the completion transaction. No late image can restore payment controls. |
| L08 | Complete every event, restart, then schedule a scan. Add a different running event on the same account and return transfers for both. | No provider calls when all events are done. Save skipped runs. In a mixed response only the running event is eligible. No completed event receipt, review, payment, mutation or refresh signal. |

## A · Intake and isolation

| ID | Exercise | Required result |
| --- | --- | --- |
| A01 | Send the Q fixture with no session, then repeat on a fresh Q with JSON whitespace, reordered keys and Vietnamese text around a delimited memo token. Sign the actual bytes. | Both settle once. Booking time is `2026-12-27T02:05:12Z`. Recording time comes from the server. Empty bank reference also permits automatic credit. |
| A02 | Omit, duplicate or corrupt either signing header. Try a wrong or missing secret, a different environment’s secret, altered body, ambiguous owner and unconfigured target. Repeat with an already credited ID. | 401 before matching. No new receipt, probe success, payment, revision, review, closure or signal. No authentication details in the body. |
| A03 | Sign at ±300 and ±301 seconds from the server clock. Separately replay a missed transfer booked yesterday after issuance, with fresh headers today. | Both 300-second boundaries pass. Both 301-second cases return 401. An old booking date alone does not reject a fresh delivery. |
| A04 | Use unknown environment, HTTP, wrong media type, declared or streamed 65,537 bytes, malformed JSON, duplicate keys or array root. Try a valid 65,536-byte JSON body. | 404, 400, 415, 413 or 400 as appropriate. No writes on failure. The exact limit passes with a valid signature. |
| A05 | Remove a required payment field. Try zero, negative, fractional, quoted or overflowing ID or amount, invalid date, numeric account, non-string VA and unknown direction. | 400, no writes. Resending a corrected, freshly signed fixture with the original unused ID can succeed. |
| A06 | Try `out`, another bank, wrong owner or account, dropped leading zeros or a VA with Lan’s code. | Ignore without bank receipt, hold, credit, public change or disclosure. |
| A07 | Run the E06 probe with and without extracted code. Repeat expired, superseded, wrong-amount and conflicting probe cases. Send a normal payment while a probe is pending. Reuse an accepted ID across branches in both orders. | Only the current valid probe passes once. Diagnostics never create bank receipts, holds or credits. The payment never passes the diagnostic. A used ID cannot pass another branch. |
| A08 | Use an inactive environment, then an active Live profile with its own valid probe and a payment-shaped callback. | Inactive route returns 401. Live diagnostics still work. No Live payment intake, request issuance, Test receipt collision or bill update. |

## B · Matching and exceptions

| ID | Exercise | Required result |
| --- | --- | --- |
| B01 | Deliver 81001 to Q. Repeat independently with Minh’s code and memo, same amount. | Exactly the referenced person is paid. One `credited` receipt and one `sepay` entry linked through the paid request. All three lines and their journal updates point to that entry and action. Event revision advances once. Two friends owe 460,000. Other request IDs, amounts and keys stay unchanged. |
| B02 | On B send a predictable first code before issuance. Try unknown event, member or version. Issue the missing request later and replay the earlier booking. | No inferred assignment, receipt, payment, QR change or hold. The pre-issuance booking cannot settle a later request. |
| B03 | Try a complete issued reference with bank text, glued letters, repeated copies, and a blank or different extracted code. Also try an absent memo, a truncated reference, and two eligible issued references in one memo. | A memo containing exactly one eligible issued reference can settle. Missing, partial and ambiguous matches leave dues open. |
| B04 | Send 200,000 for Lan, then 110,000, then 310,000 under distinct IDs. | First short transfer creates one hold and closes the QR. Later observations cannot clear the hold. No credit. Lan still owes 310,000. No partial QR or addition of transfers. |
| B05 | On H rename Lan, change her share and remove her through corrections. Attempt an ordinary confirmation during the hold. | Hold persists across edits and restart. No affected QR or ordinary settlement while held. Archived identity and unaltered financial history remain. Other friends can pay. |
| B06 | Change Lan’s due to 350,000, open version `02` and deliver the unpaid retired version `01`. Repeat after removal or with no unpaid dues. | With an active member and positive eligible debt, the old request causes one retired-code hold. Preserve prior closure and suspend the replacement. Removed members and cleared dues are ignored. |
| B07 | Change destination, reverify and open a replacement. Send a payment to the unrelated old account. | No credit against the new account and no change to the new request. Preserve old request history. |
| B08 | Turn sharing off after Q. Independently pause availability by repeating account checks without changing destination. Deliver the signed payment. | Credit once in each case. Never change the sharing switch or pass a check. While blocked, public page, data and QR routes remain 404. Restoring access shows the saved result. |
| B09 | Pay all three correctly. Then send another 310,000 using Lan’s old code with a different provider ID, different time and no bank reference. | Still running. One payment for Lan, 770,000 received in total, zero due, 3/3 paid. No duplicate review, extra receipt, balance, revision or signal. |
| B10 | Send 320,000 for Lan’s 310,000 request through each source. Repeat the scan. Then let the host resolve it externally and record full verified payment. | Initially zero credited, all dues unchanged, same QR, no hold, receipt, refund, carry-forward or resolution workflow. Manual confirmation requires a reason and settles only 310,000 once. |

## C · Manual payments and corrections

| ID | Exercise | Required result |
| --- | --- | --- |
| C01 | On M deliver 81001 through webhook and API. Repeat after new expenses. | Ignore both. Preserve exactly one manual payment, actor, reason, time and allocation. No new bank receipt, attachment, revision, hold or change to new dues. |
| C02 | After Lan’s first 310,000 payment add a new 310,000 expense for her alone. Open version `02` and replay version `01` from either source. | The equal amount cannot make the old transfer eligible. No hold or credit. Only a payment against version `02` can clear the new dues. |
| C03 | Submit manual confirmation with no reason. Then race a valid verified-bank submission against 81001, forcing each order. Retry the same successful manual command. | Missing reason rejected. Bank first gives one automatic entry and a stale manual conflict. Manual first gives C01. A manual retry returns the original entry. No duplicate allocation. |
| C04 | Reverse a manual payment with a reason. Open the new request and replay the original transfer. Attempt direct reversal of a system entry on P. | Reversal preserves original links and creates fresh dues and version `02`. The old transfer has no effect. No reverse control for automatic entries and server rejects a forced attempt. |
| C05 | On P reduce karaoke to 270,000. Record the full 30,000 refund and later increase Lan’s share to 300,000. | Lan first has a 30,000 refund and no QR. After refund, net repaid is 280,000. Next QR requests only 20,000. Original bank receipt, historic allocation and refund remain intact. |
| C06 | On P reduce karaoke to 270,000 and add a 120,000 taxi shared by Hùng, Lan and Minh before recording any refund. Lan now has a −30,000 adjustment and a +40,000 expense. Use its newly issued 10,000 request. | Both signed lines link to one 10,000 entry. The prior payment stays effective. Per-expense and per-member balances reconcile. |

## D · Concurrency and recovery

Use separate HTTPS clients and SQLite connections. Coordinate the writers at the transaction boundary so both commit orders are exercised. Assert persisted state after each operation. A test that merely accepts either result from a single race is insufficient.

| ID | Exercise | Required result |
| --- | --- | --- |
| D01 | With all pages closed, release ten identical signed deliveries at once against Q. Restart on the same database, replay with fresh headers and reopen both phones. | One receipt, one entry, one set of due links and journal updates, one request closure and one revision increment. Every completed retry acknowledges. Both phones show Lan paid, Minh still owes 310,000. |
| D02 | Replay a held receipt after an edit. Replay a credited ID with a changed amount or member and a valid new signature. | Original decisions remain final. No additional receipt, credit, review, notification, timestamp or revision change. A conflicting payload produces a safe diagnostic. |
| D03 | Race two distinct exact transfers. Repeat with an underpayment and an exact payment, forcing both orders. | Two exact transfers give one credit and one ignored result. A short payment first gives one hold and zero credit. Exact first clears the dues, so the short transfer is ignored. |
| D04 | Preview a 120,000 taxi for Hùng, Lan and Minh on Q. Commit 81001 before saving the preview. | Old save returns 409 and latest figures. Require renewed preview and confirmation. Final dues are Lan 40,000, Minh 350,000 and An 150,000. Collect 540,000. Lan and Minh advance to `02` on next open. An keeps `01`. |
| D05 | Commit the taxi first, then deliver 81001. Race opening the replacement against the callback. | One uncredited receipt for Lan, due 350,000 under review. Minh owes 350,000 and An 150,000. Collect 850,000. No open request survives for Lan, regardless of which operation won. |
| D06 | Before delivery, replace Lan’s ice cream due in one edit. Change the expense from Lan and Minh at 80,000 to Hùng, Lan and Minh at 120,000. | Lan’s original code stays valid. Credit 310,000 against the latest lines of 150,000, 120,000 and 40,000. The ice cream breakdown now includes three participants. The superseded due stays unlinked. |
| D07 | Force lock timeout, storage failure or reconciliation failure. Interrupt after receipt insertion, after due linking and immediately before commit. Repeat for a member hold. | No partial changes, success acknowledgment or signal. A responsive server returns 503. After recovery a fresh signed replay of the missed transaction produces the single expected outcome. |
| D08 | Drop the response and update signal immediately after commit. Restart, then replay the same ID through the normal endpoint. | Durable decision is visible without another write. Retry succeeds without repeating any side effect. No browser, background task or operator database edit is needed to finalize the payment. |

## R · Automatic recovery and reconciliation

Use Q, a controlled clock, the real hosted worker and a fake HTTPS SePay API. Simulate the bank booking even when **zero callbacks reach the server**. No host session, open browser, CLI process, manual replay or operator action may be necessary for R01–R05. Follow the [recovery design](solution.md#automatic-recovery-after-a-webhook-outage). Record outbound requests with credentials redacted, checkpoint changes and persisted results. Use simulated time for long intervals.

**API fixture.** Give the verified TPBank account a synthetic UUID. Return a v2 transaction with a different synthetic UUID, the same account UUID, `account_number`, `bank_brand_name`, `transaction_date`, `amount_in`, `code`, `transaction_content` and `reference_number` corresponding to the [signed fixture](#signed-fixture), `transfer_type=in`, `amount_out=0` and no VA. Use real v2 pagination shape. Vary `webhook_success` across 0, 1 and null. The API UUID and webhook integer 81001 describe the same transfer for this test.

| ID | Exercise | Required result |
| --- | --- | --- |
| R01 | Stop Campuchia after Q. Book Lan’s payment during downtime. Restart one hour later with no webhook ever delivered. | Startup automatically queries the sandbox for the verified account and credits Lan once. The entry keeps the bank time, the later recording time and the original three due lines. Reopening shows 460,000 left and no Lan QR. Restart again and nothing is credited twice. |
| R02 | Leave the site running but stop the listener or filter the notification at source. Book a payment just after a completed scan. Check the pending page. | The first view shows the waiting message. An explicit status check adds the warning against paying again. Browser polling makes no remote bank calls. The next scheduled run starts within 15 minutes, even with all pages closed. An API-only transfer settles once. Visible pages refresh within ten seconds of commit. |
| R03 | With requests issued four days ago, start after a three-day outage at Wednesday 18:00. Test Tuesday 17:59:59, Tuesday 18:00:00 and Wednesday 18:00:00 on separate copies. Repeat without a checkpoint. | Default earliest query is Tuesday 18:00:00. Reject even a returned row one second earlier. Both inclusive boundaries are eligible. Record truncation. No follow-up request can fetch the older gap. |
| R04 | Return 205 rows in three pages, including repeated boundary rows and a payable transfer on page three. Also test a posting inside the overlap. | Every page uses the same bounded inclusive dates, account and incoming direction, with ascending order and at most 100 rows. No unbounded cursor fallback. Only one settlement per eligible request. |
| R05 | Process a transfer API first, webhook first and concurrently, with different ID formats and blank bank references. Repeat with an underpayment and a manual confirmation. | Only the winning source ID is stored on the one credited or held receipt. Cleared dues and existing holds prevent a second effect. A prior manual confirmation has no new receipt. An expired signature still returns 401. |
| R06 | Use two API UUIDs or two webhook IDs with the same paid request. Vary booking time and bank reference. | No secondary matching or identity guess is needed. Ignore all observations for the paid request. No additional credit, inspection case or change to the event. |
| R07 | Commit page one, then timeout, crash, return 503, send malformed pagination or fail a database write on page two. Restart or restore service. Run two workers against the same account. | Already committed receipts survive. Do not advance past the missing page. Retry only the portion still inside the cap and flag any lost coverage. Retry automatically without double effects. Only one active scan per account. HTTP startup, valid callbacks and manual payments remain available. |
| R08 | Simulate 429, then 401 or 403. Correct credentials and reverify. Repeat after downtime longer than the configured limit. | Honor pacing and backoff. Save each outcome and display safe owner guidance. Resume automatically within the current cap. Never scan the excluded period. |
| R09 | During a scan switch profile, rotate the token or change the receiving account. Return delayed data from the previous request. Test another owner, wrong bank or UUID, outgoing, VA, diagnostic, pre-issuance and Live records. | No stale writes or checkpoint crossover. No Live calls, diagnostic verification, unrelated receipt, payment or public change. Verify the new destination before scanning it. Resume the original account from its own progress when eligible again. |
| R10 | While the API call is in flight, confirm Lan manually, save the taxi edit, switch sharing off, or complete the event in independent runs. | Recheck state at commit. Expect C01, D05, B08 and L07 respectively. No stale writes. |
| R11 | Keep a payment beyond the hard limit or unavailable from SePay. Verify it independently and record the exact full dues under E04. Then deliver a valid callback. | One manual payment only. Never fabricate bank evidence or accept an unsupported sender claim. The delayed observation is ignored. |
| R12 | Inspect owner settings, guest output, logs and persistent state before and after recovery. Remove the Test listener entirely and repeat R01. | The owner sees synchronization status and last scan time separately from webhook verification. No bank feed, token, provider URL, cursor, account UUID or private evidence leaks. A new signed probe is unnecessary to recover an existing request. |
| R13 | Set the limit to 6 hours. Test first scan, restart, retry and reactivation. Try zero, negative, fractional and invalid configuration. | No interval exceeds six hours. Invalid settings fail validation. A retry recomputes the cutoff. A checkpoint 20 minutes ago normally reads the past 35 minutes including overlap, bounded by issuance. |
| R14 | Run startup, scheduled, verified and retry scans. Include empty success, skipped, failed, interrupted and successful cases. Check an API response with one credit, one new hold and three ignored rows. | Retain each attempt. Successful counts are 5 retrieved, 1 confirmed, 1 review and 3 ignored. A successful empty scan advances the checkpoint. Skipped, failed and interrupted runs preserve prior progress. No duplicate changes on restart. |
| R15 | Create a successful checkpoint 10 minutes ago for account A. Run against a newly verified account B with earlier issued requests and a separate prior checkpoint. Re-enable A. | Use each account’s own latest successful end, bounded by the hard cutoff and relevant issuance time. No cross-account checkpoint or event mutation. |

## U · Views and privacy

| ID | Exercise | Required result |
| --- | --- | --- |
| U01 | Keep two guest pages, owner preview, saved editor and payment history visible. Open Lan on one phone and expand her row on the other. Deliver 81001. Repeat without update signals. | Within ten seconds of commit on a responsive connection, all show the current result without reload. Lan is green with **✓ Đã thanh toán**. No QR action, image, fields or download survives. Expense detail stays accessible. Owner sees **SePay · Tự động**, 310,000 received, 460,000 outstanding and 1/3 settled. |
| U02 | Repeat U01 with a short payment. Retry the saved QR key against open, status and image after each outcome. | Purple clock and **Đang kiểm tra · Vui lòng không chuyển thêm**, no payment action. For an accessible bill the old routes return 409 with `review` or `paid` as appropriate and no payment details. A revoked bill returns 404. |
| U03 | Instrument fetches with a controlled browser clock. Hide, restore, focus, reconnect, use back/forward restore and select **Kiểm tra trạng thái** while pending. | Visible checks every five seconds and immediate checks on return or request. No overlapping periodic calls or polling hidden or closed views. No newly issued request from refresh. Pending text includes **Nếu bạn đã chuyển khoản, vui lòng không chuyển lại.** |
| U04 | Stall a response beyond five seconds, go offline during image save or delay an old success until after the paid response. Switch member while a previous request is pending. | Clear stale image and fields, disable saving, offer Vietnamese retry guidance and revalidate on reconnect. No late response restores an invalid QR or triggers a download. A previously saved file remains on the device. |
| U05 | Keep an unsaved owner form, correction preview or manual confirmation open during a credit or hold. Reopen **Sự kiện**. | Preserve typed input and show changed figures. Stale actions cannot silently commit. Event list, detail and history agree. A fresh confirmation is required for changed figures. |
| U06 | Inspect guest HTML, data, QR failures, stream, logs and browser storage using synthetic private markers. Try owner history as guest or another owner, a forged `sepay` manual request and an unsigned replay. | No private markers, raw payloads, headers, secrets, provider IDs, review reasons or bank evidence leak. Recipient details remain confined to eligible QR responses. Unauthorized writes and reads fail. Only the owner sees payment evidence. |
| U07 | At 360 px and desktop use a 48-character Vietnamese name, keyboard navigation and a screen reader while a QR becomes paid or held. | Readable whole VND, no clipped names or horizontal scrolling. Status is announced with text and icon. Focus stays usable when actions disappear, Escape closes the dialog and focus returns to an available control. |

## Verification and evidence

- **Offline suite.** Add matching and boundary tests, then run the [repository checks](../../README.md#run-the-checks) with signed fixtures through [TestHost](../../tests/Campuchia.IntegrationTests/TestHost.cs). Extend [browser checks](../../tests/browser_check.py) for U01–U07. Keep external calls disabled by default. Repeat E04–E07 regressions, including the independent [E06 probe tests](../../tests/Campuchia.IntegrationTests/ReceivingTests.cs).
- **Sandbox exercise.** Use an opt-in HTTPS instance with a fresh database and the [Test setup](solution.md#test-setup-and-delivery-contract). Complete all three verification checks. Publish the example and open Lan’s QR. Use [Mô phỏng giao dịch](https://developer.sepay.vn/vi/tien-ich-khac/test-mode/mo-phong-giao-dich) for one incoming 310,000 transfer with the full message. Verify the extracted code and owner history. Replay the same transaction from SePay delivery history, then simulate a separate transfer using the old message. Expect one credit and no hold. On a fresh instance stop both the app and Test listener, simulate a payment for an issued request, then restart the app alone. Verify the API-only recovery, original booking time, checkpoint and one credit before reconnecting the listener. Independently exercise the reverse order. Confirm different provider IDs still produce one settlement. Manual replay may be used to test late delivery only after recovery has succeeded. Keep the [existing no-event sandbox test](../../tests/Campuchia.IntegrationTests/SePaySandboxTests.cs) independent.
- **Review record.** Report case IDs, commit order, before and after counts, reconciliation results, observed HTTP status, commit-to-display latency with and without signals, browser and phone details, and redacted sandbox outcomes. Use synthetic screenshots. Record missing prerequisites as unverified. E08 sign-off requires the offline, browser, phone and sandbox checks. No Live test is part of this approval.

| [Assigned specification tests](../EPICS.md#acceptance-coverage) | Evidence |
| --- | --- |
| 08 · Full payment and concurrent retry | B01, D01–D03, U01 |
| 10 · External overpayment handling | B10 |
| 15 · Manual confirmation and late delivery | C01–C04, U01–U02 |
| 16 · Untrusted and unrelated notifications | A02–A08, U06 |
| 17 · Payment and correction races | C03, D04–D06, U05 |
| 19 · Reopening and new dues | L01–L08, C02, D04 |
| 27 · Refund and owner-controlled completion | C05, L01–L05 |
| 34 · Closed browsers, replay and ignored second transfer | B09, D01–D03, D07–D08, R01–R15 |

The owner’s E08 rules replace the earlier expectations for tests 10, 19, 27 and 34. B04–B07 also cover the intake side of tests 09 and 14. [E09](../EPICS.md#e09--resolve-underpayments-and-retired-requests) completes private resolution and tests 24–25. E08 never clears a hold through a replay or a normal manual action.
