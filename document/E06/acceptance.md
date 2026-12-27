# E06 · Acceptance criteria for TPBank and SePay setup

**Proposed for review.** These are expected outcomes for implementation. The principal test starts with no events. Use the [local SePay CLI setup](../../README.md#test-sepay-webhooks-locally) for the provider walkthrough. Passing E06 leaves all collection features disabled.

[Solution design](solution.md) · [Decisions for review](solution.md#decisions-proposed-for-review) · [E06 scope](../EPICS.md#e06--configure-and-test-tpbank-and-sepay) · [Spec tests 30–32](../Bill-Sharing-Spec-v0.2.md#8-acceptance-tests)

## Review walkthrough

1. Sign in as the owner on a fresh database. Open **Tài khoản → Tài khoản nhận tiền**. Save **NGUYỄN VĂN AN** and `0012345678`. Reveal, hide, reveal again and close. Reopen to see **•••• 5678**.
2. Save separate Test credentials. Run **Kiểm tra tài khoản**. Inspect the sample and see a matched name. The two SePay results are still unchecked.
3. Run **Kiểm tra SePay** against the active account. Withhold the callback. See a successful API lookup, then a webhook timeout with retry instructions. No payment is possible.
4. Retry. Simulate the displayed message on the same sandbox account. Close all pages before delivery. Reopen and see three successful Test checks with their times, an empty event list and no collection QR.
5. Switch to **Chính thức**. See empty Live settings. Switch back to Test. The masked recipient and saved-key indicators return. All three checks need to run again.

## Repeatable test setup

Use a fresh SQLite database, controlled UTC clock, test identities, protected test keys and a fake SePay HTTP handler. Block real outbound calls in the default suite. Only the opt-in sandbox test contacts SePay. Each case starts independently unless it specifies a sequence.

| Fixture | Values |
| --- | --- |
| A · owner | Configured Google owner with two browser tabs. B is a separate admitted test identity for isolation. Also use a guest and a valid Google identity outside the allowlist. |
| T · Test | TPBank, `0012345678`, `NGUYỄN VĂN AN`. Fake v2 response contains a single matching `personal` account with `active=1` and `connection_type=api`. Include another bank with the same number and another TPBank account ending in `5678`. |
| L · Live double | TPBank, `0098765432`, different beneficiary and two independent fake keys. No real credentials or Live delivery. Use a distinct token and signing secret for every profile. |
| P · pending | A has T selected, a recipient pass, API pass and a pending webhook check. Use the generated code from the current snapshot. Sign the exact UTF-8 body with the Test secret using the [SePay headers](https://developer.sepay.vn/en/sepay-webhooks/xac-thuc). |
| V · verified | Complete P with the signed matching body. All three checks pass. Record configuration revision, destination version, check timestamps and accepted probe ID. |
| E · event regression | Separately seed the [E05 example](../E05/acceptance.md) with Lan's 310,000 ₫ manual receipt and two viewers. Expect 460,000 ₫ still to collect and zero refund. Keep a private draft alongside it. |

Illustrative signed body for P if the allocated code is `CPC7K2Q000B9`. Use a unique positive test ID for each new delivery. Generate signatures independently of the implementation being tested.

```json
{
  "id": 92704,
  "gateway": "TPBank",
  "accountNumber": "0012345678",
  "transferType": "in",
  "transferAmount": 1000,
  "code": "CPC7K2Q000B9",
  "content": "CPC7K2Q000B9"
}
```

**Invariant for every case.** Compare the committed event, member, due, payment, journal and sharing records before and after each E06 action. No event creation, status, revision, timestamp, balance, history, stream notification, payment request, bank receipt or review change is allowed. A successful probe writes diagnostic evidence only. No browser or server initiates a transfer. Repeat with E for both successful and rejected deliveries, including an ordinary incoming transfer for 310,000 ₫ with `CPCTAP100101`.

## Owner access, editing and privacy

| ID | Exercise | Pass condition |
| --- | --- | --- |
| O01 | Start with A and no events, recipient, keys or public origin. Open setup from the list, then from a saved event in a separate run. | Test is selected. Empty states identify the missing fields. No provider request on open. Settings are the same from either page. A can still create, preview, publish, correct and manually settle an event. |
| O02 · spec 30 | Save T. Reveal, hide, reveal, press Escape, reopen, then repeat with **Đóng**, navigation, page hide and session expiry. Delay a reveal response until after closing. | Only an authorized reveal returns exactly `0012345678`. Otherwise see **•••• 5678**. The number disappears from the DOM, including hidden controls. A late response cannot reveal it again. Reload and server restart preserve both zeros. |
| O03 | Save 6- and 20-digit numbers and 1- and 60-character names. Try 5 or 21 digits, numeric JSON, separators, spaces, signs, non-ASCII digits, a blank, control character or 61-character name and a bank override. | Boundaries pass. Invalid submissions return 400 with the correct field highlighted, without changing any saved values or results. Trim and normalize valid names. Cancel discards edits. A name-only change keeps the exact number. |
| O04 | Save token only, then add the secret. Reopen configuration, leave both blank and save. Enter new keys then change the selector or cancel. Try whitespace, embedded newline, oversized and reused keys. | Only configured flags return. Blank fields preserve existing values. No secret moves between modes. Selecting alone never commits. Reject invalid replacements atomically. Clear password fields on submit, failure and dismissal. |
| O05 | Call every owner route signed out, with a signed-out cookie and after changing the allowed email. Try signing in as the unapproved user. Omit or corrupt antiforgery on each authorized POST. Try A's attempt from B and inject an owner ID or result. | Unauthorized API calls give 401, unauthorized Google sign-in and failed antiforgery give 403. B sees only B's own setup and cannot affect A. Foreign attempts cannot be confirmed. Extra fields give 400. No unauthorized reveal or outbound call. |
| O06 | Put distinctive markers in keys, account, provider balance, unrelated names, raw webhook and provider errors. Inspect owner responses, public HTML/JSON, both previews, streams, browser storage, logs and database including journal files. | No secrets after submission, plaintext credential persistence, unrelated records, raw bodies or sensitive logs. Full digits appear in owner responses only on reveal. No settings or diagnostic data in friend surfaces even with an owner cookie. Responses are no-store. |
| O07 | Restart with persisted keys, rotate the key ring retaining older keys, then try a missing key, altered ciphertext and a blob swapped across purpose, owner or mode. | Valid credentials still work after restart and normal rotation. Unreadable credentials cannot authorize a check, reveal a value, cause a plaintext fallback or leave readiness true. Show a safe recovery action. Existing events remain usable. |
| O08 | At 360 CSS pixels and desktop, use keyboard and touch with a long Vietnamese name and callback URL. Try invalid input, reveal, copy URL, save, test, retry and close. | No horizontal scrolling or clipped fields. Visible focus, Vietnamese text and icons convey results without color. The reveal state is announced. Errors focus the field, updates are announced and focus returns to the opener. |

## Account and API diagnostics

| ID | Exercise | Pass condition |
| --- | --- | --- |
| A01 | Run the recipient check on T with the exact record on page two. Vary whitespace, case and composed accents. Inspect the sample with a QR decoder. | One exact active personal TPBank link is selected. Equivalent names match. Only the recipient passes. The sample contains labelled plain text, TPBank, name and masked suffix. No payable data, full number, request code, remote image call or save action. |
| A02 · spec 31 | With a valid token, change the number, drop a leading zero, return only another bank or same suffix, then try inactive, non-personal, unsupported connection and duplicate exact records separately. | Neither check accepts the wrong link. Distinguish missing account from unusable link. No misleading token error or recipient sample. Fix the account and retry successfully. |
| A03 | Return a different nonblank holder, then a missing holder separately. Submit direct confirmations for a mismatch, for a stale attempt and after changing the account. | Mismatch fails and cannot be overridden. Missing name remains pending until explicit owner confirmation of the current successful lookup. Save the actor, timestamp and **Chủ tài khoản tự đối chiếu** label. An API pass alone never confirms the name. |
| A04 · spec 31 | Return provider 401 and 403 independently for an otherwise correct account. Complete a valid signed delivery during the API failure. Replace the token and retry. | Token, permissions and environment guidance appears in the API row. Webhook success is shown separately. No verified state until recipient and API checks both pass with the replacement token. |
| A05 | Run **Kiểm tra SePay** before the recipient check. Repeat without a webhook secret and outside Development without a configured public HTTPS origin. Try a missing token. | A successful lookup alone never passes the recipient or webhook row. Missing secret or URL leaves API testing available and explains the missing webhook prerequisite. Missing token prevents lookup. Never use a request Host header as the public origin. |
| A06 | Capture outgoing requests in T and L. Return a redirect to another host, 429, 5xx, ten-second timeout, malformed JSON, unexpected status, repeated page and incomplete final page. | Only server-side GETs to the [specified v2 endpoint](solution.md#shared-sepay-lookup) with that mode's Bearer token. No redirect, account in URL, cross-mode retry or leaked provider text. No false pass or silent partial match. Show a retry action and respect a supplied retry delay. |
| A07 | From V rerun with an inactive account, then separately with a changed name on an otherwise active account. Restore the original provider data. | Inactive link invalidates both lookup results. Changed name invalidates recipient verification even if API access works. Restoring provider data cannot restore readiness without fresh successful checks. |

## Signed delivery and recovery

| ID | Exercise | Pass condition |
| --- | --- | --- |
| W01 | From P deliver one signed matching POST after closing every browser. Reopen or poll with a second tab. Repeat with a valid signature over differently formatted JSON. | Commit a single accepted probe before HTTP 200 and `{"success":true}` within 30 seconds. The next refresh shows the server receipt time and V. The listener needs no owner cookie. No payment capability is enabled. |
| W02 · spec 31 | Leave P unanswered until just before and exactly at five minutes. Restart during the wait. Retry and send the old code with a fresh signature before sending the new code. | Pending before the deadline, expired at the deadline even after restart. API and recipient remain passed. Explain URL, filter, mode and secret checks. Only the new code passes the new attempt. |
| W03 | Remove, duplicate or corrupt each signing header. Try a different secret, changed whitespace after signing, a malformed digest, and timestamps ±300 and ±301 seconds from server time on fresh attempts. | Only correctly signed requests within the inclusive five-minute clock tolerance and an open attempt are eligible. Invalid authentication returns 401 without changing any result. A subsequent valid callback can still succeed. |
| W04 | Re-sign each variation using the correct key. Change bank, account, leading zero, direction, amount, ID to zero, code, or memo. Try an absent or blank `code` with an exact memo. Also try missing, conflicting, extra and ordinary friend references, and a callback without a pending attempt. | An absent or blank `code` passes with an exact memo and otherwise valid payload. The invalid variants leave the check pending. No variant changes an event. Well-formed unrelated signed callbacks receive a generic acknowledgment. No body, sender or unrelated transaction is retained. |
| W05 | Try unknown mode, Test signature on Live, inactive mode, unconfigured or ambiguous owner, plain HTTP, GET, non-JSON, invalid JSON, duplicate JSON keys and a streamed body beyond 64 KiB. | No mode fallback or verification. Unknown route gives 404. Bad signature on a configured route gives 401. Reject insecure transport and wrong method. Media type, malformed body and size violations give 415, 400 and 413 respectively. |
| W06 | Deliver the same matching ID concurrently, replay after restart and resend it signed with the next code. In a separate run force a database failure before commit and retry. | One acceptance and one original timestamp. Exact authenticated retries succeed without new evidence. Reused ID cannot pass another attempt in that environment. Failed commit returns 503 with no success recorded. Retry within the window succeeds once. |
| W07 | Let delivery finish before a slow API response. Repeat with failed API access. Send two distinct valid IDs for one code. | Results survive either order. An API failure never erases delivery evidence. Only the first matching ID is accepted. The overall state requires all three passes for the same active configuration. |
| W08 | Use Development with the CLI listener, no public URL and the current Test code. Then try Live with the same local setup. Stop the listener during another Test attempt. | Only Test offers the loopback target. The same signature and matching rules apply. Live requires a public endpoint. A stopped listener leaves delivery pending until timeout. |
| W09 | After a successful CLI check, switch to direct delivery at a public HTTPS origin. Reopen and replay the old probe. | The delivery pass is cleared. No local evidence or prior probe can verify the deployed endpoint. Require a fresh signed delivery to that address. |

## Changes and concurrent actions

Start each row from V unless stated otherwise. Exercise the server directly as well as the visible controls. An invalidated result must stay invalid after reload.

| ID | Exercise | Pass condition |
| --- | --- | --- |
| C01 · spec 32 | Change only the beneficiary, only the number, then change each back in separate runs. Also save the identical normalized recipient. | Each real change advances revision and destination version once and clears all three passes. Restoring old values requires fresh checks. An unchanged save preserves versions, timestamps and verification. |
| C02 · spec 32 | Switch Test → Live → Test. Configure L and repeat with different credentials and numbers. Reuse a numeric provider ID in independent simulated deliveries across environments. | Each switch advances the destination version. No recipient, credentials, pending code or success crosses modes. Existing fields return only in their own mode. Each activation needs fresh passes. Provider IDs are scoped by environment. Live never offers the Test simulator. |
| C03 | Replace the token only, secret only, then both independently. Change the public origin after a webhook pass. | Token replacement resets recipient and API. Secret replacement resets delivery. Replacing both resets all three. A changed callback URL requires new delivery evidence. No credential-only change advances the destination version. |
| C04 | Open two owner tabs. Save a replacement in one, then save, reveal or test using the stale revision in the other. Drop a successful save response and reload. | Stale commands return 409 with masked current state. No silent overwrite, accidental second rotation or stale reveal. Reload shows the committed version. Failed persistence leaves the entire prior configuration intact. |
| C05 | Pause an outbound lookup. Start another lookup, then edit settings. Deliver the previous callback and finish the old lookup. Repeat with an abandoned lookup and advance ten seconds. | Overlap returns 409. Editing remains possible while HTTP is blocked. Neither old response can pass the new profile. An abandoned lookup becomes retryable at its deadline. A stale response cannot replace a newer result. |
| C06 | From P race a valid callback against a mode switch, recipient edit or secret rotation. Reopen after each commit order. Disconnect the browser during a retry. | If delivery wins, the subsequent change invalidates it. If the change wins, the old attempt cannot succeed. Only the current attempt is displayed after reconnect. No automatic resubmission or duplicate evidence. |

## Automated sandbox test

Run this separately from `dotnet test` on a trusted machine with an authorized [CLI profile](https://developer.sepay.vn/en/agents/cli/xac-thuc), dedicated sandbox TPBank account, webhook and matching Test credentials. Initial setup and recovery of a revoked session require a person. A normal run needs no browser interaction or manual copy of the code.

1. Require an explicit opt-in, force `--env sandbox` and allow only the sandbox API host and HTTPS loopback handler. Use the [test host](../../tests/Campuchia.IntegrationTests/TestHost.cs) with a fresh database, test owner, real UTC clock and an HTTPS certificate trusted by the CLI for the selected hostname. Use a dedicated Test profile with a provider-supplied holder name. Report missing prerequisites separately from a pass. Keep the offline suite independent.
2. Use a single runner per sandbox webhook. Start [`webhook listen`](https://developer.sepay.vn/en/agents/cli/webhook-listen) with its webhook xid and the test server's actual HTTPS port and path. Wait for readiness with a bounded timeout. Do not print payloads, credentials or headers. Abort on listener failure.
3. Use the authenticated owner API and antiforgery token to save Test settings and run both checks. Assert the recipient and API passed, then capture the pending webhook attempt ID and newly generated code. Do not automate manual confirmation when the provider omits the name.
4. Run [`sandbox simulate payment_in`](https://developer.sepay.vn/en/agents/cli/sandbox) once using the selected **bank account xid**, 1,000 ₫ and `--override "content=<current-probe-code>"` as in the [README](../../README.md#forward-a-signed-test-notification). Pass arguments directly. Require a successful CLI exit. The generic [`webhook test`](https://developer.sepay.vn/en/agents/cli/webhook) sends no payment code and judges only HTTP status, so it cannot prove this workflow.
5. Poll the owner snapshot for up to 60 seconds, within the five-minute attempt window. Require the **same** attempt to be passed, all three checks verified in Test, one accepted probe and unchanged event and ledger tables. Reopen the settings and confirm persistence. Fail on timeout, wrong attempt or missing evidence even if the listener reported 200. Never retry a simulation blindly.
6. Stop only the listener and host started by this run in a finally block. Retain sanitized diagnostics. Leave shared sandbox resources intact. Test exact timeouts, malformed signatures, concurrent retries and replay deterministically with offline fixtures.

## Verification and release boundary

- **Automated checks.** Cover normalization, evidence states, deadlines and invalidation in the unit suite. Extend the [HTTPS test host](../../tests/Campuchia.IntegrationTests/TestHost.cs) for independent request signing, controlled failures, restarts and write races. Extend [browser checks](../../tests/browser_check.py) for the two owner tabs, guest pages and mobile layout. Run the [repository checks](../../README.md#run-the-checks) including earlier payment, refund and sharing cases.
- **Sandbox acceptance.** Pass the automated sandbox test using an actual [SePay Test account](https://developer.sepay.vn/en/tien-ich-khac/test-mode/tai-khoan-ngan-hang). Confirm the bank, type, connection and memo satisfy the proposed rules. For manual troubleshooting, [Mô phỏng giao dịch](https://developer.sepay.vn/en/tien-ich-khac/test-mode/mo-phong-giao-dich) can send the same amount and memo. Verify public HTTPS delivery separately after deployment before launch.
- **E07 follow-up for spec 30 and 32.** With issued Test requests, confirm a payment view shows the full recipient regardless of settings masking. Change recipient or mode and verify affected requests retire, stored receipts remain, and replacement versions require fresh verification. These checks depend on payment requests introduced in E07.
- **Launch.** E06 completion requires the automated, browser and sandbox checks above. No real transfer is required. Live collection stays disabled until the [cross-epic release checks](../EPICS.md#release-checks), including separately approved Live evidence, are complete.
