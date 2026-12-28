# E07 · Issue a payment QR for one person

**Design for review** · Anyone viewing a shared bill can open and save a Test VietQR for a friend who owes money. The server fixes the recipient, amount and message. The host still confirms payments manually.

[Acceptance criteria](acceptance.md) · [Delivery plan](../EPICS.md#e07--issue-a-payment-qr-for-one-person) · [Friend workflow](../Bill-Sharing-Spec-v0.2.md#4-friend-workflow) · [Payment rules](../Bill-Sharing-Spec-v0.2.md#6-tpbank-vietqr-and-sepay) · [Vietnamese mockup](../../mockups/index.html)

The Test-only scope below describes the original E07 rollout. The current implementation issues VietQRs for the verified, selected environment. Only Test QRs display the sandbox warning on screen and in downloaded images. See the [deployment guide](../deploy-synology.md#5-optional-sepay-setup) for Live setup.

## Review example

Open `/s/TAP1` on two signed-out phones. Either viewer can choose **Xem mã QR** for any eligible friend. Both phones see the same request for Minh, even if Lan opens it on his behalf. A request identifies the share being repaid. It says nothing about the sender.

| Saved change | Lan · 001 | Minh · 002 | An · 003 |
| --- | --- | --- | --- |
| Open all three on the [example bill](../Bill-Sharing-Spec-v0.2.md#2-worked-example) | 310.000 ₫ · `CPCTAP100101` | 310.000 ₫ · `CPCTAP100201` | 150.000 ₫ · `CPCTAP100301` |
| Add 20.000 ₫ for Minh alone and reopen | Same | 330.000 ₫ · `CPCTAP100202` | Same |
| Confirm Lan's 310.000 ₫ in cash | **✓ Đã thanh toán** | Same | Same |
| Reverse that mistaken confirmation and reopen | 310.000 ₫ · `CPCTAP100102` | Same | Same |

The second row invalidates Minh's first image immediately on the server. Both viewers see the amount change before they can open his replacement. The fourth row illustrates why an identical amount can require a new code.

## Decisions proposed for review

| Decision | Recommendation and consequence |
| --- | --- |
| When to issue | Issue eligible requests when publishing. Retire invalid requests in the transaction that changes the bill or destination. Save missing replacements before displaying the shared bill. Each displayed CPC reference is ready for a direct transfer. |
| Where to show it | Use the public friend page and **Bạn bè** preview of a currently shared event. The owner preview uses the same public checks. Private drafts and sharing-off previews keep the breakdown only. Leave confirmation, reversal and refund controls in the editor. |
| Test scope | Use a verified Test profile with a dedicated mock recipient. Verification enables Test QR availability as part of sharing. Label both screen and saved image **Thử nghiệm · Không chuyển tiền thật**. |
| Rendering | Generate VietQR locally with the existing QRCoder dependency. No external image URL containing the account and message. Verify the payload against independently decoded SePay Test output. |
| Amounts outside the simulator range | Allow exact positive amounts that fit the QR format, including a 1 ₫ shortfall. Test those locally. A larger total than the format can encode stays available for manual settlement. |
| Sharing readiness | Every payable friend needs a current QR offer before publishing or restoring sharing. If a published bill loses an offer, pause its public page and payment routes. The link resumes once offers are available again. Sharing also supports completed bills and bills awaiting only reviews or refunds. |
| Freshness | Start the five-second visible check in E07 so even a missed update cannot leave a manually settled QR on screen indefinitely. E08 adds automatic settlement to that same refresh path. |

## What the viewer sees

In [friend-view.js](../../src/Campuchia/wwwroot/friend-view.js), add a separate **Xem mã QR** button beside the amount on eligible rows, outside the expandable summary. Give it an accessible name including the friend and short code. Keep the name, status and amount visible when the row expands. Use the mockup’s primary QR button and icon between the balance and expansion chevron. In the payment dialog, place the amount above the centered image and show the fixed recipient details below it. Existing paid, refund, review and host styles remain.

When setup is incomplete, show a link to **Tài khoản nhận tiền** in the sharing dialog. The host can finish setup there and then enable sharing. Before enabling sharing, extend the warning to mention that anyone who knows or guesses the link can see the full beneficiary and account in each available QR and save an image. Turning sharing off cannot retrieve saved files. In **Tài khoản nhận tiền**, distinguish verified settings from permission to show Test requests. Keep the masked [E06 sample](../E06/solution.md) separate and non-payable.

Selecting Minh opens a keyboard-accessible dialog. Start with **Đang kiểm tra phần chia…** and an empty image area. Only after a successful current response show the following together.

| Field | Example on the phone |
| --- | --- |
| Title | **Thanh toán cho Minh** |
| Warning above the image | **Thử nghiệm · Không chuyển tiền thật** |
| Số tiền | **310.000 ₫** |
| Ngân hàng · Người nhận | TPBank · NGUYỄN VĂN AN |
| Số tài khoản | `0012345678` |
| Nội dung | `CPCTAP100201` |
| Initial status | Đang chờ ngân hàng xác nhận. Giữ nguyên số tiền và nội dung chuyển khoản. |
| After a status check while pending | Chưa nhận được xác nhận. **Nếu bạn đã chuyển khoản, vui lòng không chuyển lại.** Hãy liên hệ người tạo nhóm. |
| Footer actions | **Lưu ảnh** · **Kiểm tra trạng thái** |

Use text nodes for names and fixed values. Offer no editable fields, partial amount, send action or guest confirmation. Keep the pending message after a manual status check until the request or its status changes. Place a close icon in the top-right corner. Use border lines between the header, body and footer, with whitespace between sections inside the body.

At 360 px stack controls and wrap long names. Keep the full message selectable and the square code sharp with a white border. Allow vertical scrolling. Announce changes via a live region, support Escape, and restore focus to the originating action or the updated member summary when the action disappears.

## One eligibility rule

Apply these gates in order on the server for every open, status check and image fetch. Use the same rule for availability in the shared view. A hidden button alone cannot enforce access.

1. Resolve the canonical four-character event code through [FindShared](../../src/Campuchia/Events.cs). Require `ShareStatus = 'on'` even with an owner cookie. Resolve the three-character member code within that event. Exclude archived members and host `000`.
2. Read the saved bill and [settlement facts](../../src/Campuchia/FriendView.cs) together. Require status `due` and a positive whole amount. Use the signed sum of open `MemberDues` after payments and refunds, cross-checked against share less effective net repaid. Fail closed on disagreement. Never total just the positive lines. A member under review stays blocked through edits. An unassigned review keeps the event pending without guessing a member.
3. Use the event's `AccountId`. Require the uniquely configured owner and the active `test` profile. Extract a common readiness reader from [Receiving.Snapshot](../../src/Campuchia/Receiving.cs) for use within the caller's SQLite transaction. Require the complete TPBank recipient, readable Test keys, current recipient, API and webhook passes at the saved revision and matching callback target. Honor E06's confirmed missing-name case. No fallback to another profile, browser session or provider call. Keep this reader independent of the scoped HTTP client in `Receiving` so singleton `Events` can use it.
4. Require a representable fixed amount and either an unchanged open request or a remaining version. Publishing, loading the shared bill and opening a QR reuse the same request. Status and image reads require the exact existing open request.

Use the [NAPAS QR IBFT format](https://www.kiemtrabank.com/documents/QR_Format_T%26C_v1.5.2_EN_102022.pdf#page=8) limit of 13 digits for field 54. For a larger total keep the bill and manual settlement available, show the owner **Số tiền vượt giới hạn mã QR** and issue nothing. Never round, split or omit the amount. The [SePay Test simulator](https://developer.sepay.vn/en/tien-ich-khac/test-mode/mo-phong-tao-ma-vietqr) accepts 1,000–499,000,000 ₫ in its form. Use that range for provider comparisons. The proposed local encoder also covers smaller exact debts such as a 1 ₫ correction. Actual bank limits remain a separate release check.

## Request identity and storage

Build exactly `CPC` + locked event code + permanent member code + version. Reuse the uppercase base-36 alphabet in [Events.cs](../../src/Campuchia/Events.cs). Versions run from `01` to `ZZ` (1–1,295) per event and member across all destinations. Never use a person's name, `00` as a version or the E06 diagnostic member `000`. Configure [SePay Test recognition](https://developer.sepay.vn/en/tien-ich-khac/test-mode/cau-hinh) with prefix `CPC`, alphanumeric suffix and minimum and maximum length 9.

Propose one STRICT table, `PaymentRequests`, directly in [Schema.sql](../../src/Campuchia/Schema.sql) on fresh databases. Update the [schema reference](../database-schema.md) at implementation. No migration, backfill or compatibility path.

| Fields | Constraints and purpose |
| --- | --- |
| `RequestId`, `EventId`, `MemberId` | Integer primary key and composite foreign key to `Members(EventId, MemberId)`. Use the stable internal identity even after a rename or archival. |
| `Version`, `Reference` | Checked integer 1–1,295. Unique `(EventId, MemberId, Version)`. Globally unique 12-character uppercase ASCII reference with CPC prefix, non-host member and nonzero suffix. Validate composition against the saved codes before insert. |
| `Amount` | INTEGER, 1–9,999,999,999,999 whole VND. |
| `Environment`, `DestinationVersion`, `Bank`, `AccountNumber`, `Beneficiary` | Immutable snapshot of Test, the owner's destination version, TPBank, 6–20 digits as TEXT and the verified display name. Keep historical destinations available for later reconciliation. Never store keys or image bytes here. |
| `IssuedAt`, `ClosedAt`, `CloseReason` | UTC timestamps. An open row has both closure fields null. Set both once on closure. Reasons cover payment, balance change, member removal, destination change and review. |

Add a unique partial index on `(EventId, MemberId) WHERE ClosedAt IS NULL`. Retain every issued row, including closed ones. The largest stored version is the member's last issued version. No second counter can drift. An unchanged open `ZZ` remains readable. When a replacement would overflow, hide the action, show **Đã hết mã QR cho thành viên này** to the host on the event page and keep other members and manual confirmation available.

## Lifecycle and transactions

| Committed action | Effect on previously issued requests |
| --- | --- |
| Rename, relabel, reorder or change expense lines without changing that person's final due | Keep the same amount, destination and code. Read the latest name for display. Do not bind validity to expense IDs, due IDs or event revision. |
| Change due, including to zero or a refund, or remove a member | Close only affected requests. A later eligible open gets the next version even if the amount has since returned to its original value. |
| Confirm a payment or reverse it | Close the paid request. Recalculate after reversal. Never reopen a closed row. Recording a refund cannot itself create a collection QR. |
| Turn sharing off, rotate credentials, start a recheck or lose a pass | Block access immediately. A published bill with a payable balance pauses while verification is incomplete. Keep its sharing setting and otherwise valid rows. Process bill changes even while hidden. |
| Change account number, beneficiary or environment | Advance E06 `DestinationVersion` and close all open requests for that owner across events, including hidden ones. Switching back still requires fresh verification and new codes. |
| Review attributed to a member | Block even if the amount still matches. E07 tests inject the review fact. E08/E09 will close the request in the write that opens the review and require a fresh version after return. |

**Write boundaries.** In [Events.Change](../../src/Campuchia/Events.cs) and [CommitPayment](../../src/Campuchia/Events.Payments.cs), reconcile open rows against final verified balances before committing. Compare with the final state once per command. A stale preview, failed save or rollback leaves the old QR intact. In `Receiving.Save`, close by owner in the same transaction that advances the destination. Never defer retirement until someone asks for a QR. Otherwise a change from A to B and back to A could revive an old image.

**Opening.** Use the same immediate SQLite transaction as the writers. Reload eligibility and the expected request identity. Reuse a matching open row or insert the next version once. A mismatch with an existing unclosed row indicates an invariant failure. Withhold the QR and report a safe diagnostic. Commit before returning any details. A simultaneous open or retry after a lost response finds the same row. Issuance leaves bill revision, update time, correction previews, dues, journal, payments and settings untouched.

**Reading.** Use a consistent read snapshot for metadata and status. Generate the PNG outside the write lock. Recheck the request and gates in a new read transaction after rendering and before sending bytes. A later commit may still race network delivery. Invalidate in-flight browser work on refresh signals and revalidate visible views as described below.

## Shared API

Extend the existing [shared route group](../../src/Campuchia/Program.cs). Preserve the top-level friend response. Add optional `qrKey` only on eligible member rows. It identifies the current offer, including before first issuance. Use a stable opaque digest of a canonical tuple of event code, member code, current or next version, amount and destination version. Keep it identical across first issuance and subsequent reads. It is a freshness comparison only. Every route enforces all gates independently.

Under `/api/shared/{code}/members/{memberCode}/qr`, send the selected row's key in `X-QR-Key` for fetch requests or in the `qrKey` form field for native downloads. Do not place it, the transfer message or bank data in a URL. Use same-origin fetch with no caching. Accept no amount, name, destination, reference or version override.

| Operation | Success |
| --- | --- |
| `POST /open` with empty body | 200 JSON containing only `qrKey`, `memberCode`, `name`, `amount`, `bank`, `beneficiary`, `accountNumber`, `reference` and `environment`. This idempotent public action can only materialize the current offer. It grants no bill or ledger writes. |
| `GET /status` | 200 with `qrKey` and current display name for that open request. No bank details, allocation or replacement. |
| `GET /image` | 200 `image/png` for the exact open request. |
| `POST /download` | Accepts a URL-encoded form containing only `qrKey` and returns a validated PNG attachment for existing clients. |

**Lưu ảnh** downloads the displayed PNG directly from its browser blob URL. Touch users can also press and hold the image to use the browser’s image menu. Both methods use the last validated image without a new server check at save time.

Check sharing first. Return indistinguishable 404 for unknown, draft, sharing-off and paused events on every route, and 404 for missing or archived members. For an accessible resource, return 400 for a missing or malformed key, an unexpected body or query overrides. Return 409 with a safe reason such as `paid`, `review`, `refund_due`, `unavailable` or `changed` when blocked, when a well-formed key is obsolete or when a read precedes issuance. Return 503 on transient storage or rendering failure. Errors contain no payment fields. Disallow cross-origin reads and cross-origin opens. Preserve host antiforgery checks and reject guest management requests.

Apply `private, no-store`, `noindex, nofollow` and `no-referrer` to every outcome. Keep credentials, provider results, host identifiers, bank evidence and reasons private. Never log request URLs, QR headers, payment details, images or response bodies. Keep bank details and messages out of event JSON, HTML, update signals and persistent browser storage.

## VietQR image

Use the [dynamic account-transfer example](https://www.kiemtrabank.com/documents/QR_Format_T%26C_v1.5.2_EN_102022.pdf#page=36) and [TPBank BIN reference](https://casso.vn/api-tpbank/). Build the ASCII tag-length-value payload from the committed snapshot. Use two decimal digits for each tag and byte length, including nested values.

| Tag | Value |
| --- | --- |
| 00, 01 | Format `01`, dynamic `12` |
| 38 | Subtag 00 = `A000000727`. Subtag 01 contains 00 = `970423` and 01 = the exact account string. Subtag 02 = `QRIBFTTA`. |
| 53, 54, 58 | `704`, invariant integer amount without separators, `VN` |
| 62 | Subtag 08 = the entire 12-character reference, with no surrounding text |
| 63 | Four uppercase hex digits of CRC-16/CCITT-FALSE over the payload through literal `6304` |

Use the primary account without a VA or an extra memo prefix, consistent with [SePay's account rules](https://developer.sepay.vn/vi/tien-ich-khac/tao-qr-code). Show the beneficiary separately from the encoded account. Render a high-contrast PNG at integer module scale with at least four white modules on every edge. Place the Test warning in a separate band outside that border so it survives saving. Use a generic filename such as `campuchia-thu-nghiem.png`. A QR can prefill fields outside Campuchia. It cannot enforce a transfer amount, revoke a saved screenshot or prove payment.

## Keeping an open dialog current

1. Wire [shared.js](../../src/Campuchia/wwwroot/shared.js) and the [owner preview](../../src/Campuchia/wwwroot/editor.js) to one dialog controller. Register any new browser module in the explicit asset list in `Program.cs`. Fetch the latest shared row on open, compare with the selected key, then request details and image for that key. Discard both if either fails. Keep the dialog outside the rerendered list.
2. Reuse [ShareUpdates](../../src/Campuchia/ShareUpdates.cs) after event commits. Also notify affected shared events after committed receiving changes and check transitions, including callback success. Send only the existing refresh signal. A preview subscribes while open. Refresh the public projection independently of unsaved owner forms.
3. Check immediately on focus, return to visibility, page restoration and **Kiểm tra trạng thái**. Check every five seconds while visible. Coalesce overlapping checks. Give each fetch a five-second deadline. Hide on backgrounding, offline, loss of stream pending revalidation or any failed check. Stop timers on close. The dialog uses the page’s existing bill refresh to check the member and QR key. An unchanged request keeps the same image and scroll position. No automatic issuance from a refresh.
4. Invalidate older responses on a new selection, dismissal, offline event or update signal. Clear the image, object URL, fields and save action together. Ignore delayed responses even after reconnect. On loss of connectivity show **Vui lòng kết nối lại để kiểm tra phần chia mới nhất** with **Thử lại**. Reconnect by fetching current data first.
5. On a QR route's 404, reload the shared bill to distinguish member removal from revocation. Clear the page if the bill itself returns 404. For other changes refresh the bill and show the new status. If still eligible, explain the old and new amount or **Mã QR cũ đã hết hiệu lực** for a same-amount replacement. Require **Xem mã QR mới** before showing a new image. On confirmation remove the action from the row and breakdown and replace the dialog contents with **✓ Đã thanh toán**.

E07 ends at checked display and download. The diagnostic webhook remains isolated. [E08 and E09](../EPICS.md#e08--confirm-incoming-transfers-automatically) own incoming receipts, matching, replay, late screenshots and dispute resolution. No real transfer or Live enablement is part of this review.
