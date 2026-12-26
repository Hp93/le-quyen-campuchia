# E03 · One permanent link to the live bill

The host publishes **Đi chơi** once. Its friend page is `/s/TAP1` for the life of the event. When the host saves a lunch correction, the next read returns the corrected split and connected viewers see it without reloading. Switching sharing off makes that URL return HTTP 404. Switching it back on makes every existing bookmark work again.

[Acceptance criteria](acceptance.md) · [Product spec](../../Bill-Sharing-Spec-v0.2.md#publish-and-revise) · [Delivery plan](../../EPICS.md#e03--publish-a-read-only-friend-page)

## One column on Events

Use `Events.EventCode` for the public path. It is the unique four-character **Mã sự kiện** shown in the editor. Keep the internal numeric `EventId` for database joins and existing owner URLs such as `/events/42`. The public code is guessable. Before first publication or re-enabling sharing, tell the owner that anyone who knows or guesses the code can read the bill, including previous link holders.

Add one column to the existing table. Three states distinguish an editable draft code from a permanently locked code whose sharing is off.

```sql
ALTER TABLE Events ADD COLUMN ShareStatus TEXT NOT NULL DEFAULT 'draft'
    CHECK (ShareStatus IN ('draft', 'on', 'off'));
```

| Stored state | Owner view | Event code | Public page and data |
| --- | --- | --- | --- |
| `draft` | Event page with **Xuất bản** in the share dialog | Editable | 404 |
| `on` | Same event page with the sharing switch on | Locked | 200 with the current bill |
| `off` | Same event page with the sharing switch off | Locked | 404 |

For fresh databases, include the column in `Schema.sql`. For existing E02 installations, check `PRAGMA table_info(Events)` inside the startup write transaction and run the ALTER only when missing. All existing events start private. Keep the existing unique index on the code. The public read uses the current event, members and expenses. E03 needs no publication snapshot, event version history, token or link table. E02 already checks a single edit counter in `Events.Change` to handle stale editor tabs and retries. Keep that existing write check internal to editing. Sharing and viewing require only the event code and sharing status. [Schema](../../src/Campuchia/Schema.sql) · [Database startup](../../src/Campuchia/Database.cs) · [Event store](../../src/Campuchia/Events.cs)

## Publish, switch sharing, and save edits

Use the existing authenticated host route group with its session-account lookup and POST antiforgery filter. [Route registration](../../src/Campuchia/Program.cs)

| Route | Behavior |
| --- | --- |
| `GET /api/host/events/{id}/preview` | Return the saved bill through the friend projection in any of the three states. Viewing a preview leaves sharing as it was. |
| `POST /api/host/events/{id}/sharing` | Accept an explicit transition such as `{"from":"draft","to":"on"}`, `{"from":"on","to":"off"}` or `{"from":"off","to":"on"}`. Return the committed status and canonical path. |
| Existing `POST /api/host/events/{id}/changes` | Continue to accept valid edits in all three states. For published events accept title and date changes when the submitted code matches the locked code. Reject an attempt to change that code, including while sharing is off. |
| `GET /s/{code}`, `GET /api/shared/{code}` | Serve the dedicated friend HTML and current friend JSON respectively. Both check the code and sharing status on every request, even if the viewer has a host session. |
| `GET /api/shared/{code}/updates` | Subscribe a visible friend page to change notifications for this shared event. Require the same sharing check. |

**Change sharing.** Begin a non-deferred SQLite transaction before reading the owned event. Return 404 for an unknown or unowned event. Allow only the three transitions above. First publication validates the current saved bill with at least one expense, as in the mockup. In the owner dialog, name the event and show its current canonical URL. Publishing shares whatever has been saved when the transaction commits. An empty published bill can still be switched off or back on.

```sql
UPDATE Events SET ShareStatus = @to
WHERE AccountId = @account AND EventId = @id AND ShareStatus = @from;
```

If the state already equals the requested target, return success without writing. If it matches neither the source nor target, return 409 with the current owner-visible status. After an unknown network outcome, read the current state before offering another action. Repeating **Tắt chia sẻ** must never switch the link back on. Only `draft → on` performs first-publication validation. Switching access does not change the bill's displayed update time.

**Save a bill.** In the existing edit transaction read `ShareStatus` alongside the owned draft. Enforce the code lock before the details update, write the changed fields and recalculate once before committing. Notify viewers only after a successful commit. A validation error or rollback leaves the previous saved bill visible. An edit made while off is immediately available through the owner preview and will be visible at the same public URL when sharing resumes. The host can keep editing without republishing.

## Read the current bill

Start a single SQLite read transaction. Resolve the public code to an event with a parameterized query. Return the same generic Vietnamese 404 for an unknown code, a draft and a published event with sharing off.

```sql
SELECT EventId, Title, EventDate, UpdatedAt
FROM Events
WHERE EventCode = @code AND ShareStatus = 'on';
```

Extract the member, expense and selection queries from `Events.Load` into a transaction-taking bill loader. The owner entry point checks `AccountId`. The public entry point passes only the internal event ID returned by the query above. Load rows, run `Calculator.Calculate`, and read settlement facts for that same event inside the transaction. This makes an expense amount and its participants visible together, even when a save overlaps the read. Reuse the same projection for preview and the shared API. [Event loader](../../src/Campuchia/Events.cs) · [Calculator output types](../../src/Campuchia/Bill.cs)

| Friend response | Fields and derivation |
| --- | --- |
| Header | Title, calendar date, active member count including the host, number of payable friends, overall status and pending explanation when needed. Place the last bill or balance update time below the rows. |
| Member rows | Event-local member code, name, host flag, share, net repaid, due, refund due, public status, breakdown. Keep roster order by member number. Key settlement facts by event and permanent member identity. |
| Breakdown | In expense order, show the label, full amount, selected names and the person's share. Include a separate host rounding line whenever a remainder exists, including when the host was excluded. |
| Host detail | Participation cost and rounding total separately. If refunds are due, show the total and recipients. |

Use whole VND. For each friend, `due = max(0, share − netRepaid)` and `refund = max(0, netRepaid − share)`. Count positive dues outside review. Complete the event only when dues, refunds and open reviews are all clear. Production E03 supplies empty settlement facts. The test host can supply a confirmed 310,000 VND for Lan to exercise a paid row. Later payment entries remain attached to stable members through edits. Where an archived member has financial history, retain their financial row and omit them from the active headcount.

Serialize the friend fields explicitly. Keep account identifiers, internal database keys, session data, management actions, bank evidence, private reasons, collection totals and the event-wide expense list out of shared responses. Use `Cache-Control: private, no-store`, `X-Robots-Tag: noindex, nofollow` and a no-referrer policy for the shared routes. Apply the same sharing predicate to future direct QR routes.

## Updating a page that is already open

Fresh GETs see a save as soon as it commits. For phones already displaying the page, use a small in-process server-sent event subscription in the existing ASP.NET Core host. It carries only a “refresh” signal. An ordinary GET remains the single source of bill data.

1. On entry, render from the authorized GET. Register a listener keyed by the resolved internal event ID. Recheck access after registration and send an initial refresh signal to cover a save or toggle during connection setup.
2. After an event edit or sharing change commits, signal this event's listeners. The browser fetches the current JSON and updates rows, keeping expanded members open by short code. Coalesce signals received during a fetch into one follow-up GET so an older response cannot overwrite newer data.
3. On a sharing-off notification, connected viewers recheck immediately. A 404 clears the bill, closes the subscription and displays **Không tìm thấy sự kiện**. A direct visit or reload of the same URL while off receives an actual HTTP 404. Reopening the bookmark after sharing resumes loads the current bill.
4. Drop disconnected listeners. On focus, history restoration or reconnect, recheck sharing and fetch current data before displaying the bill again. A network failure gets a reconnect message. A restarted process needs only its SQLite data to resume serving viewers. The in-process notification design assumes the current single application instance.

## Owner and friend screens

Keep one read-only friend renderer for signed-out visits and owner preview. Reuse `money`, `moneyLine` and text-node helpers from the current browser code. Use keyboard-operable expandable rows, full-row coloring, icons and Vietnamese status text. A gray host, green settled friend and amber payable friend must remain distinguishable at 360 px. Show review in purple and refunds due in pink where the projection supplies them. E03 displays balances and breakdowns. QR actions arrive with E07. [Browser helpers](../../src/Campuchia/wwwroot/breakdown.js) · [Screen reference](../../mockups/index.html)

In **Sự kiện**, route every owner row to the same event page. The hero shows event information and settlement totals. **Thành viên** lists editable member rows with expandable breakdowns, and **Khoản chi** lists editable expenses and **Thêm khoản chi**. Each action opens a form on the event page. Keep those actions available in every sharing state. **Sửa thông tin** locks the code after publication. Use the same server projection for the owner rows and friend preview, with edit controls added only for the owner. In the share dialog, show **Ai biết hoặc đoán được mã sự kiện đều có thể xem tên, phần chia và trạng thái của mọi thành viên, cùng mã QR khi có.** Before turning sharing back on, also show **Liên kết cũ sẽ hoạt động trở lại.**

Place the sharing switch above the URL. Activating it saves the new state immediately and keeps the dialog open. **Sao chép liên kết** copies the HTTPS public origin plus `/s/` and the locked code. **Chia sẻ qua thiết bị** passes that same URL to the native share sheet. If clipboard access is denied, offer selectable text. While sharing is off, disable copying and hide device sharing. [Existing editor and navigation](../../src/Campuchia/wwwroot/editor.js)
