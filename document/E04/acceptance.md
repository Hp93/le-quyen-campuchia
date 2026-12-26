# E04 · Acceptance criteria for manual payments

**Proposed acceptance criteria for review.** These checks cover signed dues, the four delta journals and payment retries by due ID.

[Solution design](solution.md) · [Database schema](../database-schema.md#memberdues) · [Delivery plan](../../EPICS.md#e04--record-payments-manually) · [Spec acceptance tests](../../Bill-Sharing-Spec-v0.2.md#8-acceptance-tests)

## Reference event and expected balances

Use **Đi chơi** (`TAP1`, 24/12/2026) with Hùng (host, `000`), Lan (`001`), Minh (`002`) and An (`003`). Save lunch for all four at 600,000 VND, karaoke for Hùng, Lan and Minh at 360,000 and ice cream for Lan and Minh at 80,000. Publish and open `/s/TAP1` in two independent signed-out phone sessions. Use real owner actions and persisted receipts. Start independent scenarios from a fresh copy.

Run these steps in sequence. Compare the owner event, **Sự kiện**, **Bạn bè** preview and both open phones after each step. The owner sees the financial totals. Friends see the number still to pay, rows and overall status. Spending stays 1,040,000 VND, Hùng's share stays 270,000 and refunds stay zero throughout this sequence.

| Step | Đã thu | Còn phải thu | Đã trả | Friends to pay | Event status |
| --- | ---: | ---: | ---: | ---: | --- |
| Start unpaid | 0 | 770,000 | 0/3 | 3 | Đang diễn ra |
| Confirm Lan's 310,000 cash twice with the same submission | 310,000 | 460,000 | 1/3 | 2 | Đang diễn ra |
| Confirm Minh's 310,000 verified transfer | 620,000 | 150,000 | 2/3 | 1 | Đang diễn ra |
| Confirm An's 150,000 cash | 770,000 | 0 | 3/3 | 0 | Đã hoàn tất |
| Reverse Lan's original receipt | 460,000 | 310,000 | 2/3 | 1 | Đang diễn ra |
| Confirm Lan again using the fresh due IDs | 770,000 | 0 | 3/3 | 0 | Đã hoàn tất |

At every step, **Còn phải thu** minus **Cần hoàn lại** must equal total friend shares minus **Đã thu**. The final history contains four confirmations and one reversal. Only three confirmations contribute to the final balance.

## Expense lines and reconstruction

Each check starts from the reference event unless specified. Use generated due IDs from the owner response. The numbers in the solution are examples.

| ID | Exercise | Pass condition |
| --- | --- | --- |
| D01 | Save the three expenses. Inspect the selections, due rows and owner confirmation form before payment. | Nine selections include two host selections. Seven open dues cover Lan and Minh at 150,000, 120,000 and 40,000 each, and An at 150,000. The host has no dues. Lan's form lists exactly her three rows and a fixed 310,000 total. |
| D02 | Confirm Lan. Change the karaoke label, amount and participants, rename Minh, then delete karaoke and restart. | The original single receipt still links to the same three rows totalling 310,000. Expand it to recover each original label, full amount, participant IDs, codes and names, individual share and rounding. Karaoke still shows Hùng, Lan and Minh sharing 360,000 at 120,000 each. The live bill reflects deletion. |
| D03 | Split 100,001 among the three friends only and confirm Lan. Separately split 1 among the same three. | The first receipt reconstructs 33,333 per friend and 2 for Hùng as remainder, with Hùng absent from the selection. The second split preserves all selections, creates zero friend dues and assigns 1 to Hùng. |
| D04 | Before anyone pays, reduce karaoke to 270,000, then restore 360,000. Try Lan's original confirmation. | Both edits retire the affected open lines and create fresh IDs. The original IDs fail with 409 despite the restored total. Lunch, ice cream and all An's IDs survive. Superseded rows never count toward balances. |
| D05 | After Lan pays, reduce karaoke to 270,000, then increase it to 300,000 before settling any difference. Separately increase the original karaoke to 450,000. | The first −30,000 line is superseded by a single −20,000 adjustment. The independent increase creates +30,000. Each line shows the revised share and 120,000 previously settled. The original receipt stays intact. |
| D06 | After Lan pays, reduce karaoke to 270,000 and add the 120,000 taxi for Hùng, Lan and Minh. Confirm Lan again. | Before taxi, show a 30,000 refund. Then show −30,000 and +40,000 together with 10,000 due. One new receipt for 10,000 links both lines. Lan's total effective payments are 320,000 and her balance is zero. |
| D07 | Repeat D06 with a 90,000 taxi. Settle the remaining friends. Then add a 5,000 expense for Lan alone. | Lan's −30,000 and +30,000 stay open at net zero. She has no payment or refund action. The event can complete. Her later 5,000 confirmation includes all three open IDs. No zero-value receipt is created. |
| D08 | From the end of D06, reverse the second receipt. Separately reverse the first receipt while the second stays effective. | The first run restores −30,000 and +40,000 under fresh IDs. The second run opens 150,000 lunch, 120,000 karaoke and 40,000 ice cream. The 10,000 receipt still covers the original signed pair. Both histories preserve all original links. |
| D09 | Remove a paid member from an expense and change the participant count. Compare balances across owner and shared reads. | Every affected share reconciles. The removed share becomes zero, its settled amount produces a credit, and the remaining participants receive recalculated lines. Reads alone create no dues. |

## Journal entries and historical order

Use a fresh database with the [proposed journal definitions](../database-schema.md#journal-tables). Inspect committed rows across all four tables. Use a controllable clock for J02 and J03 so the test can distinguish a separate clock read from a reused time.

| ID | Exercise | Pass condition |
| --- | --- | --- |
| J01 | Create the host and friends, then add lunch shared by all four. Inspect journal rows for the lunch save. | Every member has an Add in `MemberJournal`, including host number 0. Lunch creates one expense Add, four selection Adds and three due Adds. All eight lunch rows carry one server-generated UUID. A later expense save uses a different UUID. |
| J02 | After Lan pays, correct karaoke to 270,000. Supply four successive UTC readings ending in .101, .102, .102 and .103 for the four journal inserts. | All four rows carry the same `ActionId`. In insertion order their `JournalDateTime` values match the four readings exactly, including the duplicate. The expense Update supplies only the new amount beyond its keys and metadata. Lan gets a −30,000 Add. Minh gets one supersession Update and a 90,000 Add. The selection journal receives no rows. |
| J03 | Save distinct operations in one millisecond and repeat with the clock moving backwards. Restart and reconstruct the bill at each boundary. | Each action has a distinct UUID. Under the proposed ordering rule, journal IDs increase across tables and commits. Original clock readings are preserved. Each reconstruction includes all changes from its action and excludes later actions. |
| J04 | Swap Minh for An on karaoke without changing the label or amount. Save the same selection again, then delete karaoke. | The swap journals one Delete for Minh and one Add for An, each with both key values. Unchanged selections and expense fields generate no deltas. Deleting karaoke journals each remaining selection removal and the expense Delete. The original keys and prior records remain readable. |
| J05 | Rename Lan twice, archive her and add another Lan. Reconstruct her earlier receipt. | Rename Updates set only `DisplayName`. The archival Update sets only `Archived` to 1. The new member has a separate Add and ID. Historical names, participant codes, shares and host rounding match the due creation actions. |
| J06 | Confirm Lan's three lines using a backdated payment time, retry, reverse, and retry the reversal. | The confirmation UUID links the receipt and three due Updates. Each Update supplies only `PaymentEntryId` beyond identifiers and journal metadata. Journal times record the actual inserts. The reversal and regenerated dues use a new UUID. Original links survive. Retries add no journal rows. |
| J07 | Fail the last journal insert during an expense edit and during payment confirmation. Read the bill and history after rollback, then retry successfully. | Source rows, dues, receipts, journal deltas, revision and update time roll back together. No refresh is emitted on failure. The retry commits one complete group. |
| J08 | Inspect the four journal definitions and try inserting missing source keys or an unsupported action type in a disposable database. | Each journal has a primary key, required metadata and required source key columns. All other source fields are nullable. Invalid rows fail. Each journal's foreign-key list is empty. Operational foreign keys remain enforced. |

## Confirmation and private history

| ID | Exercise | Pass condition |
| --- | --- | --- |
| P01 · spec 15 | Expand Lan. Check the displayed amount, cancel once, then confirm cash with a payment time and reason. | The amount is fixed at **310.000 ₫**. Cancel writes nothing. Success creates one receipt for Lan with the entered payment time, cash method, private reason, authenticated actor and server recording time. No bank setup is required. |
| P02 · spec 15 | For Minh choose **Chuyển khoản đã xác minh**. Enter `001845`, a reason and 19:30 on 24/12/2026 Vietnam time. Repeat on a fresh event without a reference. | Both submissions work independently. The first preserves the leading zeros and stores 12:30 UTC. History shows 19:30 Vietnam time even on a device in another zone. The event update reflects recording time. No bank call or transfer occurs. |
| P03 | Try blank, whitespace-only and 281-character reasons, a missing or invalid time, an unknown method and a 61-character reference. Switch from bank to cash and submit a reference through the API. | The UI clears the reference on switching. The API rejects each invalid payload with 400 and a field error. A blank reason shows **Cần nhập lý do xác nhận.** Valid 280-character reasons and 60-character bank references are accepted. |
| P04 | Target the host, a zero-share friend, an archived friend, a paid friend, a refund recipient and an identified review. Try 0, fractional VND, 200,000 and 320,000 against Lan's 310,000. | No ineligible row offers confirmation. The API rejects each invalid attempt. The debt remains unchanged. Two smaller submissions cannot combine into a payment. |
| P05 · spec 26 | After only Lan pays, keep her breakdown open on both phones. Compare with preview and reload the owner list. | Both phones update without navigation. They show **4 thành viên**, **2 người cần thanh toán**, **Đang diễn ra**, gray Hùng, green Lan with **✓ Đã thanh toán**, amber Minh at 310.000 ₫ and amber An at 150.000 ₫. Lan still shows 150,000 + 120,000 + 40,000, net 310,000 and zero due. The owner sees 1/3 and 460.000 ₫ to collect. |
| P06 · spec 19 | Finish the reference payments. Open **Lịch sử hoạt động** and choose **Hủy ghi nhận** for Lan. Cancel, try blank and 181-character reasons, then enter a valid reason. | Only the valid reversal changes balances. The dialog identifies the original receipt. History retains both reasons, actors and times and marks that receipt **Đã hủy ghi nhận**. Both phones reopen only Lan. Neither the reversal nor that original offers another reversal. A new confirmation restores completion. |

## Edits, sharing and completion

| ID | Exercise | Pass condition |
| --- | --- | --- |
| B01 | Before first publication confirm Lan, change the draft code, settle the others, then reverse Lan. Preview and publish. | Owner totals and progress follow the reference sequence. The owner badge stays **Bản nháp** while preview reflects settlement. Public HTML, JSON and update streams return 404 until publication. The new code publishes the latest balances and the original history survives. |
| B02 · spec 18 | Turn sharing off after Lan pays. Reverse Lan and confirm An while off. Re-enable and reopen the same bookmark. | All public routes stay 404 while off. Owner history and preview work. The original URL returns with only An paid, 620,000 to collect and two friends to pay. No payment action changes sharing. |
| B03 · spec 19 | Settle everyone, then add a 120,000 taxi shared by Hùng, Lan and Minh. Confirm Lan's new balance and reverse only that new receipt. | Lan and Minh each reopen at 40,000. An stays paid. Collection moves from 80,000 to 40,000 and back to 80,000. Lan's first 310,000 remains credited. Neither confirmation nor reversal replaces an earlier receipt. |
| B04 | With only Lan paid, reduce karaoke to 270,000. Separately repeat from a fully paid bill. | First case shows Lan owed 30,000, Minh due 280,000 and An due 150,000. Collect 430,000 and refund 30,000 separately. Second case shows zero to pay, 60,000 to refund across Lan and Minh, pink host and recipients, **Chờ chủ nhóm hoàn tiền** and **Đang diễn ra**. Edits remain available. No refund recording action appears yet. |
| B05 | Rename paid Lan, then remove her and add a new friend with her old name. Inspect history and reverse the removed member's mistaken receipt. | The payment follows `001` across the rename. Removal keeps her 310,000 refund visible outside the active count. The new member gets a fresh code, zero credit and no earlier expenses. Reversal clears only the archived obligation. The old receipt and reversal remain in private history. |
| B06 | Add a zero-share friend. On a separate bill pay Lan for her only expense, delete that expense and reverse the mistaken payment. Also test a host-only bill. | A zero-share friend without effective payments shows **Không cần thanh toán** and stays outside progress. A reversed-only history never produces a paid checkmark. With nobody to track, the list shows a dash and a published bill with no pending items is complete. |
| B07 | Use projection fixtures with zero payable friends and an identified review, an unassigned review, then a review plus refund. | All remain ongoing with the correct pending explanation. An identified review is purple, excluded from the payable count and blocks both confirmation and reversal for that person. No review action or QR is exposed. |

## Retries, concurrent edits and persistence

For every rejection, cancellation, rollback or exact replay, verify that the attempt adds no payment or journal row, advances no revision or update time and sends no new refresh signal. Compare against the latest committed state if another request won a race.

| ID | Exercise | Pass condition |
| --- | --- | --- |
| R01 | Send the same confirmation concurrently, discard the first success response, restart and retry the original payload. Repeat for a reversal. | Each action returns the same entry ID on all successful retries and advances the event revision once. One confirmation and one linked reversal exist after restart. Lan owes 310,000 again. |
| R02 | Replay a confirmation after reversal, then retry its IDs with a changed reference, reason, method, payment instant or amount. | The exact retry returns the original receipt ID, reversal state and current balance. Changed valid details return 409. The reopened lines have fresh IDs and remain outstanding. |
| R03 | Submit the same complete set in opposite orders in two tabs. Repeat with different reasons. Race reversals with matching and differing reasons. | Identical normalized requests return 200 with the same entry ID. Different details on the losing request return 409. Each race saves one action and advances the event revision once. |
| R04 · spec 17 | Race Lan's 310,000 confirmation against a lunch change to 640,000 from the same revision. Exercise both commit orders. | Edit first leaves Lan due 320,000. The stale payment conflicts and requires fresh confirmation. Payment first leaves 460,000 to collect in the edit conflict dialog. After the owner reviews and saves the edit, Lan owes 10,000, Minh 320,000 and An 160,000. Collect 490,000 with one receipt. |
| R05 | Fail the write after insertion but before commit, once for each action. Retry after recovery. Also test a lost response through the browser. | A rollback preserves the previous bill and history. The host sees a retry message and the form keeps the reviewed IDs and fields. Retrying after either failure results in exactly one applied action. |
| R06 | Create a fresh database from the latest schema. Save bills in all three sharing states, confirm payments and restart twice. Read list, detail, history, preview and public data again. | Codes, identities, sharing states, bills and linked dues survive. Committed history, revisions, timestamps and balances agree across permitted reads. |
| R07 | Submit an empty list, duplicate IDs, omitted credits, a subset of a paid receipt, a mixture of open and settled IDs, and IDs from two receipts. | Empty or duplicate lists fail with 400. Incomplete, mixed or superseded sets fail with 409, even if the total matches. No partial credit is possible. |
| R08 | Open Lan's confirmation. Confirm Minh in another tab and change the event title. Then submit Lan's original set. Separately add a new expense for Lan before she submits. | Unrelated writes keep Lan's IDs valid. A new obligation rejects the old set with 409 and shows the latest breakdown for explicit review. Both paths preserve the other tab's work. |
| R09 | Save two corrections within the same clock tick, with a payment between them. Reconstruct that payment after a restart. | The receipt reflects the first correction and its selected participants. The second correction affects only the current bill and later dues. Equal timestamps cannot make the history ambiguous. |
| R10 | Change only the karaoke participants and keep the amount and participant count fixed. Swap Minh for An, confirm Lan and then restore Minh. | Lan's original and replacement shares are both 120,000. Her receipt identifies An in the reviewed group. The live bill shows Minh. Replaying the old set cannot credit any member twice. |
| R11 | Force a failure after linking only part of the set. Test a reconciliation mismatch, a cross-member payment link and two open rows for one expense and member. | The transaction rolls back. Database constraints reject the foreign link and second open row. No receipt, partial settlement or public update survives failure. |

## Access, privacy and usability

| ID | Exercise | Pass condition |
| --- | --- | --- |
| A01 · spec 23 | Read history and try both writes while signed out, after logout and as another fixture account. Omit antiforgery credentials as owner. Try a member, due or receipt from another owned event and an ID belonging to Minh in Lan's set. | Signed-out requests return 401, missing antiforgery on authenticated writes returns 403, and unowned events or cross-event targets return 404. Client-supplied actor fields are rejected. No foreign record is returned or changed. |
| A02 | Use distinct private text and a bank reference. Inspect preview, shared HTML, raw JSON, update stream, errors and logs after confirmation and reversal. Open the link with a host session too. | Only owner history reveals private evidence. Shared data keeps the E03 field set and no-store headers. The stream carries only refresh signals. No private reason, reference, method, payment timestamp, actor, entry ID, due ID, action UUID, journal data or historical roster leaks. Neither preview nor the shared page offers management actions. |
| A03 · spec 20, 29 | Use desktop and 360 CSS pixels with a long accented name. Operate confirmation, history, cancellation, validation and reversal with keyboard and touch. Disconnect one phone, reverse a payment, then reconnect. | Vietnamese labels, icons and whole-VND amounts remain readable without horizontal scrolling. Focus reaches errors and returns to the originating control or member summary. The returning phone shows the latest balance. No QR action appears anywhere. |

## Verification and follow-up

For every financial scenario, check each member's open sum against the current share less effective receipts. Check each new confirmation against the sum of its linked lines. A later reversal must preserve that original sum. Validate the largest supported confirmation payload against the request body limit and reject oversized requests atomically.

Use the [HTTPS integration host](../../tests/Campuchia.IntegrationTests/TestHost.cs) for real database writes, access checks, retries and races. Let its reader fall through to production storage for payment cases. Reserve injected settlement facts for review states. Extend the [browser checks](../../tests/browser_check.py) for the owner and two phones. Follow the [test commands](../../README.md#run-the-checks).

E04 covers manual confirmation in spec 15, completion and reopening in 19, and the paid friend page in 26. Repeat 19 with recorded refunds in E05. Finish 15 by checking QR removal in E07 and a late callback without duplicate credit in E08. Repeat the race in 17 with a webhook in E08.
