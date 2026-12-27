# E07 · Acceptance criteria for individual payment QRs

**Proposed for review.** These are expected results for the future implementation. Use Test accounts only. Never scan a fixture in a banking app or send money.

[Solution design](solution.md) · [Decisions for review](solution.md#decisions-proposed-for-review) · [E07 scope](../EPICS.md#e07--issue-a-payment-qr-for-one-person) · [Spec tests](../Bill-Sharing-Spec-v0.2.md#8-acceptance-tests)

## Review walkthrough

1. Publish the example below with a verified Test recipient. Open `/s/TAP1` on two signed-out phones. Expect four members, three to pay and no QR for the host. Expand the rows without creating a payment request.
2. Open Lan on one phone and Minh on the other. Compare the full account and **310.000 ₫**. Save both PNGs. Decode them with an offline reader. Only the messages and corresponding checksums differ.
3. Open Minh on both phones. Add **Nước** for Minh alone at 20.000 ₫. Both viewers lose the old image and see the change from 310.000 ₫ to 330.000 ₫. Select **Xem mã QR mới**. Only Minh advances to version `02`.
4. Open Lan on both phones. Confirm her full cash payment as the host with a reason. Both viewers see **✓ Đã thanh toán**. Her old image route is blocked. Minh and An still owe a combined 480.000 ₫.
5. Turn sharing off. Revisit the page and retry the saved HTTP requests. All return 404. The local PNG is still on the device. Turn sharing on and revisit the same link. Minh keeps version `02`.

## Fixtures and evidence

Start each case independently on a fresh SQLite database unless a sequence is stated. Use a controlled clock, a configured owner and two independent guest contexts. Capture the starting request rows, bill revision, update time, ledger and journals. For every denial check the HTTP response, visible actions and persisted state.

| Fixture | Setup |
| --- | --- |
| T | Use the [E06 verified fixture](../E06/acceptance.md#repeatable-test-setup) with fake TPBank account `0012345678`, beneficiary NGUYỄN VĂN AN, protected Test keys and three current passes. Block external calls in the default suite. |
| B | T plus published `TAP1`. Hùng `000`, Lan `001`, Minh `002`, An `003`. Lunch 600,000 for all, karaoke 360,000 excluding An, ice cream 80,000 for Lan and Minh. Host share 270,000. Collect 770,000. No payments or requests yet. |
| Q | B with all three first requests opened. Save each original key and PNG. |
| P | Q after confirming Lan's 310,000 manually. Lan's first request is closed. Collect 460,000. Minh and An keep version `01`. |
| R | Use [TestHost.SetSettlement](../../tests/Campuchia.IntegrationTests/TestHost.cs) to supply consistent balances and a member review. Also test an unassigned review independently. No production review controls are needed. |

### Independent decoding

Decode the **rendered image and downloaded file** with a QR reader independent of the encoder. Parse nested fields, lengths and checksum separately from application code. An image that merely loads or displays the expected text fails this check. Expect dynamic transfer to account, TPBank BIN `970423`, account `0012345678`, currency `704`, country `VN` and one exact memo in 62/08. Compare the beneficiary with the verified profile on screen.

| Local test vector | Field 54 | Field 62/08 | CRC for the proposed encoding |
| --- | ---: | --- | --- |
| Lan, first open | 310000 | `CPCTAP100101` | `ED89` |
| Minh, first open | 310000 | `CPCTAP100201` | `350B` |
| Minh, after Nước | 330000 | `CPCTAP100202` | `15B3` |

The checksums apply only to the [proposed tag sequence](solution.md#vietqr-image) and fake account. Lan's expected decoded text is one ASCII line.

```text
00020101021238540010A00000072701240006970423011000123456780208QRIBFTTA530370454063100005802VN62160812CPCTAP1001016304ED89
```

## Access and payment details

| ID | Exercise | Required result |
| --- | --- | --- |
| A01 | From B, open both guest pages and the owner's **Bạn bè** preview. Expand rows, refresh, then try status and image before opening. | Three eligible rows. All balances, counts and breakdowns agree. Both reads return 409. No request row or image yet. No new top-level shared fields. Only eligible rows have a key. |
| A02 | Open Lan and Minh from either guest. Open Minh again in the owner preview. Save both files. | Match the vectors above. Minh's title names Minh regardless of viewer. One row per friend opened. Fixed amount and message, full recipient, warning in both PNGs and dialog. No partial payment, editing or guest confirmation. |
| A03 | Reveal, mask, close and reopen the receiving settings during A02. Open the E06 sample. | Settings remask to **•••• 5678**. Both payment views preserve all digits. The sample still has no payment payload, download or effect on issuance. |
| A04 | Try a draft, unknown code and sharing-off event, as guest and as owner. Retry page, JSON, stream, open, status and image including a previous key and requests missing the header. | Same 404 for hidden events on each corresponding route. Private preview still shows the bill without an actionable QR. Private manual settlement remains possible. |
| A05 | Use another event's key, Lan's key on Minh, internal database IDs, malformed keys, query overrides, a body with a different amount or destination and cross-origin opens. Attempt guest edits and payment writes. | Wrong current key gives 409, malformed input 400, unknown member 404. No cross-origin open, private data or management access. All attempts leave the ledger, version history and settings untouched. |
| A06 | Check host, zero share, paid, refund due, refunded, removed and reviewed members. Inject R before opening and during an open QR, then edit the bill. Repeat with only the unassigned review. | No QR or download for any blocked member. Review stays purple with **Đang kiểm tra · Vui lòng không chuyển thêm** and is excluded from the payable count. Unassigned review prevents completion without blocking an arbitrary friend. |
| A07 | Inspect HTML, shared JSON, events, error bodies, response headers, URLs, browser storage and captured application logs across success and failure. | Match the [API allowlist](solution.md#shared-api) and cache, indexing and referrer rules. No bank fields in the bill, credentials, owner IDs, private payment evidence or review notes. No image service or browser call to SePay. |

## Balance changes and versions

| ID | Exercise | Required result |
| --- | --- | --- |
| B01 | From Q, rename Minh and edit a label. In one edit change ice cream to 120,000 and include the host alongside Lan and Minh. Preview and cancel another amount edit. | Minh keeps `002`, his message and his amount. The dialog follows his new name. Lan and Minh still owe 40,000 each for ice cream. No request retires on a preview or unchanged balance. |
| B02 | From Q, add Nước for Minh only. Try the old open, status and image requests before and after opening the replacement. | Old version closed at save. All old keys fail with 409 and no image. New explicit open matches the third vector. Lan and An retain their original rows. Both guests see the updated breakdown. |
| B03 | From Q, add Nước and then remove it before anyone reopens. Repeat with multiple intervening edits. | Original request stays retired even when due returns to 310,000. Next open is `CPCTAP100202` for 310,000. No unused intermediate versions. |
| B04 | From Q, confirm Lan with a missing reason, then valid cash. Repeat independently with verified bank transfer. Retry a successful submission, then reverse it with a reason. | Rejection leaves the QR intact. Success gives P with one receipt. After reversal collect 770,000. Lan opens `CPCTAP100102` for 310,000. No duplicate credit or reuse of version `01`. |
| B05 | From P, add the 120,000 taxi for Hùng, Lan and Minh. | Lan opens `CPCTAP100102` for 40,000. Minh opens `CPCTAP100202` for 350,000. An still has `CPCTAP100301` for 150,000. Collect 540,000. |
| B06 | From P, reduce karaoke to 270,000. Raise it to 330,000 first with the refund pending, then independently after recording the full 30,000 refund. | Initial refund 30,000, no Lan QR, Minh due 280,000. Pending branch still owes Lan 10,000. Recorded branch leaves net 280,000 and Lan opens version `02` for just 20,000. Original receipt and refund remain. |
| B07 | From Q, remove An and add a different friend. Customize a separate draft's code and publish. Try a duplicate code and a post-publication code edit. | An's key stops working. New friend gets `004` and starts at `01` once owing money. Duplicate and locked-code edits fail. Equal member numbers across events produce distinct references. |
| B08 | Seed valid history at version `09`, `0Z`, `ZY` and then `ZZ`. Seek replacements after changes. Exercise an alphabetic member code. | Next versions are `0A`, `10`, `ZZ`. Unchanged `ZZ` reopens. The next replacement is blocked with an owner warning. No wrap, duplicate, host code or effect on other friends. |
| B09 | Exercise signed dues of +50,000 and −10,000, a 1 ₫ due, the largest 13-digit amount and the first 14-digit amount in isolated fixtures. | Encode 40,000, 1 and 9,999,999,999,999 exactly. The last case preserves the bill and manual payment option, explains the limit to the owner and allocates nothing. |

## Destination, verification and sharing

| ID | Exercise | Required result |
| --- | --- | --- |
| C01 | Try to share a payable bill before verification and with a fully verified Live double. Remove each required pass independently after the link is published. Also try a stale revision, changed callback target, unreadable key or ambiguous owner. | A verified Live profile can publish and issue a Live QR. Incomplete verification blocks publishing with setup guidance. An existing public bill, JSON, stream and QR routes return 404 while a payable row lacks a QR. The private bill and manual controls remain usable. |
| C02 | In Q rotate only the token, then independently only the signing secret. Restart a check, force failure or timeout and complete the necessary checks again. Exercise pending name confirmation. | Every incomplete state pauses the public bill and hides open images. The permanent URL works again after all current passes. Same destination and amounts preserve the three original versions. A required name confirmation must be completed by the owner. |
| C03 | With Q, a second sharing-off event with issued requests and a separate owner's history, replace the recipient number with one ending in the same four digits. Repeat changing only the beneficiary. | In the settings commit, advance destination version and close every open request for that owner, including hidden events. Keep the other owner's data intact. No old key works. After rechecking and restoring access each formerly issued friend opens the next version with the new full recipient. |
| C04 | From P switch to Live and back to Test without issuing a Live QR. Restore verification. Also try an identical settings save without replacing credentials. | Switching hides old offers until the selected profile is verified. Returning to Test requires new passes. Minh and An advance to `02`. Lan remains paid with her original receipt. An identical save changes no version or pass. |
| C05 | Turn sharing off from Q, then back on unchanged. Repeat while adding Nước or confirming Lan while off. | Every route obeys A04 while off. The original link works again. Unchanged requests survive. Only the edited balance gets a new code. A paid row stays closed. A saved file on the phone survives revocation. |
| C06 | Send an E06 diagnostic probe and an authenticated fixture containing a friend's complete reference and exact amount to the selected environment's webhook. | The eligible probe can pass the delivery check without crediting a payment. The friend's matched payment follows the E08 settlement rules for its own environment. |

## Concurrency and failure recovery

Use barriers around the SQLite transaction or renderer to control commit order. Check persisted rows from a fresh connection after each case.

| ID | Exercise | Required result |
| --- | --- | --- |
| D01 | From B, release two first opens of Minh together. Drop a committed response, retry and restart the app on that same database. | Both opens and retry resolve to one `CPCTAP100201` with identical payment details. No bill timestamp, revision, correction token validity, ledger or journal changes. |
| D02 | Race opening with a balance edit, manual confirmation, destination change and sharing-off command in both orders. | If the change commits first, a stale open cannot issue. If open commits first, the later change immediately closes or hides the old request according to the lifecycle table. At most one open row per member. |
| D03 | Pause PNG generation after initial validation. Confirm payment, change destination, edit the balance or revoke sharing. Resume generation. Repeat between initial display and **Lưu ảnh**. | Final validation returns 409 or 404 as applicable. No stale bytes or fallback download. A response already sent before a change is discarded by the browser after an invalidation signal. |
| D04 | Fail a first insert before commit. Fail a closure during a bill save, confirmation or settings save. Separately fail rendering after issuance. | Rolled-back writes change neither business state nor request history. No half-saved setting, credit or retirement. Rendering failure exposes no partial dialog or download. Retry reuses the committed version. |
| D05 | Attempt duplicate references, duplicate versions, two open rows for one member, a cross-event member, zero amount and invalid closure fields directly in a fresh test database. | Each constraint rejects its invalid row. Retained closed rows still reserve their references. A later valid version can be inserted once. |

## Browser behavior

| ID | Exercise | Required result |
| --- | --- | --- |
| U01 | Open Lan on two phones with her row expanded. Confirm manually in another tab. Repeat with the refresh signal suppressed and a responsive server. | Both views remove the image, save control and row action and show **✓ Đã thanh toán**. The breakdown stays accessible. With a missed signal, the next five-second check detects settlement within ten seconds of commit. No reload required. |
| U02 | Keep a QR visible, hide the tab, change the bill, return to it and use **Kiểm tra trạng thái**. Try back/forward restoration. | Immediate revalidation on return, focus, restoration and explicit check. No timer while hidden or closed. A changed request shows the new balance or invalidation notice before offering a replacement. No silent switch or new version from polling. |
| U03 | Go offline before opening, during display and while saving. Stall a request for five seconds. Reconnect after an edit or revocation. | No stale image, payment fields or download. Show Vietnamese reconnect or retry guidance. Fetch current data before redisplay. Revocation clears the public bill. An archived member alone does not hide the entire event. |
| U04 | Delay Lan's response, select Minh or dismiss the dialog, then release Lan's response. Repeat with an old success arriving after a failed refresh. | No flash of Lan's image or details, no reopened dialog, no stale save. A list refresh preserves expanded rows. Renames refresh the displayed name without changing the request. |
| U05 | At 360 px and desktop, use a 48-character Vietnamese name, a long beneficiary, keyboard-only navigation and a screen reader. Save on a phone and decode the saved file offline. | No horizontal scrolling, clipped digits or obscured code. Distinct accessible actions, announced changes, clear labels and icons, visible focus, Escape and focus restoration work. PNG includes a readable Test warning outside the white border. |
| U06 | Enable sharing, inspect the disclosure and open the owner preview. Change verification or sharing from a second owner tab. | Warning covers full recipient visibility and saved copies. Preview follows the guest rules without exposing private controls. Changes invalidate the open dialog without discarding unsaved owner input. |
| U07 | Open a pending QR, then select **Kiểm tra trạng thái** while the amount is still due. Close it using the top-right icon. | Initial status is **Đang chờ ngân hàng xác nhận. Giữ nguyên số tiền và nội dung chuyển khoản.** The status changes after the check and emphasizes **Nếu bạn đã chuyển khoản, vui lòng không chuyển lại.** The footer contains the payment actions, and the header icon closes the dialog. |

## Verification plan and scope

- **Offline automation** — Add encoder and version cases to [unit tests](../../tests/Campuchia.UnitTests). Exercise routes, transaction races and the E06 handler through the [HTTPS test host](../../tests/Campuchia.IntegrationTests/TestHost.cs). Extend [browser checks](../../tests/browser_check.py) for independent viewers, stale responses and downloaded files. Run the [repository checks](../../README.md#run-the-checks), including E01–E06 regressions. Keep the existing E06 no-event verification test independent.
- **Sandbox comparison** — On a separate fresh instance use the [E06 sandbox setup](../../README.md#test-sepay-webhooks-locally) with a dedicated mock TPBank account. Complete both checks including the signed probe. In [Mô phỏng tạo mã VietQR](https://developer.sepay.vn/en/tien-ich-khac/test-mode/mo-phong-tao-ma-vietqr), select that same Test recipient, enter the example amount and each exact message, and check recognition with the [CPC template](https://developer.sepay.vn/en/tien-ich-khac/test-mode/cau-hinh). Decode both sources offline. Compare transfer type, bank, account, currency, amount and memo. Each checksum must validate independently. Artwork and extra provider fields may differ. Do not send a transfer. Record a missing prerequisite as unverified.
- **Review evidence** — Report case IDs, test results, browser and phone details, independently decoded fixture fields and any sandbox differences. Use synthetic data in screenshots. Leave real account details, signed payloads and credentials out of reports.

| Spec tests assigned to E07 | Evidence |
| --- | --- |
| 06, 07, 20 | A01–A03, B02, U01–U06 and independent decoding |
| 11, 12, 15 (manual QR removal) | B04–B06, D02–D03, U01 |
| 18, 28, 33 | A04–A05, B01–B03, B07–B08, C05, D01 |
| 30, 32 | A03, C01–C04, D02–D04 |

E07 acceptance requires the offline suite, browser and phone checks and sandbox comparison. The E05 refund follow-up in B06 also exercises spec 13. [E08 and E09](../EPICS.md#e08--confirm-incoming-transfers-automatically) cover automatic credit, late or duplicate receipts, settlement races with webhooks and actual review resolution. Exercise the Live path with a signed fixture in the offline suite and follow the release checks before collecting real payments.
