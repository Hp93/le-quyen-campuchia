# E04 · Settle a member's outstanding dues

**Design for review.** Each expense creates a separate signed due for each friend with a nonzero share. One manual payment settles the complete set of that friend's open dues in the event. Each receipt retains the lines that explain its amount, even after the host changes the bill.

[Acceptance criteria](acceptance.md) · [Proposed database schema](../database-schema.md#memberdues) · [Delivery plan](../../EPICS.md#e04--record-payments-manually) · [Balance rules](../../Bill-Sharing-Spec-v0.2.md#5-how-balances-change)

## What Lan pays

Hùng confirms Lan's first 310,000 ₫ payment. Later he corrects karaoke from 360,000 ₫ to 270,000 ₫ and adds a 120,000 ₫ taxi shared by Hùng, Lan and Minh. Lan now owes just 10,000 ₫.

| Due ID | What the host sees in Lan's history | Signed amount (₫) | Receipt |
| --- | --- | ---: | --- |
| 1 | Lunch, 600,000 divided by four | 150,000 | 1 |
| 4 | Karaoke, 360,000 divided by three | 120,000 | 1 |
| 6 | Ice cream, 80,000 divided by two | 40,000 | 1 |
| 8 | Karaoke correction, 90,000 less 120,000 already settled | −30,000 | 2 |
| 9 | Taxi, 120,000 divided by three | 40,000 | 2 |

Between the two edits, Hùng owes Lan 30,000 ₫. Once he adds the taxi, **Xác nhận đã thanh toán** shows both signed lines and their net 10,000 ₫. Receipt 2 links to both. Receipt 1 still shows the original karaoke amount, participants and split. IDs in this example are illustrative.

## Agreed rules and proposed implementation

Each financial change has one action ID. Every journal row records its own creation time. The design below covers the current bill, its recorded changes and the payment history.

- Keep `Expenses` and `ExpenseMembers` for the current bill, including the host and people with zero shares. Store signed obligations in `MemberDues`. Keep the history in `ExpenseJournal`, `ExpenseMemberJournal`, `MemberJournal` and `MemberDuesJournal`. A nullable `PaymentEntryId` links many lines to one confirmation.
- Keep the current split calculator for equal shares and host rounding. Write dues in the same transaction as the bill change. Read the outstanding amount by summing open lines for one event and member. Independently reconcile it against the current bill and effective receipts.
- Use the complete set of due IDs for confirmation and the original receipt ID for reversal. Retire `SubmissionKey` and `ExpectedRevision` from the proposed payment schema. Keep `Events.Revision` for bill edits. A payment by Minh or an event title change alone should allow Lan's pending confirmation to proceed.
- Allow payments in drafts and with sharing on or off. Keep drafts private and labelled **Bản nháp** until publication. Show refunds due immediately. E05 adds correction previews and recording of actual refunds. E07–E09 add QR requests, bank confirmations and review.

## Record one action across four journals

Generate **one random UUID** on the server when a new business action begins. Pass that `ActionId` to every journal insert caused by the action, including changes to other members' dues. **Read the UTC clock separately at each journal insert** for that row's `JournalDateTime`. Two rows can have different times within one action or the same time across actions. Each journal row also has its own integer `JournalId`.

For example, Hùng reduces karaoke from 360,000 to 270,000 after Lan has paid. Minh still owes his original share. The four rows below belong to one transaction. A is shorthand for the same UUID on all four rows. Times show the UTC time of day.

| JournalId | ActionId | JournalDateTime | Journal | Action and recorded values |
| ---: | --- | --- | --- | --- |
| 101 | A | 12:00:00.101 | ExpenseJournal | Update karaoke. Amount becomes 270,000. |
| 102 | A | 12:00:00.102 | MemberDuesJournal | Add Lan's −30,000 adjustment with its initial fields. |
| 103 | A | 12:00:00.102 | MemberDuesJournal | Update Minh's open 120,000 line by setting SupersededAt. |
| 104 | A | 12:00:00.103 | MemberDuesJournal | Add Minh's replacement 90,000 line with its initial fields. |

The selection stayed the same, so this action creates zero participant deltas. Compare the old and new selection sets before saving. Capture actual removals explicitly, including those caused by expense deletion and member archival. Record the host and every other member on creation in `MemberJournal` so earlier display names remain available.

Write the current rows and journal deltas in the same SQLite transaction. An Add captures initial values, an Update captures changed values, and a Delete carries the original key. Use the [journal column rules](../database-schema.md#journal-tables) for all four tables. A payment or reversal also stores the action UUID on its immutable receipt so history can locate its effects. Only committed changes produce journal history. Retrying an already saved command returns its existing result.

### Reconstruct a receipt

Use the live tables for everyday balances. For private history, start with the receipt's linked dues. Each line can originate in a different action.

1. Find the Add in `MemberDuesJournal` for each due. Reconstruct the expense, selection and member names **at the end of that creation action**. For a correction, compare with the state immediately before the action. Treat a missing or deleted expense as a zero share. Archive and rename operations retain the original member IDs.
2. Apply the expense and member deltas in order. Start with Add, replace only changed fields on Update, and remove the historical row on Delete. A participant belongs to the selection when the last action for that expense/member pair was Add. Use member number zero to identify the host.
3. Recompute the original whole-VND split and separate host remainder. For adjustments, subtract prior signed settlements effective at issuance. Include a reversal only when it had already occurred at that point. Check the result against the stored signed due and the sum of linked lines against the receipt. If history is incomplete, flag the discrepancy to the owner instead of substituting today's bill.
4. Show the original breakdown even after subsequent changes. A reversal keeps its original receipt's breakdown accessible. A payment timestamp entered by the host can be backdated, so it cannot establish the order of saved actions.

**Ordering proposed for review.** Allocate increasing `JournalId` values across the four journals under SQLite's write lock. All rows from one action occupy a single ordered group. Use the group's smallest ID for the exclusive before boundary and largest ID for the inclusive after boundary. This resolves ties and clock changes while preserving actual row timestamps. It needs only the four journal tables. [Ordering and indexes](../database-schema.md#ordering-and-indexes)

## Generate dues when the bill changes

Run the following rules for every affected friend and expense, including former participants. Use stable IDs. Read the prior bill before overwriting selections or deleting an expense. Recalculate the saved bill once using the existing calculator. [Event writes](../../src/Campuchia/Events.cs) · [Split calculation](../../src/Campuchia/Calculator.cs)

1. Find the current share for this person and expense. Use zero for deletion, removal or deselection. A changed participant count can affect everyone on that expense. The host absorbs rounding and never gets a due.
2. Sum this person's signed lines for the expense linked to confirmations that are still effective. Exclude reversed receipts. This sum is the amount already settled for that expense.
3. Compute **required open amount = current share − already settled**. Use checked whole-VND arithmetic. This calculation includes earlier settled adjustments and avoids charging twice after repeated edits.
4. Keep an existing open line if its financial basis is unchanged. When the split, expense label or settled basis changes, mark the old open line superseded and insert a fresh line for the required amount if nonzero. An unpaid 120,000 share corrected to 90,000 gets one replacement for 90,000. A settled 120,000 share gets a −30,000 adjustment. Correcting that share again to 100,000 before settlement replaces −30,000 with −20,000.
5. Preserve settled lines permanently. Journal each new due and every change to its settlement or supersession fields. A member rename updates the roster and records the new display name in `MemberJournal`. A new member with the same name inherits nothing.

**Zero net.** Keep offsetting open lines visible in the owner's breakdown. For example, −30,000 and +30,000 require no transfer, receipt or refund. They count as zero for completion. A later nonzero settlement includes both lines if still open. An individual expense with a zero residual needs no open row.

**Reconciliation.** For each member, the signed sum of open lines must equal current shares minus effective net repayments. For the whole event, total spending equals host costs including rounding plus friend shares. Check both before committing financial changes. Roll back on a mismatch. Derive collection and refund totals by summing each member's positive balance or negative magnitude separately. Never offset one person's refund against another person's debt.

## Owner workflow

In **Thành viên**, expand an active friend's row with status `due`. Show **Xác nhận đã thanh toán** below the breakdown. Use the owner callback in [memberRows](../../src/Campuchia/wwwroot/friend-view.js) and the active roster to resolve the member's internal ID. Omit this action for the host, archived members, zero balances, refunds and people under review. The read-only renderer used by **Bạn bè** and the shared URL receives no owner callbacks.

Show the name, member code, each signed open line and the read-only net **Còn phải thu**. Remind the host **Chỉ ghi nhận khi đã nhận đủ tiền. Trang này không chuyển tiền.** Use the following fields in the [event editor](../../src/Campuchia/wwwroot/editor.js). Validate them again on the server.

| Field | Behavior |
| --- | --- |
| **Phương thức** | **Tiền mặt** (`cash`) or **Chuyển khoản đã xác minh** (`verified_bank`). The owner verifies the transfer outside the app. |
| **Thời gian** | Required. Default to the current Vietnam time, allow correction and label the time zone. Send an ISO 8601 instant with an explicit offset. Store UTC using the existing timestamp format. |
| **Mã giao dịch (nếu có)** | Optional for bank transfers, up to 60 characters. Preserve leading zeros. Clear it on switching to cash and reject a nonblank reference for cash. |
| **Lý do riêng tư** | Trim and require 1–280 characters. On blank input show **Cần nhập lý do xác nhận.** and focus the field. |

Add **Lịch sử hoạt động** beside the update time on the [owner page](../../src/Campuchia/wwwroot/index.html). Load this event's payment history on demand, newest recorded action first. Identify the member by name and code. Show the amount, method, payment time, optional reference, reason, recording host and recording time. Keep entries identifiable after rename or removal. Expand a receipt to show its immutable signed breakdown, including the old and new basis for adjustments. Render private text as text nodes.

Offer **Hủy ghi nhận** on each unreversed manual receipt outside review, even after settlement or removal. Show the original person, amount and payment time, explain that the balance will be recalculated, and require a separate trimmed reason of 1–180 characters. Cancel leaves everything unchanged. After confirmation, mark the original **Đã hủy ghi nhận** and show its linked reason, actor and time. A fresh confirmation creates a new receipt. Never edit or delete the original or offer to reverse a reversal.

## Owner API and retries

Use the authenticated routes under `/api/host/events/{id}`, the existing POST antiforgery check, strict JSON parsing and no-store responses. Scope every lookup to the session owner and event. [Route registration](../../src/Campuchia/Program.cs)

| Route | Proposed contract |
| --- | --- |
| `GET /payments` | Return the member IDs, current open lines with their IDs, signed amounts and summaries, and private history with linked breakdowns and reversals in one read transaction. Refresh on opening the confirmation form or history. |
| `POST /payments` | Submit the member, complete reviewed set of due IDs, positive net amount and payment details. |
| `POST /payments/reverse` | Submit the original `paymentId` and a separate private `reason`. Resolve member and amount on the server. |

Example for Lan's second receipt, with internal member ID `82` and display code `001`. Send database identities as decimal strings to preserve precision in the browser.

```json
{
  "memberId": "82",
  "dueIds": ["8", "9"],
  "amount": 10000,
  "method": "verified_bank",
  "paidAt": "2026-12-24T19:30:00+07:00",
  "reference": "001845",
  "reason": "Đã đối chiếu sao kê"
}
```

### Confirm the complete set

1. Disable repeated clicks. After a lost response retain the reviewed IDs and normalized payload for retry. Start a non-deferred SQLite write transaction before reading the owned event. Validate fields, reject empty or duplicate IDs and resolve every ID for the same event and member.
2. Check for a prior settlement first. If the IDs equal the **entire** linked set of one confirmation, compare member, amount, method, UTC payment instant, trimmed reason and optional normalized reference. Order of IDs is immaterial. An exact match returns the original ID and latest balances, even after reversal or later charges. Show the receipt's current reversal state. A subset of a receipt, mixed receipts or different details conflicts.
3. For a new payment, require an active friend outside review. Submitted IDs must equal **all** currently open IDs for that friend, including credits. Their sum must be positive and match the requested amount. Superseded IDs fail even when the total matches. An unrelated event revision alone does not block this check.
4. Insert a single confirmation for the server sum. Link exactly the reviewed open rows using an event, member and open-state predicate. Check the affected count and signed sum against the receipt. Roll back the whole transaction if either differs.

### Reverse one receipt

Check for an existing reversal first. An identical retry for the original payment and normalized reason returns the same reversal ID. A changed reason conflicts. For a new reversal require a manual confirmation with no prior reversal and no review on the member, including an archived member. Append one linked reversal. Leave the original receipt and all its due links intact.

Exclude the reversed receipt from effective allocations and regenerate affected open amounts using the latest shares and remaining settlements. Assign fresh IDs to replacements, even when the amount returns to an earlier value. Reversing receipt 2 above restores −30,000 and +40,000 under fresh IDs. Reversing receipt 1 instead, with receipt 2 still effective, leaves 310,000 due. Karaoke contributes 120,000 because 90,000 − (−30,000) = 120,000. A deleted expense with no remaining settlement contributes zero.

### Commit and refresh

On either new action, reconcile, increment the event revision once, set the server update time and return the current owner state. Commit before notifying open friend pages. A replay returns HTTP 200 with the original entry ID and current state, without another write or notification. Bill edits still check the event revision and show up-to-date dues and refunds on conflict. [Refresh signals](../../src/Campuchia/ShareUpdates.cs)

Use 400 for invalid fields, 401 for missing sessions, 403 for failed antiforgery and 404 for unknown or foreign targets. Use 409 for stale sets, changed amounts, ineligible actions or conflicting repeats. Show the latest breakdown on conflict and require a fresh decision. Never silently replace the reviewed set. Limit the request to the existing body size and verify the largest supported bill fits before release.

## Owner and friend views

- **Đã thu** sums effective repayments. **Còn phải thu** and **Cần hoàn lại** use per-member signed balances. Keep archived members with effective history visible outside the active headcount. Keep owner list and detail progress consistent. A zero-share friend with only a reversed receipt has no paid checkmark.
- Count positive balances outside review as payable. Show **Đã hoàn tất** when all member balances are zero and all reviews are clear. Explain outstanding refunds or reviews when nobody needs to pay. Sharing off continues to return 404.
- Preview and shared responses expose the current bill and public settlement results. Keep due IDs, journal entries, action IDs, historical participant lists, receipt links, methods, payment times, actors, reasons and references private. Send only refresh signals to open friend pages.

## Development and later integrations

Create development fixtures directly against the latest schema. Every confirmation must have a reconstructable breakdown from the first payment onward. [Database rules](../../AGENTS.md#database)

E07 should bind a payment request to the reviewed set and its amount. E08 must reconcile later notifications against prior settlements before crediting. Changing the payment destination can replace a QR independently of the dues.
