# Campuchia delivery plan

Build one epic at a time. Each row describes a usable result and a test that can run without later features. The order is recommended. Use the [product spec](Bill-Sharing-Spec-v0.2.md) for business rules and the [mockup](mockups/index.html) for Vietnamese screens.

| Milestone | Epics | What you can do |
| --- | --- | --- |
| Private calculator | E01 | Split a bill and verify everyone’s share in one session. |
| First release for friends | E02–E04 | Save an event, share the breakdown and confirm payments manually. |
| Corrections | E05 | Safely revise bills after people have paid. |
| Bank payments | E06–E09 | Configure the recipient, issue QRs, confirm transfers and resolve exceptions. |

## E01 · Split one bill

**Deliver** a single-session calculator with the host, named friends and editable expenses. The host pays every expense. Start with everyone selected, allow any nonempty subset and keep new members out of earlier expenses. Show each person’s breakdown, the host’s share, rounding costs and total to collect.

**Start here**

- [x] Add the host once, then add Lan, Minh and An. Reject blank or duplicate names.
- [x] Add, edit and delete expenses. Require positive whole VND, a label and at least one participant. Offer select all, clear all and an individual share preview.
- [x] Split each expense separately. Round down each share and assign the entire remainder to the host, even if excluded.
- [x] Verify the examples below with automated calculation tests and the Vietnamese UI. No sign-in, persistence, links or payment setup is needed.

| Acceptance example | Expected result |
| --- | --- |
| Lunch 600,000 for all four, karaoke 360,000 without An, ice cream 80,000 for Lan and Minh | Total 1,040,000. Host 270,000. Lan and Minh 310,000 each. An 150,000. Collect 770,000. |
| Split 100,000 among the three friends only | Each owes 33,333. Host absorbs 1. Collect 99,999. |

## E02 · Save and manage private events

**Deliver** owner-only Google sign-in, sign-out, server-saved drafts and the responsive **Sự kiện** table. Show name, ID, date, members, totals, settlement progress and status as available. Default to today in Vietnam. Suggest a unique four-character event ID. Assign stable member IDs, reserving `000` for the host. Recheck expenses on the server and surface save failures.

**Test** with two Google identities and the E01 example. Only the owner can read or change drafts. Reload and reopen the draft with the same totals. Rename Minh, remove An and add a new friend. Minh keeps `002` and An’s ID stays retired.

## E03 · Publish a read-only friend page

**Deliver** a preview, a visibility warning and one permanent friend link derived from the event code. The sharing dialog shows a read-only, copyable URL and a switch. The first switch-on publishes the event and locks the code. Every saved edit is immediately available at the same URL and refreshes open friend pages. Show the event name, date, member count, number still to pay, overall status, last update and expandable rows. Keep host tools and private records out of shared responses.

**Test** with a saved event and a sample payment for Lan. On two signed-out phones, see four members, two still to pay and **Đang diễn ra**. The host row is gray, Lan green and Minh and An amber with **Cần thanh toán**. Reject guest writes. Save a bill edit and verify both viewers see it. Turn sharing off and check for HTTP 404. Turn it back on and open the same bookmark on both phones. [Solution](document/E03/solution.md) · [Acceptance criteria](document/E03/acceptance.md)

## E04 · Record payments manually

**Deliver** owner-only confirmation of a friend's full amount due on any saved event, including a private draft. Record cash or a verified bank transfer, payment time and an optional bank reference. Keep a private history with a required reason for each confirmation and reversal. Apply each submission once and refresh host totals and open friend pages. Keep drafts private and labelled **Bản nháp**. E08 introduces owner-controlled completion independently of payment progress.

**Test** on the published example. Reject an empty reason. Confirm Lan’s 310,000 twice with the same submission. Record one receipt, show **✓ Đã thanh toán** and leave 460,000 to collect. Settle everyone, then reverse Lan’s receipt. Only Lan reopens. Guests never see the reason or bank evidence. Repeat with sharing off and on a draft without enabling public access. [Solution](document/E04/solution.md) · [Acceptance criteria](document/E04/acceptance.md)

**Release checkpoint** — E01–E04 support manual collection. Friends pay outside the app. Keep edits available after payment. Show any refund due as pending until E05 adds correction previews and refund recording. Hide QR actions until the bank workflow is ready.

## E05 · Correct published bills and record refunds

**Deliver** a before-and-after balance preview before saving corrections, including edits to settled events. A successful save updates the live bill on its permanent link and retains identities and receipts. Track amounts to collect and refund separately. Record full refunds sent outside the app with a reason and history.

**Test** from two copies of the example after Lan pays. Adding a 120,000 taxi for the host, Lan and Minh reopens 40,000 for Lan. Reducing karaoke to 270,000 instead creates a 30,000 refund. Highlight the host and Lan until the refund is recorded. If Lan’s share later becomes 300,000, collect only 20,000.

[Solution design](E05/solution.md) · [Acceptance criteria](E05/acceptance.md)

## E06 · Configure and test TPBank and SePay

**Deliver** owner-only **Tài khoản nhận tiền** with editable beneficiary and account number, a reveal toggle, separate test/live API tokens and webhook secrets kept server-side. Bank linking stays outside Campuchia. Provide **Kiểm tra tài khoản** and **Kiểm tra SePay**. Report API access and signed webhook delivery separately.

**Test** without an event using a sandbox account and test callback. Preserve leading zeros and remask on close. Simulate an incorrect account, invalid token and missing callback independently. Changing the recipient or environment invalidates verification. Tests never settle a bill.

[Solution design](E06/solution.md) · [Acceptance criteria](E06/acceptance.md)

## E07 · Issue a payment QR for one person

**Deliver** viewable and downloadable VietQR requests using a verified destination, exact amount and fixed message. Any link holder can open an eligible QR. Fetch current data first. Block offline, revoked, settled, disputed or stale requests. Preserve unchanged requests and replace affected ones after a balance or destination change. Require a QR for every payable balance before enabling public access.

**Test** with a verified sandbox recipient and two equal balances. Decode both QRs. Lan gets `CPCTAP100101`, Minh gets `CPCTAP100201`. Reopening preserves the code. Changing only Minh’s balance advances his code to `CPCTAP100202`. A manual confirmation closes the open QR. Keep this delivery in test mode.

[Solution design](E07/solution.md) · [Acceptance criteria](E07/acceptance.md)

## E08 · Confirm incoming transfers automatically

**Deliver** host-controlled completion and reopening. For running events only, settle the exact total of unpaid dues once per issued request through a signed SePay webhook or automatic reconciliation at startup and every 15 minutes. Limit each scan to a configurable lookback of 24 hours by default. Save every run. Ignore settled requests and leave overpayments to the host and payer. Remove paid QRs and refresh visible payment views on focus, every five seconds and on demand.

**Test** the 24-hour boundary and saved run history. Complete an unpaid event and verify that payments stop. Reopen it with fresh QR versions. Use signed deliveries and simulated API responses. Pay while the server is offline, restart with all browsers closed and verify automatic recovery without manual replay. Deliver the same payment concurrently through both sources and accept it once. Reject invalid signatures and unrelated transfers. A late callback after manual confirmation cannot double-credit. Race an edit against payment and verify the final balance and receipt history agree.

[Solution design](E08/solution.md) · [Acceptance criteria](E08/acceptance.md)

## E09 · Resolve underpayments and retired requests

**Deliver** a private review queue for identified underpayments and eligible retired codes on running events. Exclude overpayments and transfers against cleared dues. Show **Đang kiểm tra** in purple and suspend the affected QR. Resolve outside the app, then record full settlement or return of the incorrect transfer with a private audit trail. Never combine partial transfers or guess an unidentified payer.

**Test** with saved review cases. Against 310,000, receiving 200,000 then 110,000 never auto-settles. Test both outcomes independently. Full settlement credits 310,000 once. Returning the incorrect funds creates a fresh request for the full outstanding amount. An old QR cannot settle it.

## Release checks

- Every screen uses Vietnamese, readable whole-VND amounts and keyboard-accessible controls. Verify long names at 360 px. Pair full-row colors with labels and icons.
- Test each epic with saved examples or simulated inputs. Repeat cross-epic checks when both parts exist. Keep live collection disabled until the account, API, signed callback, QR and exception paths pass together. Use a host-approved live test before launch.
- Leave multiple payers, unequal splits, other currencies and transfers initiated by the app outside this plan.

### Acceptance coverage

Numbers refer to section 8 of the spec. Repeated numbers identify checks that span deliveries.

| Epic | Spec tests |
| --- | --- |
| E01 | 02 (calculation), 03–05, 21–22 |
| E02 | 01, 02 (reload), 23, 28–29, 33 |
| E03 | 06, 18, 20, 26, 28–29 |
| E04 | 15 (manual), 17 (manual race), 18–20, 23, 26, 29 |
| E05 | 11–13, 17, 19, 27 |
| E06 | 30–32 |
| E07 | 06–07, 11–12, 15 (QR removal), 18, 20, 28, 30, 32–33 |
| E08 | 08, 10 (external overpayment handling), 15–17, 19 and 27 (owner completion), 34 (ignore after settlement) |
| E09 | 09, 14, 24–25 |
