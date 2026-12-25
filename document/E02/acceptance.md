# E02 · Acceptance criteria for private events

[Solution and SQL schema](solution.md) · [Delivery plan](../../EPICS.md#e02--save-and-manage-private-events) · [Product acceptance tests](../../Bill-Sharing-Spec-v0.2.md#8-acceptance-tests)

For the release sign-in check, configure only A and use two distinct Google identities, A and B. For account isolation, the test executable substitutes two local identities at the Google verification and admission boundary. It exercises the application’s session middleware, HTTP handlers and SQLite queries. The real Google check requires a configured web client and account.

### Running the automated checks

From the repository root, run `dotnet test Campuchia.slnx` for the xUnit calculator and integration suites. The integration tests start an isolated HTTPS server and use a temporary SQLite database.

For the browser checks, start `dotnet run --project tests/Campuchia.IntegrationTests -c Release -- --serve-drafts`. In a second terminal run `python tests/browser_check.py` with Playwright and Edge installed. Each fixture launch uses a fresh database on loopback. Restart the fixture before repeating the suite.

## Google account setup and sign-in · spec 01, 23

| Exercise | Pass condition |
| --- | --- |
| Configure the web client ID and A’s Gmail address in `appsettings.json`. Vary the capitalization and sign in twice as A. | Both sign-ins resolve to the same account row. The owner supplies only the client ID and email. |
| Start with an empty database and no allowed email. Then configure A and sign in as B before A has ever signed in. | Both attempts are denied. B receives a Vietnamese access-denied message and the verified non-owner sign-in returns `403`. Neither attempt creates an account or a session. |
| Try an expired token, another client, an invalid issuer or signature, mismatched CSRF values, a missing or unverified email, or a different plus tag. | Each attempt fails before session creation. |
| Change the allowed email while A has an open session. Try accessing a draft from the old session. Then sign in with the updated Google address. | The old session loses access. A matching verified address with the same Google subject reopens A's drafts. A different subject sees only its own events. |
| Open **Tạo sự kiện** as A and save a draft. Then sign in with a new Google profile name for the same subject and create another draft. | The form shows the host in a read-only note. Each draft gets host member `000` with the name available at creation. The account row keeps the same ID and records the latest verified email and profile name. |
| Open the editor, its static entry point and a known draft while signed out. Call the list, detail, create and edit APIs directly. | The browser exposes only sign-in or denial. Private APIs return `401`. Draft contents and edit controls remain private. |
| As A, submit a mutation without an antiforgery token, then sign out correctly and use the back button and a previously valid session cookie. | The mutation fails without a write. The cookie no longer authorizes reads or writes after sign-out. The restored editor requires sign-in. Removing A from the deployment configuration also ends A's access on the next request. |

## Isolation between admitted accounts

Give A and B one event each, with distinct titles, codes and amounts so a leak is visible. Run the access checks in both directions.

| Exercise | Pass condition |
| --- | --- |
| Create a draft in one session, open **Sự kiện** and inspect the API response and table totals. Repeat with a forged ownership field in the create request. | A normal create stores the session account's ID. Each list contains only that account's events, counts and totals. An explicit ownership field is rejected without a write. |
| Open the other account’s editor URL and try to read or change the event directly. Repeat with an unknown event ID. | Both cases return `404`. The response reveals no draft details, and the owner’s saved data and revision stay intact. |
| Use the same `CreateKey` for separate valid drafts with different codes in A and B. Retry each creation. | Each account opens its own event. There are two events and two hosts in total. |
| Send an edit that references another event’s expense or member. Try another event owned by A and one owned by B. Repeat with an archived member. | The API rejects all three attempts before writing. Reopening both events shows the original selections and totals. |

## Save and reopen the reference event · spec 02, 29

1. Set the clock to 18:00 UTC on 23 December 2026. Start a new draft. Its date defaults to **24/12/2026**, including in a browser set to UTC. Enter **Đi chơi** and choose code `TAP1`. Sign in as Hùng so the app adds the host automatically, then add Lan, Minh and An in order.
2. Save lunch at 600,000 VND for all four, karaoke at 360,000 for Hùng, Lan and Minh, and ice cream at 80,000 for Lan and Minh. Reload, return to **Sự kiện**, and reopen. Repeat from a second device after signing in as the same account. The title, calendar date, member IDs, expense selections and breakdowns match on each read.
3. Verify the draft row shows **TAP1**, **4** active members, **Đã trả 0/3**, **Tổng chi 1.040.000 ₫**, **Còn phải thu 770.000 ₫**, **Cần hoàn lại 0 ₫** and **Bản nháp**. The editor shows Hùng at **270.000 ₫**, Lan and Minh at **310.000 ₫** each and An at **150.000 ₫**.
4. At desktop width and 360 px, use a long Vietnamese event name. Each value retains a visible label, amounts fit without horizontal scrolling, and the event link opens the correct editor using only the keyboard. An empty expense list displays zero totals and draft status.
5. Recreate the container with its original data volume. Then restore a consistent backup into a fresh volume and sign in again. Repeat the list, breakdown and account-isolation checks against the recovered data.

| Storage and ordering check | Pass condition |
| --- | --- |
| Save 999,999,999,999 đồng, reopen the event and inspect the expense. | SQLite stores `Amount` as `REAL`. The exact value survives reload, and fractional đồng are rejected. |
| At the same fixed instant used above, inspect account creation, event update and session expiry timestamps, and reopen the draft in two time zones. | Timestamps use the documented UTC format ending in `Z`. The event keeps the calendar date `2026-12-24` in both browsers. |
| Create two events on the same day and one on the next day. Add three expenses, change the first and delete the last, then add a replacement. | The list sorts by date descending and by event ID ascending within a date. Editing preserves expense entry order. SQLite generates a new integer ID for the replacement and reopening lists it last. |

## Event codes and member identities · spec 28, 33

| Exercise | Pass condition |
| --- | --- |
| Customize a suggested code to `tap1` on a fresh fixture. Try an accented letter, punctuation, three characters and five characters. Race two drafts for the same available code. | Valid input becomes `TAP1` and previews `CPCTAP100101`. Invalid input cannot be saved. Exactly one competing save succeeds. The other form keeps its inputs and offers another available code without disclosing the winning event or account. |
| Change the reference draft's code and reopen it using the original editor URL. | The code and example message update. The internal event key, participants, expenses and totals are preserved. |
| Rename Minh, remove An from the reference event, add a new friend and restart. | Minh keeps `002` and all three selections. After removal, lunch costs 200,000 per remaining participant. An's `003` stays retired. The new friend gets `004` with zero prior expenses. New expenses initially select all active members. |
| Try to remove the host or the only participant in an expense. On a separate fixture, advance the member counter to `ZZZ` and add another friend. | The host stays active. The editor identifies the expense that needs a new selection or deletion. Capacity exhaustion is explained in Vietnamese. Each rejected addition or removal leaves the revision and roster intact. |

## Validation, concurrent edits and recovery

| Exercise | Pass condition |
| --- | --- |
| Send a blank title, a duplicate normalized member name, a fractional expense, a nonpositive amount or an empty selection directly to the API. | Each invalid change is rejected with a field error. The editor explains it in Vietnamese and preserves the form. Reopening shows the last committed totals and revision. |
| Double-click **Tạo bản nháp**. Lose the first response, change the draft’s visible code in a separate tab, then retry the original creation form. | One event and one host exist. The form reopens that event using its current code. |
| Drop a request to add Kem before it reaches the server. Press **Thử lại** with the original revision. | The form retains the amount and selections. The retry adds Kem once and advances the revision by one. |
| Save Kem at 80,000 for Lan and Minh. Drop the response after commit and retry at the old revision. Test both **Thử lại** and ordinary Save in separate runs. | The editor shows the current bill for review. One Kem expense is present at 40,000 each. Closing the pending form leaves the revision and bill intact. Repeat for a new friend and check that only one short number was issued. |
| Deliberately add a second identical Kem expense from the updated bill. | Both expenses appear, totaling 160,000. Identical labels, amounts and selections are allowed. |
| Fail a write after some rows have been modified but before commit. | Reopening shows the original roster, counter, selections, totals and revision. The editor keeps the input and offers a retry without claiming a successful save. |
| Open lunch at 600,000 in two tabs at revision 7. Save 640,000 in the first and submit 620,000 from the second. | The first commits revision 8. The second receives `409` and shows the saved amount, proposed amount and revised shares. Discard keeps 640,000. In a separate run, confirm the proposed amount against revision 8 and verify 620,000 at revision 9. |

Run the sign-in and normal editing checks with A admitted. Use the two-account fixture for isolation checks. The guest-link part of spec 23, publication locking in 28 and published-row navigation in 29 continue in E03. E07 covers issued payment references and QR version changes in 28 and 33.
