# Campuchia · Shared bills for events

**Product specification · Version 0.2 · Revision 5 · 26 December 2026**

**Release 1** · Mobile-friendly website · Vietnamese interface · VND

One person pays the bills. Every friend can check their share, see how it was calculated and repay the host by bank transfer. The host can correct an event even after everyone has paid.

## 1. Agreed scope

| Decision | Behavior in the first release |
| --- | --- |
| Host | Only the owner can sign in with their designated Google account and manage events. There is no public registration. |
| Expenses | The host pays every expense. Each selected person gets the same whole-VND share, rounded down per expense. The host covers any remainder, even when excluded. |
| Visibility | While sharing is on, anyone who knows or guesses the event code can open its permanent link, see all names, balances, payment statuses and expense breakdowns, and open any available QR. |
| Recipient | One personal TPBank account belonging to the host. The host links the bank to SePay outside Campuchia. Only the receiving details and integration settings are managed here. |
| Repayment | Each QR contains a fixed whole-VND amount and fixed transfer message. There is no partial-payment option. |
| Confirmation | SePay reports incoming transfers. The host can also confirm full cash payments and verified bank transfers with a required reason. A settled debt displays **✓ Đã thanh toán** instead of the QR. |
| Wrong amount | Hide the QR, show **Đang kiểm tra** and wait for the host to resolve the transfer. Resolve outside the app, then confirm full settlement or record a return and issue a fresh QR if a balance remains. |
| Edits | The host can revise published and settled events at any time. Keep confirmed payments and recalculate balances. Collect only a new shortfall. Show refunds publicly and let the host record them. |

The second scenario, where different friends pay different trip expenses, is deferred. No multiple payers, unequal shares, currencies other than VND, inter-friend debt optimization or in-app bank transfers are needed in this release.

The examples below illustrate confirmed business rules. Technical and operational choices in sections 6–9 are recommendations unless explicitly agreed. The specification is in English. The website displays Vietnamese throughout.

## 2. Worked example

The host pays for lunch, karaoke and ice cream. An leaves after lunch. Only Lan and Minh order ice cream. All figures are in VND.

| Expense | Paid by host | Host's share | Lan | Minh | An |
| --- | ---: | ---: | ---: | ---: | ---: |
| Lunch | 600,000 | 150,000 | 150,000 | 150,000 | 150,000 |
| Karaoke | 360,000 | 120,000 | 120,000 | 120,000 | 0 |
| Ice cream | 80,000 | 0 | 40,000 | 40,000 | 0 |
| **Total** | **1,040,000** | **270,000** | **310,000** | **310,000** | **150,000** |

The host initially expects **770,000** back. Lan and Minh owe the same amount. Their messages differ so that one transfer clears only the intended person's balance.

### Shared page after Lan pays

| Person | Share | Repaid | Owes now | Action or status |
| --- | ---: | ---: | ---: | --- |
| Host | 270,000 | — | 0 | Chủ nhóm · Đã chi |
| Lan | 310,000 | 310,000 | 0 | ✓ Đã thanh toán |
| Minh | 310,000 | 0 | 310,000 | Xem mã QR |
| An | 150,000 | 0 | 150,000 | Xem mã QR |

The host has received 310,000 and still expects 460,000. Selecting any name reveals their line items, including when they paid in full. Selecting Minh's QR directs the transfer toward Minh's request, even if another friend sends the money.

### Two independent edits after Lan pays

Both examples start from the table above. The host can preview the changes before saving.

| Host action | Lan's revised share | Already paid | Result |
| --- | ---: | ---: | --- |
| Add a 120,000 taxi for the host, Lan and Minh | 350,000 | 310,000 | New QR for 40,000. Minh's unpaid QR becomes 350,000. An stays at 150,000. |
| Correct karaoke from 360,000 to 270,000 | 280,000 | 310,000 | Host owes Lan 30,000. No collection QR for Lan. Minh owes 280,000 and An owes 150,000. |

The first example creates a **new debt after a completed payment**. For a request of 310,000, a transfer of 200,000 never creates a QR for 110,000. That transfer requires review.

## 3. Host workflow

### Set up and sign in

- Offer **Đăng nhập bằng Google** only in the host area. Allow only the designated owner account. Friends need no account. Use the host's separate authenticated session for management, even on the same device as the shared page.
- Open **Sự kiện** from the Campuchia header. Display a table with one selectable row per event. Include its name, ID, active member count, date, settled friends out of those with a balance or history, total spending, amount still to collect, refunds due and status. Reflow each row with labels on small screens. Open the same owner page for every event. Use **Sửa thông tin**, member controls and **Khoản chi → Thêm khoản chi** on that page in all sharing states.
- Open **Tài khoản → Tài khoản nhận tiền** to set up the recipient and SePay separately. Support drafts and previews while disconnected. Section 6 defines the two tests and the live QR requirements.

### Build the event

1. Enter the title and date. Pre-fill **Mã sự kiện** and preview an example transfer description using the proposed format in section 6. Allow the host to change the ID until publication. Default to today's date in Vietnam. Add the host automatically using their Google account name. Enter friends by name, with Vietnamese characters supported. Assign a permanent short member ID on addition and show it next to the name in the editor. Require distinct labels within this event, such as “Minh P.” and “Minh T.”
2. For each expense, enter a short description and the final amount actually charged. The host is always the payer. Select the people who shared it. Start with everyone selected and allow the host to deselect themselves.
3. Show **Chọn tất cả**, **Bỏ chọn tất cả**, an individual checkbox for each person, the selected count and a preview of their shares. Show any remainder on a separate line, **Phần lẻ người tạo nhóm chịu**. Allow one selected person. A new person does not automatically join earlier expenses.
4. Reject blank labels, nonpositive or fractional VND amounts, empty selections and people outside this event. Prevent double submission. Save drafts on the server and show save failures.
5. Review the expense list and totals. Expand any person to verify their share. Show the host's participation costs and total rounding remainders separately. Neither is money to collect.

### Publish and revise

- Preview the same summary friends will see from **Bạn bè**. Show a read-only, copyable URL and the current sharing switch in **Chia sẻ với bạn bè**. Before turning sharing on, explain what anyone who knows or guesses the event code can see, including other people's available payment codes.
- The first switch-on publishes the event and locks its permanent link, for example `/s/TAP1`. Changing the switch keeps the dialog open. The link returns HTTP 404 while sharing is off. Turning sharing back on restores access at the same URL for everyone who had it.
- A successful save to a published or settled event immediately changes the bill served to viewers. Open friend pages refresh automatically. Show the time of the last saved bill or balance change. For corrections involving payments, preview old and proposed balances, reopened rows and potential refunds before saving.
- Preserve stable participant identities and prior receipts. If removing someone who has paid, keep their history and any refund obligation. Renaming a person must never move their payments to a different person.
- Display **Còn phải thu** and **Cần hoàn lại** separately. Show unresolved bank receipts privately. Do not claim the event is fully settled while refunds or known payment disputes remain.

## 4. Friend workflow

1. **Open the group link.** Use a dedicated friend page for both shared links and host preview. Show the title, date, active member count including the host, number of friends who need to pay and **Đang diễn ra** or **Đã hoàn tất**. Count positive balances excluding people under review. If nobody needs to pay but refunds or reviews remain, show zero and explain what is pending. Complete only when all three are clear. Keep management controls, collection totals and the expense list off this page.
   - Keep names in stable order. Expand a row for expense totals, who shared each expense, individual shares and host rounding. Show the update time below the list.
   - Tint the whole row in both views. Use amber for **Cần thanh toán**, green for confirmed payments or completed refunds, purple for review and pink for refunds due. Include text and icons. Gray out the host unless a refund is due, then highlight the host's total and list recipients on expansion. Only the host can record refunds. No host collection QR.
2. **Choose a payment.** Label the action **Xem mã QR**. Before displaying a code, fetch the latest request from the server. Show “Thanh toán cho phần của Minh”, the exact amount, TPBank, beneficiary, destination account and fixed message.
3. **Pay through a banking app.** Show the QR at a readable size. Offer image saving for banking apps that support importing a QR from the gallery. Display the exact fields for verification. Neither amount nor message is editable in this app.
4. **Wait for confirmation.** Refresh immediately when the browser regains focus and every five seconds while the payment view is visible. Provide **Kiểm tra trạng thái**. If delayed, show “Nếu bạn đã chuyển khoản, vui lòng không chuyển lại. Hãy liên hệ người tạo nhóm.” A guest cannot mark a payment complete.
5. **Update every open page.** On confirmation, remove the QR from list, detail and open payment views. Display **✓ Đã thanh toán** with text and icon. If a saved change affects the request, close the old QR and show what changed before offering a new one.
6. **Handle stale data.** Offline or outdated views must ask the viewer to reconnect before presenting a QR. Previously saved images can still be used outside the app. Section 6 describes how to handle those transfers.

Design for phones first. Support a 360-pixel screen, legible VND amounts such as **310.000 ₫**, clear touch targets, keyboard navigation and statuses that do not rely on color.

## 5. How balances change

### Equal shares

Store money in whole đồng. Calculate each expense separately using the people selected for that expense. Recompute on the server and use the same rules for the preview.

**The host covers the remainder on each expense.** For an expense of A đồng shared by N selected participants, assign each participant the integer quotient of A divided by N. Assign the remainder, A minus N times that quotient, to the host as a separate cost. The remainder is always between zero and N − 1 đồng.

| Expense | Selected people | Equal share | Host's separate remainder | Host's total cost | Collect from friends |
| --- | --- | ---: | ---: | ---: | ---: |
| 100,000 | Host, Lan, Minh | 33,333 | 1 | 33,334 | 66,666 |
| 100,000 | Lan, Minh, An | 33,333 | 1 | 1 | 99,999 |
| 100,001 | Lan, Minh, An | 33,333 | 2 | 2 | 99,999 |

The host is counted in N only when selected. Covering the remainder never adds the host to the participant list. For every expense, selected shares plus the separate host remainder equal the exact amount paid. Never round the combined event total or distribute the leftover đồng to friends. Editing an amount or participant list replaces that expense's old remainder and recalculates balances.

### Current position for each friend

- **Share** = sum of the person's current expense shares.
- **Net repaid** = accepted full repayments less refunds the host has recorded as sent. Exclude unresolved bank receipts and reversed entries.
- **Amount due** = the larger of zero and share minus net repaid.
- **Refund due** = the larger of zero and net repaid minus share.

An individual never has both a positive amount due and a positive refund due. Total spending equals the host's selected shares plus all host remainders plus the friends' shares. The sum of all amounts due minus all refunds due equals the friends' shares minus net repayments. Use this check after every revision, refund or payment.

| Condition | Public display | Collection action |
| --- | --- | --- |
| Host without refunds | Chủ nhóm · Đã chi | None |
| Host with refunds | Chủ nhóm · Cần hoàn tiền and total to return | None |
| Friend with no share or payment history | Không cần thanh toán | None |
| Positive amount due | Cần thanh toán 310.000 ₫ | Xem mã QR |
| Full payment confirmed | ✓ Đã thanh toán | None |
| Identified amount mismatch | Đang kiểm tra · Vui lòng không chuyển thêm | None while under review |
| Host owes a refund | Người tạo nhóm cần hoàn lại cho Lan 30.000 ₫ | None |
| Refund recorded and balance is zero | ✓ Đã hoàn tiền | None |

A review blocks collection for the affected person even after an edit. Preserve any existing confirmed receipts and display the latest breakdown. Resolve the review against the current balance before offering a replacement QR.

### Corrections with money already received

- When a paid friend's share rises, issue a fresh, fixed request for the difference. If an unpaid friend's balance changes, replace their existing request with one for the entire new amount due. Leave unaffected requests alone.
- When the share drops below what the friend has paid, show the excess publicly. The host returns it outside the website and chooses **Ghi nhận hoàn tiền**. Confirm the name, full refund amount, date and method. Require a reason and retain the original receipt. Never initiate a transfer from the website.
- Recalculate from all confirmed events each time. For example, after paying 310,000 and receiving a refund of 30,000, Lan has repaid 280,000 net. A subsequent share of 300,000 requires a new QR for 20,000. If the refund was still pending, the host would owe Lan 10,000 instead.
- **Manual payment.** Only the host can choose **Xác nhận đã thanh toán** for a friend's full current amount due. Allow this on any saved event, including private drafts and events with sharing off. Recording a payment leaves sharing unchanged. The owner still sees **Bản nháp** on a draft, with current totals and payment progress. Select cash or verified bank transfer, enter a private reason and confirm the payment time. Include the bank transaction reference when available. Record who confirmed it, remove any available QR and show the same checkmark. Never expose the private reason or bank evidence to friends.
- **Mistaken entry.** From private history, the host can reverse a manual receipt with a required private reason. Retain the original and record who reversed it and when. Apply each confirmation or reversal once, including after a retry. Recalculate against the latest bill. A reversal corrects a recording mistake. Use the refund workflow for money actually returned.
- If SePay later delivers the bank transfer that the host already verified, attach evidence to the existing receipt if uniquely identifiable. Otherwise ask the host to review. Never credit a second payment silently. Correct a mistaken entry through an audited reversal, then recompute.

## 6. TPBank, VietQR and SePay

### How Campuchia receives a payment

1. A friend transfers money to the configured TPBank account using the QR. TPBank reports the incoming transaction through the connection the host already set up in SePay.
2. SePay pushes JSON to the Campuchia server by HTTPS POST at `/api/webhooks/sepay/{environment}` when the transaction matches the webhook filters. This works with every browser closed. The production server provides an absolute URL for each environment.
3. The server authenticates the delivery, records it once and checks the account, direction, complete payment reference and amount. For example, an incoming 310,000 VND with code **CPCTAP100201** matches Minh's first request in event **TAP1**. The server closes that request, records the payment and recomputes balances in one transaction. Exceptions follow the table below.
4. Open pages fetch the current status from Campuchia. The payment view refreshes every five seconds and on focus. Once confirmed, remove the QR and show **✓ Đã thanh toán**. The browser never queries SePay directly.

| SePay field | Purpose |
| --- | --- |
| `id` | Unique SePay transaction within its environment. Deduplicate retries and replays with this value. |
| `gateway`, `accountNumber`, `transferType` | Require the configured bank and account and direction `in`. |
| `code`, `content` | Check the extracted request reference against the transfer text. Missing, conflicting or ambiguous codes cannot settle automatically. |
| `transferAmount` | Must match the active request in whole VND. |
| `transactionDate`, `referenceCode` | Bank time and reference for private reconciliation. |

### Host setup and connection tests

**Bank linking happens outside Campuchia.** The host completes the TPBank connection in SePay. Campuchia never asks for bank credentials or OTPs.

1. In **Tài khoản nhận tiền**, show TPBank, the beneficiary name and only the last four digits by default. **Hiện số** reveals the number and **Ẩn số** masks it. Remask on close. The owner can edit the name and replace the account number. Preserve leading zeros. The toggle applies only to this settings screen. The payment view must show the destination in full for verification.
2. In **Cấu hình SePay**, select test or live and provide a SePay API v2 Bearer token and the separate HMAC webhook secret. Show the environment-specific HTTPS callback URL. Store secrets securely on the server, never echo them after saving or include them in logs. Use separate credentials, verification results and receipts for each environment.
3. In SePay, enable incoming transfers on the linked account and configure the callback URL, HMAC-SHA256 and payment recognition. Use prefix **CPC**, minimum and maximum suffix length **9**, with letters and digits allowed. Prefer the CPC filter to avoid unrelated personal notifications. Transfers filtered out by SePay require manual verification.
4. **Kiểm tra tài khoản** checks the bank, account number and beneficiary against the linked account where available, then previews a sample QR for the host to verify. A format check alone cannot verify ownership. No money moves.
5. **Kiểm tra SePay** calls `GET /v2/bank-accounts` from the server with the API token. Use `userapi-sandbox.sepay.vn` for tests and `userapi.sepay.vn` for live. Confirm that the exact account is present and connected. Show the API result separately from webhook delivery. For the latter, wait for an authenticated test notification sent through SePay for the intended environment and account. Time out with retry instructions. A successful API call alone cannot prove inbound delivery. Keep test notifications out of the payment ledger.
6. Show success, failure or pending for each check. Invalidate affected results on changes. Keep live QRs off until the live account and API pass and webhook delivery is verified. If a live end-to-end check requires money, arrange a separate host-approved transfer before launch. Never initiate a payment from a test button. Changing the destination retires open codes. Issue replacements only for verified settings and keep earlier receipts.

The static mockup uses sample data, illustrative QR images and local test outcomes. It makes no bank or SePay calls. Never enter real credentials in the mockup.

### Fixed request

Create one active request at most per friend per event. It contains the host's verified TPBank destination, exact amount due and a unique, fixed message. Enforce uniqueness across all events and never recycle a code.

### Payment reference and member IDs

The event ID plus member ID identifies one person's balance in an event. A version identifies the specific request, even when an earlier QR had the same amount. SePay assigns its own transaction ID to each actual transfer, so two payments using one QR remain distinct.

| Part | Example | Rule |
| --- | --- | --- |
| App prefix | CPC | Short for Campuchia. Configure once in SePay to recognize these transfers. |
| Event ID | TAP1 | Four uppercase ASCII letters or digits. Suggest an unused ID, reject duplicates and lock it on publication. |
| Member ID | 002 | Three base-36 characters assigned when a person joins. Reserve 000 for the host. Keep the ID across renames and never reassign a removed member's ID in that event. |
| QR version | 01 | Two base-36 characters per event and member, starting at 01. Increase whenever a new request is issued. |

Concatenate without spaces. Lan's first request is **CPCTAP100101**, Minh's is **CPCTAP100201** and Minh's replacement is **CPCTAP100202**. Match all 12 characters. Reopening an unchanged QR preserves its version. A changed amount, changed destination, reopened debt or returned incorrect transfer requires a fresh version. Allocate IDs and versions atomically. Never wrap, reuse a code or put a person's name in the reference. Stop issuance and alert the host if the available range is exhausted.

The QR is generated from server values. If using SePay's image service, supply the destination account, bank identifier, integer amount and encoded description in `acc`, `bank`, `amount` and `des`. Reopening an unchanged request returns identical payment details. Keep account numbers as strings to preserve leading zeros.

**Enforcement boundary.** VietQR pre-fills the banking app. The website cannot guarantee every banking app will lock the fields or stop a user sending a different transfer. Validate the transaction that actually arrived. Require the complete, unambiguous reference and exact amount. Allow documented bank-added text around the code, never infer a payment from amount or sender name alone.

### Confirmation and exceptions

| Incoming event | Effect |
| --- | --- |
| Correct destination, current unique reference and exact amount | Accept once, close the request and show the checkmark |
| Correct current reference, lower or higher amount | Keep the receipt separate, credit zero, hide the QR and display **Đang kiểm tra** |
| Two smaller transfers together equal one request | Do not add them together or settle automatically |
| Old code after an edit, including an old screenshot | Hold for private review. Suspend a replacement QR for the affected person to prevent paying twice |
| Same SePay transaction ID delivered again | Acknowledge without a second credit |
| Distinct receipt for a paid request | Flag possible duplicate payment. Keep prior full payment and no QR |
| Missing or ambiguous reference | No automatic credit. If received, direct to private review without guessing the friend |
| Wrong account, outgoing transfer, invalid signature | No credit or public status change |

### Host resolution of an incorrect transfer

Keep the receipt uncredited and suppress collection while the host resolves the discrepancy outside the website. Recheck the latest balance and show the actual receipt alongside it. Require a private reason, time and host identity. Offer two outcomes.

| Host action | What the website records | What friends see |
| --- | --- | --- |
| **Xác nhận đã thanh toán đủ** | After the host verifies full settlement, record the current debt as settled once. Link the original receipt to the review without crediting it a second time. | ✓ Đã thanh toán, no QR |
| **Đã trả lại tiền chuyển sai** | After the host returns the incorrect funds, record the return against the uncredited receipt. Retire the old reference. Keep previously confirmed payments unchanged. | Fresh QR and message for the full current amount still due, if positive |

Returning an uncredited transfer never reduces net repayments. A refund after a bill correction does reduce net repayments. Keep these actions distinct. If the balance changed during review, refresh it before confirmation. Never issue a zero-value QR or duplicate a settlement. Repeated submissions must produce the same outcome.

### Webhook delivery and recovery

- Accept HTTPS POST requests on a dedicated server endpoint. Read `X-SePay-Timestamp` and `X-SePay-Signature`. Verify SePay's HMAC-SHA256 signature over the signing timestamp, a dot and the original request bytes with a trusted library. Check the timestamp within five minutes and compare signatures in constant time. Keep secrets server-side.
- Validate the destination, direction, amount, transaction ID and code. Deduplicate by environment and SePay transaction ID using a database uniqueness constraint. Persist valid events before acknowledging them with HTTP 200 and `{"success":true}` within 30 seconds. Retry unfinished processing safely.
- Serialize expense saves and payment updates for the affected event. Recheck request state and amount while saving. If a payment commits first, include it when recalculating balances. If a changed request is retired first, review its late transfer.
- Recover missed events through SePay replay or periodic reconciliation where available. Use the same deduplication path. Target visible confirmation within ten seconds of accepting a matching webhook on an active page. Bank delivery time is separate.

## 7. Access and records

**Host sign-in.** Configure the owner's Google email address privately before enabling host access. Verify the Google ID token on the server using Google's library and check its audience, issuer and expiry. Match the verified Google-hosted email address to the configured owner before creating a host session. Use Google's stable account identifier (`sub`) to associate the account with its events. Deny other accounts and deny access if the owner is unconfigured. The first person to sign in cannot claim ownership. Check the host session for every management action. Use secure session cookies, sign-out and CSRF protection.

**Shared link.** Build one read-only URL from the event's unique four-character code. Check sharing status on every public page, data and payment request. Draft, sharing-off and unknown events return the same HTTP 404. While sharing is on, return the current breakdown and any available QR instructions for that event only. Keep management actions owner-only. Disable indexing and shared caching. Redact URLs, bank details and messages from application logs. Switching sharing off also blocks bookmarked payment URLs. Previously downloaded images remain on the viewer's device.

**Private data.** Keep the host's account balance, personal bank feed, sender details, review notes, login identifier and credentials out of shared responses. Expose the intended recipient details only where necessary for payment. Minimize retained payment evidence and avoid importing unrelated bank activity.

| Record | Required information |
| --- | --- |
| Event | Host, title, date, unique event code, last assigned member ID, sharing status (draft, on or off) and latest update time |
| Participant | Stable internal ID, event, short member ID, last QR version, display name, roster order, host flag and archived state |
| Expense | Current label, payer, total VND and selected people. Calculate equal shares and the separate host remainder from these values. |
| Receiving configuration | Environment, bank, account number, beneficiary, secret references, test results and timestamps |
| Payment request | Participant, event, generation, exact amount, fixed reference, destination and status |
| Bank receipt | Environment, SePay ID, relevant transfer fields, time and matching result |
| Confirmed event | Person, amount, source, payment or refund, time, optional linked receipt and reversal reference |
| Review and audit history | Affected request, reason, outcome, host or system actor, timestamp and previous values |

Read the current saved event and its payment records together. Append payment entries and retain earlier receipts when recalculating. If another host tab or a payment changes the figures under review, show the updated figures and request confirmation before applying the pending edit.

## 8. Acceptance tests

| ID | Exercise | Required result |
| --- | --- | --- |
| 01 | Open the host area as a stranger | No access to drafts, settings, finances or edit controls |
| 02 | Enter the three example expenses and reload | Total 1,040,000. Host share 270,000. Collect 770,000 |
| 03 | Select only Lan and Minh for ice cream | Host remains payer and receives no ice cream share |
| 04 | Split 100,000 among Lan, Minh and An, excluding the host | Each owes 33,333. Host covers 1. Collect 99,999 regardless of display order |
| 05 | Enter a zero or fractional amount, or select nobody | No invalid expense is saved |
| 06 | Open the group link without signing in on two devices, then save an expense change as the host | Both see all names, statuses and breakdowns, receive the saved change on the same page and can open each available QR |
| 07 | Decode Lan's and Minh's QRs | Same TPBank destination and amount, different fixed messages. No amount editor |
| 08 | Pay Lan's exact request and replay the notification concurrently | One credit. Both browsers remove Lan's QR. Minh still owes 310,000 |
| 09 | Send 200,000 against 310,000, then send 110,000 | No automatic credit or partial QR. Show **Đang kiểm tra** |
| 10 | Send 320,000 against 310,000 | Review, no automatic checkmark, no QR during review |
| 11 | Add the taxi after Lan pays | Lan gets a new 40,000 QR. Minh owes 350,000. An's request is unchanged |
| 12 | Instead reduce karaoke after Lan pays | Show the host's 30,000 refund due publicly. No collection QR for Lan |
| 13 | Record that refund and later revise Lan's share to 300,000 | New amount due is 20,000. Original receipt and refund remain in history |
| 14 | Transfer using a saved, superseded QR | Suspend further collection for the affected friend pending review |
| 15 | Confirm cash or a verified transfer manually | Block a missing reason. Full confirmation removes the QR. A late callback cannot double-count |
| 16 | Submit an invalid signature, unrelated account or outgoing event | No change to the bill |
| 17 | Race a confirmed payment with an expense edit | Exactly one receipt. Apply the serialized result or request review |
| 18 | Turn sharing off, edit the event, then turn sharing on | The group page, its data and direct QR requests return 404 while off. The original group URL works again and shows the latest saved bill. |
| 19 | Finish all payments and refunds, then add an expense | Settled event reopens only for affected balances |
| 20 | Test Vietnamese on a phone, including accents and long names | Amounts, statuses and payment actions are readable without horizontal scrolling |
| 21 | Split 100,000 among the host, Lan and Minh | Each share is 33,333. Host covers the extra 1. Collect 66,666 |
| 22 | Split two expenses of 100,001 each among the same three friends | Each owes 66,666. The host covers 4 in total. Both receipts reconcile separately |
| 23 | Sign in with a different valid Google account, then with the configured owner | Only the owner can open host tools or submit management requests. Guests can use the shared link |
| 24 | Resolve a 200,000 receipt against a 310,000 request as fully settled outside the app | A single 310,000 settlement appears. No additional 200,000 credit. Replaying the event leaves the balance at zero |
| 25 | Instead return the 200,000 and record the return | A fresh message and QR request 310,000. The retired reference cannot settle it automatically |
| 26 | Open the example friend link after Lan pays | Four members, two to pay, ongoing. Gray host, green Lan, amber Minh and An. No management dashboard |
| 27 | Settle everyone, then reduce a paid share | Zero to pay. Highlight host and recipient until refund is recorded, then return host to gray and mark complete |
| 28 | Customize the proposed event ID and publish | Reject duplicates. Lock the ID. Equal amounts get distinct references. Replacing a QR changes only its version |
| 29 | Open Sự kiện and select draft and published rows on mobile and desktop | All columns remain readable. Both rows open the same owner layout and support editing directly on the event page. |
| 30 | Reveal, hide, reveal and reopen the receiving account | Masked again. Leading zeros survive. The payment view still shows the full recipient |
| 31 | Test a wrong bank account, invalid API token and missing webhook separately | Explain each failure, offer retry and withhold live QRs. Tests never credit balances |
| 32 | Change the recipient or switch environments | Previous verification cannot enable the new configuration. Retire affected requests and preserve history |
| 33 | Rename Minh, remove a member and add a new one | Minh keeps 002. No removed ID is reused. Replacing Minh's QR advances only his version |
| 34 | Close all pages, deliver a signed incoming payment twice, then reopen | One matching receipt, no QR and the updated status. A separate transfer with a new SePay ID is reviewed |

## 9. Release checks and references

Build the editor and summary first, then simulate payments and corrections with SePay test data. Before launch, verify the personal TPBank connection, beneficiary name, exact payment message, webhook delivery and recovery with a host-approved live test. Check QR image saving on the target phones. Confirm the retention period for settled events and how long shared links should remain accessible.

Official integration references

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
