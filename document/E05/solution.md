# E05 · Correct published bills and record refunds

**Design for review** · The host reviews the effect of one edit before saving. Friends keep seeing the saved bill until the host confirms. If the correction leaves someone in credit, the host returns the money outside Campuchia and records the full refund once.

[Acceptance criteria](acceptance.md) · [Delivery plan](../EPICS.md#e05--correct-published-bills-and-record-refunds) · [Balance rules](../Bill-Sharing-Spec-v0.2.md#5-how-balances-change) · [E04 settlement design](../E04/solution.md) · [Vietnamese mockup](../../mockups/index.html)

## What changes for Lan

Lan paid 310,000 ₫. Minh and An have yet to pay. The first two edits below start independently from that same bill. The last two rows show why the host must distinguish a **pending** refund from money **already returned**.

| Host action | Lan's share | Lan's net repaid | Lan's next step | Collect across event | Refund across event |
| --- | ---: | ---: | --- | ---: | ---: |
| Saved example | 310,000 | 310,000 | Settled | 460,000 | 0 |
| A · Add a 120,000 taxi for Hùng, Lan and Minh | 350,000 | 310,000 | Pay 40,000 | 540,000 | 0 |
| B · Reduce karaoke from 360,000 to 270,000 | 280,000 | 310,000 | Receive 30,000 | 430,000 | 30,000 |
| B1 · Raise karaoke to 330,000 while the refund is pending | 300,000 | 310,000 | Receive 10,000 | 450,000 | 10,000 |
| B2 · Return and record 30,000 first, then raise karaoke to 330,000 | 300,000 | 280,000 | Pay 20,000 | 470,000 | 0 |

Saving B creates a negative open due. It leaves the original receipt untouched. Recording the refund settles that due and reduces **Đã thu** by 30,000. Only the second action records money leaving the host.

## Decisions proposed for review

| Decision | Recommendation and consequence |
| --- | --- |
| When to interrupt a save | Require **Xem thay đổi** for expense adds, edits, deletes and member removals on any published event, including sharing off, and on drafts with payment history or reviews. Unpaid drafts keep quick entry. Details, adding a friend and renaming keep their existing save flow because they cannot redistribute shares. |
| Unit of review | Review one existing editor command at a time. Saving two changes separately publishes two revisions. Show even a label-only correction on a covered expense, since it can replace reviewed due IDs. |
| Who can receive a refund | Allow the owner to record refunds on any saved event, including private drafts and archived recipients. Require the full net credit for one person. Block an identified review for that person. |
| Mistakes | Follow the mockup's **Hủy ghi nhận** for a mistaken refund, with a new private reason. Block reversal of an incoming payment if it would leave that person's net repaid negative. Never undo an actual transfer through this control. |
| Storage | Use a signed `PaymentEntries.Amount` for both directions. A refund is negative in storage. The form and API accept a positive magnitude, with direction determined by the endpoint. |

E04 already saves corrections, maintains signed dues and displays pending refunds. E05 adds the review step, outgoing records and their history. QR issuance and replacement belong to E07, incoming notifications to E08 and disputed transfers to E09. Returning an uncredited bank transfer has no effect on net repayments and stays outside this workflow.

## Review a correction

Keep the existing expense form, participant checkboxes, per-person split preview and deletion warning. For covered commands the next action is **Xem thay đổi**. Use a second step in the same dialog. Keep the current values in memory until the host saves or discards them.

1. Show the edited expense, old and proposed label, amount and participants. For a removal, identify the person by name and code and list each affected expense. Explain that their payment history will remain. For deletion, show which expense disappears.
2. Compare **Hiện tại** and **Sau thay đổi** for **Tổng chi**, **Đã thu**, **Còn phải thu**, **Cần hoàn lại** and event status. Show the host's participation and remainder separately. The net already received stays fixed across an edit.
3. Show changed people first in member-code order, with a disclosure for unchanged people. Each row shows name, code, share, net repaid, balance direction and amount on both sides. Mark reopened debts **Cần thanh toán thêm** and new credits **Cần hoàn lại**. Show a review warning even when the amount changes. Include a departing member's zero proposed share and any credit.
4. Explain visibility. For sharing on, show **Các khoản đã trả được giữ nguyên. Bạn bè sẽ thấy thay đổi sau khi lưu.** For sharing off or draft, state that the change stays private. **Quay lại** restores inputs and invalidates the preview. **Hủy** discards it. Only **Lưu thay đổi** commits. Disable repeat clicks during requests.
5. On success render the returned owner state, announce **Đã lưu** and restore focus. Keep the published code and sharing setting. **Bạn bè** and the permanent link always show the latest committed view.

Example of the comparison for B, with unchanged rows collapsed on a phone.

| Xem thay đổi · Karaoke | Hiện tại | Sau thay đổi |
| --- | --- | --- |
| Tổng chi | 1.040.000 ₫ | 950.000 ₫ |
| Còn phải thu | 460.000 ₫ | 430.000 ₫ |
| Cần hoàn lại | 0 ₫ | 30.000 ₫ |
| Hùng · 000 | Chi phí 270.000 ₫ | Chi phí 240.000 ₫ · Hoàn 30.000 ₫ cho Lan |
| Lan · 001 | Đã thanh toán 310.000 ₫ | Phần chia 280.000 ₫ · Nhận lại 30.000 ₫ |
| Minh · 002 | Cần thanh toán 310.000 ₫ | Cần thanh toán 280.000 ₫ |

### Owner API and preview consistency

Paths below are relative to `/api/host/events/{id}`. Use the existing authenticated group, event ownership check, antiforgery header for POST, strict JSON and no-store responses in [Program.cs](../../src/Campuchia/Program.cs).

| Request | Contract |
| --- | --- |
| `POST /changes/preview` | Accept one [DraftChange](../../src/Campuchia/Events.cs) with its saved `revision` and one of the four covered kinds. Return `{ revision, shareStatus, before, after, affectedCodes, previewToken }`. |
| `POST /changes` | Send the same command and, when required, the opaque `X-Correction-Preview` header. Return the usual saved owner draft with current view and open dues. |
| `GET /preview` | Keep the existing read-only friend projection of the saved event. No pending commands or owner-only comparison fields. |
| `POST /payments/refunds` | Accept the same fields as a full payment, shown below. Return `{ entryId, draft, reversed }` as in E04. |
| `GET /payments` and `POST /payments/reverse` | Extend private history to include refunds. Reverse by original `paymentId` and private `reason`. |

**Build both sides from one snapshot.** In a deferred read transaction load the owned bill, revision, sharing state, archived identities, effective receipts, reviews and open dues. Reject a stale revision. Verify the current balances. Use one shared function to apply `addExpense`, `editExpense`, `deleteExpense` or `removeMember` to an in-memory bill for preview and save. Use a temporary expense key for an addition. Enforce [validation](../../src/Campuchia/BillValidation.cs), including active participants, and reject removing the host or the sole participant on an expense. Run the [calculator](../../src/Campuchia/Calculator.cs) over the complete candidate.

Each side contains spend, host participation, rounding, net received, collect, refund, active count, payable count, status, pending reason, affected expense breakdowns and member balances. Match by stable internal ID and use codes for display. Compare the union of both rosters. Flag membership, split, amount and status changes, including the host's refund list. Reuse [FriendView](../../src/Campuchia/FriendView.cs) with the same settlement facts for both sides. **Clear `OpenBalances` on the proposed side** so it calculates from proposed shares less net repaid. Saved open lines describe the old bill. Include a newly archived paid person in the proposed archived set. Preview allocates no database IDs, writes no rows and emits no refresh.

**Bind the save to the review.** Propose an ASP.NET Core Data Protection token scoped to this operation, covering account, event, revision, sharing state and a digest of the normalized command. Trim labels, validate IDs before sorting participant IDs and include the kind, target and amount. Keep the token in the dialog only. No stored pending bill is needed. This guards against submitting different inputs with an old preview. Sharing changes currently leave `Revision` untouched, so check `ShareStatus` explicitly.

**Save under the write lock.** Start the existing non-deferred transaction, reload the event and recompute whether preview is required. Check revision and any supplied token, including when the event has just been published. Revalidate and recalculate the command. Persist the changes through [Events.Change](../../src/Campuchia/Events.cs), allocate real IDs and [journal the deltas](../../src/Campuchia/Events.Journal.cs). Recalculate all affected people, including removed participants. Retain settled links. Supersede changed open lines and generate fresh nonzero residuals. Compare the resulting balances to the proposed projection before commit.

**Conflicts and lost responses.** Missing required, invalid or stale proof, or a stale revision, returns 409 with the latest owner draft using the existing edit conflict shape. Show the saved figures and retain applicable inputs. Require another preview and explicit save. If a target disappeared, explain and close. If a selected member disappeared, require the host to review the selection. After an uncertain save retry only the original command and revision. If it already committed, the old revision conflicts. Reload and show the saved state before offering further edits. Never resubmit an addition automatically at a newer revision.

## Record a full refund

In the owner view, offer **Ghi nhận hoàn tiền** on the recipient's expanded row and beside that recipient in the host's expanded list. Both open the same form. Resolve by stable member code to the owner-only `openDues.memberId`, including archived members absent from `bill.members`. Build the owner list from recipient rows so duplicate names cannot select the wrong person. Refresh the owner draft when opening. Show the current name, code, signed open lines, net repaid, share and fixed positive **Cần hoàn lại**.

**Chỉ ghi nhận khi đã hoàn lại đủ tiền. Trang này không chuyển tiền.** Require **Phương thức**, **Thời gian** and **Lý do riêng tư**. Reuse [E04 forms](../../src/Campuchia/wwwroot/payments.js). Default to Vietnam time, accept an explicit offset or UTC and store the UTC instant in `PaidAt`. Trim the reason to a required 1–280 characters. Allow **Tiền mặt** or **Chuyển khoản đã xác minh**. A bank reference is optional, trimmed to at most 60 characters with leading zeros preserved. Clear it on cash selection and reject a nonempty cash reference. Reject embedded nulls. **Hủy** writes nothing.

Example for B with illustrative database IDs and a positive amount in the request.

```json
{
  "memberId": "82",
  "dueIds": ["8"],
  "amount": 30000,
  "method": "verified_bank",
  "paidAt": "2026-12-24T19:30:00+07:00",
  "reference": "001845",
  "reason": "Đã hoàn phần karaoke cho Lan"
}
```

### Apply exactly once

Extend [payment writes](../../src/Campuchia/Events.Payments.cs) under the same SQLite write lock as edits.

1. Validate fields, positive whole amount and unique nonempty ID strings. Require every due to belong to the same event and friend. Derive the signed amount on the server.
2. Check exact replay before current eligibility. The entire linked set, direction, member, amount, method, normalized time, reference and reason must match one original entry. Return its ID, current reversal state and latest owner draft even after restart, further edits or reversal. Different valid details on used IDs conflict.
3. For a new refund require `refund_due` and every currently open due ID for that member. The signed sum must equal `−amount` and the projected credit must equal `amount`. Include positive offsets. For example, −30,000 karaoke and +20,000 taxi settle together with one −10,000 refund. Zero net needs no transfer. Other members' payments alone leave this set valid.
4. Insert the signed entry with server actor, recording time and action UUID. Link every reviewed line once with the existing open-state predicates. Write one `MemberDuesJournal` Update per link under that UUID. Check the affected count and sum. A refund can cover several expenses and earlier payments, so its links go to the adjusting dues. Leave original receipts and their links intact.
5. Reconcile, advance revision and update time once, commit and [notify open viewers](../../src/Campuchia/ShareUpdates.cs). Use this commit rule for edits and reversals too. Roll back all changes on any failure. An exact replay produces no new notification.

On 409 return `{ code, draft }`. Refresh the signed lines and disable confirmation if the credit disappeared or went under review. If the amount changed, make the host recheck what was actually sent. **Do not advise another transfer.** A mismatched external transfer needs private reconciliation outside E05. On connection loss retain the exact submission for **Thử lại**. Use 400 for field errors, 401 for missing authentication, 403 for failed antiforgery, 404 for unknown or foreign resources, 413 for oversized requests and 503 for unavailable storage.

## Ledger, reversal and presentation

**Proposed schema change.** In [Schema.sql](../../src/Campuchia/Schema.sql) allow `PaymentEntries.Amount` to be a nonzero integer from −9,007,199,254,740,991 to +9,007,199,254,740,991. Keep the existing keys, method, time, reference, reason, actor, action and reversal constraints. Apply directly to the definition with fresh development databases. No migrations, backfills, additional tables or currency columns.

| Entry | Stored amount | Effect on net repaid |
| --- | ---: | --- |
| Original incoming payment | +310,000 | Add 310,000 while effective |
| Original refund | −30,000 | Subtract 30,000 while effective |
| Reversal of that refund | −30,000 copied from original, with `ReversesEntryId` | Exclude original and reversal. Net repaid rises by 30,000. |

**History.** Add a derived `kind` of `payment`, `refund` or `reversal` to private history. Retain signed amounts in data. Show the direction with a Vietnamese label and the magnitude in headings. Keep entry links, signed line details, original participant names, prior allocations and deletion history through [receipt reconstruction](../../src/Campuchia/Events.PaymentBreakdown.cs). Distinguish entered transfer time from server recording time. History and status use entry order even for backdated refunds.

**Mistaken entry.** Require a trimmed reason of 1–180 characters. Under lock, check for a prior reversal first, returning the same ID on an identical retry. Reject a second reason, reversal of a reversal, identified review, or a resulting negative net repaid. Reflect those rules in `canReverse`. Keep original links, append the reversal and regenerate fresh residuals for its affected expenses against today's bill. Reversing B's refund after B2 changes Lan from owing 20,000 to being owed 10,000. Only cancel a record that was actually mistaken.

**Reconciliation.** Count only original entries without a linked reversal. Use checked whole-VND arithmetic and enforce existing exact numeric bounds on projected totals, including after reversal.

- Per expense and friend, open residual = current share (zero after deletion or removal) − sum of effective signed settled lines. The host gets no due.
- Per friend, balance = sum of open lines = current share − effective signed entries. Collect the positive part and refund the magnitude of the negative part. Never offset different people.
- Across the event, spending = host participation + host remainders + friend shares. Collection minus refunds = friend shares minus net repaid. Each original entry equals the signed sum of its permanently linked lines.

**Display.** Extend `SettlementReader` to derive `Refunded` from the highest effective original `EntryId` per person. Preserve effective history even when its sum is zero. Review takes precedence, then outstanding refund or debt. At zero balance show green **✓ Đã hoàn tiền** for a latest refund, **✓ Đã thanh toán** for a latest payment, otherwise **Không cần thanh toán**. Count either green state as settled. Include archived people with effective history in progress and exclude them from active headcount. Use the same progress rules in the list and editor.

Keep the [shared renderer](../../src/Campuchia/wwwroot/friend-view.js) read-only. Show a pink host with the total and expandable recipient list while refunds remain. Show each eligible recipient in pink with the amount owed. Return the host to gray after the last refund clears. Count only positive balances outside review as people to pay. Show **Đã hoàn tất** only when no collection, refund or review remains. Keep drafts labelled **Bản nháp** for the owner. Preserve public fields and sharing checks. Keep proposal data, IDs internal to storage, private history, evidence and management controls out of friend views and refresh messages.

## Suggested delivery order

1. Prove candidate calculations, review coverage and stale-save protection against the existing E04 payment fixtures.
2. Extend the signed ledger, history, refund endpoint, reversal guards and settlement projection. Exercise retries and both transaction orders.
3. Wire the two dialogs into the [owner editor](../../src/Campuchia/wwwroot/editor.js). Verify the [acceptance scenarios](acceptance.md) on private and shared events before enabling the workflow.
