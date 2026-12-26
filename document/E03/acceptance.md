# E03 · Acceptance criteria for the live friend page

[Solution design](solution.md) · [Delivery plan](../../EPICS.md#e03--publish-a-read-only-friend-page) · [Spec acceptance tests](../../Bill-Sharing-Spec-v0.2.md#8-acceptance-tests)

## Reference event

Use **Đi chơi**, code `TAP1`, dated **24/12/2026**. Add Hùng (host, `000`), Lan (`001`), Minh (`002`) and An (`003`). Save lunch at 600,000 VND shared by all four, karaoke at 360,000 shared by Hùng, Lan and Minh, and ice cream at 80,000 shared by Lan and Minh. Use an owner browser and two independent signed-out phone sessions. Use a fresh copy of the fixture for each independent edit scenario.

With no repayments, the host expects 770,000 VND and three friends need to pay. For the paid example, inject one confirmed payment of 310,000 for Lan through the test host. Both phones must then show **4 thành viên**, **2 người cần thanh toán**, **Đang diễn ra** and the following rows in order.

| Member | Share | Net repaid | Owes | Expected row |
| --- | ---: | ---: | ---: | --- |
| Hùng | 270,000 | — | 0 | Gray · Chủ nhóm · Đã chi |
| Lan | 310,000 | 310,000 | 0 | Green · ✓ Đã thanh toán |
| Minh | 310,000 | 0 | 310,000 | Amber · Cần thanh toán |
| An | 150,000 | 0 | 150,000 | Amber · Cần thanh toán |

## Permanent URL and sharing switch

| ID | Exercise | Pass condition |
| --- | --- | --- |
| S01 | Upgrade a populated E02 database, then restart the app twice. Try a known draft code and an unknown code. | The one new event column defaults to `draft`. Existing events, members and expenses survive. Both codes return the same generic 404 for shared HTML, JSON and update subscriptions. |
| S02 | Preview the saved draft, expand Lan, then go back. Open preview again and publish. Separately try first publication with no expenses and with one host-only expense. | Preview leaves the event private. The disclosure explains access for anyone who knows or guesses the code. Publication sets sharing on and exposes `/s/TAP1`. Empty drafts stay private with a field message. A host-only expense can publish and shows zero to pay. |
| S03 · spec 28 | Customize the draft code before publication. After publishing, submit a title/date edit with the same code, then try to change the code through the API with sharing on and off. Try using a duplicate code on another draft. | The title/date edit saves. The customized code stays locked in both published states, and duplicate codes remain invalid. The URL always uses the original published code. |
| S04 · spec 18 | Bookmark the link on both phones and keep one page open. As owner, turn the sharing switch off. Open the bookmark, fetch the JSON and try to reconnect the update subscription. Repeat the off command through the API. | The switch saves directly and the dialog stays open. The friend page clears names and amounts automatically. Every new public request receives an actual HTTP 404 and the generic **Không tìm thấy sự kiện** response for its route. Repeating the off command keeps sharing off. The owner can still edit and preview. |
| S05 · spec 18 | While sharing is off, change lunch to 640,000. Restart, verify the bookmark still returns 404, then turn the sharing switch on. Open the original bookmarks. Repeat the on command through the API and restart again. | Both phones use the exact original URL, including its path, and see lunch at 640,000 with 160,000 per person. The on state survives restart. The owner is told that earlier recipients regain access. |
| S06 | Disable clipboard permission, cancel the native share sheet, then successfully copy and device-share on a supported phone. Try a browser without native sharing. | Copy and device sharing use the identical absolute HTTPS URL. Canceling leaves sharing on. Clipboard failure offers selectable text. Copy still works when native sharing is unavailable. |
| S07 | Double-submit publication or a switch, drop the success response and reopen the dashboard. Fail a switch transaction before commit in a separate run. | A repeated request for the current target succeeds without flipping the state. Reading the dashboard resolves an uncertain result. A failed transaction preserves the prior accessibility and URL. |

## Saved edits reach viewers

| ID | Exercise | Pass condition |
| --- | --- | --- |
| E01 · spec 06 | Publish the unpaid example and leave both phones open. Change lunch from 600,000 to 640,000. Pause before Save, then save once. Immediately read the public JSON and observe the two untouched phones. | Before Save, both see 150,000 per lunch share. The first read after commit shows 160,000. Both open pages update automatically on the save notification. Totals are Hùng 280,000, Lan and Minh 320,000 each, An 160,000. The URL stays fixed and the owner performs no publish step. |
| E02 | In the paid example, add a 120,000 taxi for Hùng, Lan and Minh. Then on a fresh paid example change karaoke to 270,000 instead. | For the taxi, Lan's net repaid stays 310,000, her due becomes 40,000, Minh owes 350,000 and An owes 150,000. For the karaoke correction, Lan is owed 30,000, Minh owes 280,000 and An owes 150,000. Both phones see the saved outcome at the original URL. |
| E03 | On a published bill rename Minh, change an expense selection, delete an expense, then add a new member. Separately submit an invalid expense edit and inject a failure before a valid save commits. | Each successful save updates names, lines, amounts or counts as applicable. Minh keeps his member identity. New members have no earlier shares. The invalid and rolled-back saves produce no public change. A concurrent public read always returns a coherent bill. |
| E04 | Save twice rapidly, disconnect one phone, make another edit, then reconnect. Also save while a phone is first subscribing. | Both visible pages converge on the latest committed values and update time without owner intervention. The disconnected phone rechecks access on return. Repeating with sharing turned off during disconnection yields the unavailable state. |

## Breakdown, navigation and privacy

| ID | Exercise | Pass condition |
| --- | --- | --- |
| V01 · spec 06, 26 | Open the paid example signed out on both phones and compare with owner preview. Expand Lan, An and Hùng. | The rows match the reference table. Lan can still expand all three expenses and see their totals, selected names and her shares of 150,000, 120,000 and 40,000. An sees lunch only. Hùng sees 270,000 participation and zero rounding. The last update appears below the list. |
| V02 | Publish an expense of 100,000 shared only by Lan, Minh and An. Add a fourth friend with no selections. | The three participants each owe 33,333. Hùng's expanded row shows zero participation and **Phần lẻ người tạo nhóm chịu 1 ₫**. The additional friend shows **Không cần thanh toán** and counts in the five active members. |
| V03 | Test projection fixtures with everyone settled, then zero payable friends with a pending refund, an open review, and both. | Only the fully settled case shows **Đã hoàn tất**. Each pending case shows **Đang diễn ra**, zero to pay and the appropriate explanation. An identified review is purple. A pending refund highlights the host and recipient in pink and lists the amount due. |
| V04 · spec 20, 29 | On desktop and at 360 CSS pixels, navigate from **Sự kiện** to a draft and to a published event in both sharing states. Edit details and add an expense directly from the event page. Exercise the friend view with long accented names, large amounts, touch and keyboard. | All states use the same owner page with **Thành viên** and **Khoản chi** panels and direct editing controls. For the paid fixture the host sees progress 1/3, total spending 1.040.000 ₫, collection 460.000 ₫ and refunds 0 ₫. Labels, icons, amounts and focus stay readable without horizontal scrolling. |
| V05 · spec 23 | Request owner APIs signed out, submit a switch as the owner without antiforgery credentials, and try it as another authenticated fixture account. Open a shared link while signed in and attempt a guest write. | Owner APIs return 401 for guests, 403 on missing antiforgery credentials, and 404 for a valid owner request targeting an unowned event. Guest writes cannot change anything. The shared route always serves the read-only view. |
| V06 | Publish A and keep B off. Give both a member with the same short code. Inspect shared HTML, raw JSON, responses and logs while reading A, including with B's internal ID as an extra parameter. | Successful responses contain only A's public fields. B returns 404. Private identifiers, reasons, bank evidence, owner totals and management actions stay out of shared responses. Shared routes disable indexing and caching. Logs omit shared URLs. E03 presents no QR action. |

Exercise the SQLite migration, HTTP statuses and ownership through the existing HTTPS integration fixture. Use projection tests for settlement examples and browser checks for the two-phone live updates, sharing switch and layout. Verify device sharing on a real phone. When E07 adds QR routes, repeat S04 against bookmarked QR instructions while sharing is off. [Integration host](../../tests/Campuchia.IntegrationTests/TestHost.cs) · [Browser checks](../../tests/browser_check.py) · [Run instructions](../../README.md#run-the-checks)
