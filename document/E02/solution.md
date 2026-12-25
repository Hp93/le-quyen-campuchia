# E02 · Save and manage private events

**Solution** · [Acceptance criteria](acceptance.md) · [Delivery plan](../../EPICS.md#e02--save-and-manage-private-events) · [Product specification v0.2, revision 3](../../Bill-Sharing-Spec-v0.2.md) · [E01 solution](../E01/solution.md) · [Vietnamese mockup](../../mockups/index.html)

The host signs in with Google, creates a private draft and saves each confirmed edit. Reopening it on another device shows the same members, expenses and totals. Keep the existing ASP.NET Core application, Vietnamese editor and C# calculator. Use SQLite on a persistent Docker volume.

**The editor needs one current copy of each draft.** A single number on the event tells the server whether a tab is editing the latest copy. That same check prevents an uncertain retry from adding an expense twice. The only special case is creating the draft, when there is no saved event to check yet.

| Decision | Why it matters for this app |
| --- | --- |
| Keep Google sign-in, account ownership and sign-out | Only the configured user can sign in today. Each account sees its own bills if more users are admitted later. |
| Keep stable member numbers, server validation and one transaction per save | Friends can be renamed or removed. A saved expense must always have a valid selection and correct shares. |
| Keep the current revision and disable Save while a request is pending | A phone can lose a response, and the same host can have two tabs open. Both are ordinary draft-editing problems. |
| Leave out save histories, request fingerprints and automatic merging | The host can review the current bill if a save is uncertain. The app needs no record of every button press. |
| Defer publication, payment records and bank integration | E03 introduces public links. The payment epics have separate requirements for recording money received and handling duplicate notifications. |

## Host workflow

1. **Sign in.** Opening the host area while signed out shows **Đăng nhập bằng Google**. Successful owner sign-in opens **Sự kiện**. A different account sees a Vietnamese access-denied message and can choose another account.
2. **Create a draft.** **Tạo sự kiện** opens the title, date and proposed **Mã sự kiện**. The dialog shows the host’s account name as read-only text. Default the date using the server clock in `Asia/Ho_Chi_Minh` and store the chosen calendar date. Suggest an unused four-character code. Update the illustrative transfer description as the host types. For `TAP1`, show **Ví dụ nội dung chuyển khoản · CPCTAP100101**. Saving creates the draft and host member `000` together using the account name.
3. **Edit and save.** Open the E01 expense editor with the saved draft. Show each member's short ID beside their name. Each confirmed addition, rename, removal or expense edit saves once. Show **Đang lưu…** while pending and **Đã lưu** only after the server confirms. Opening an expense restores its saved selection. A new expense starts with all active members selected.
4. **Reopen.** Selecting a draft from **Sự kiện** loads the editor by its permanent internal key. Changing **Mã sự kiện** while drafting preserves the editor address, members and expense selections. **Đăng xuất** ends the host session and returns to sign-in.

### The Sự kiện table

Use one selectable row per event, with the name as a keyboard-accessible link. At 360 px, reflow the same row into labelled values and wrap long names. Keep the status readable as text. Selecting a draft opens its editor. E03 adds the host dashboard destination for published rows.

| Column | Example after saving the three expenses | Source |
| --- | --- | --- |
| Tên sự kiện / Mã sự kiện | Đi chơi / TAP1 | Saved title and current event code |
| Ngày / Thành viên | 24/12/2026 / 4 | Event date and active roster count, including the host |
| Đã trả | 0/3 | Settled friends out of friends with a balance or payment history. In a draft the numerator is zero and the denominator counts positive friend shares. Display a dash if nobody owes anything. |
| Tổng chi / Còn phải thu | 1.040.000 ₫ / 770.000 ₫ | Total spending and the calculator's sum of friend shares |
| Cần hoàn lại / Trạng thái | 0 ₫ / Bản nháp | Drafts have no receipts. A zero balance alone never completes a draft. |

## Google sign-in and private events

The Google **web client ID** identifies Campuchia. The **allowed email** controls who may sign in. Google supplies the permanent **subject** (`sub`) automatically. Campuchia uses it to find the existing `AccountId` that owns each event. Changing the configured address to another Google account gives that account access only to its own events.

1. **Configure your Google web client.** Register the site's HTTPS origin as an authorized JavaScript origin and the same origin followed by `/auth/google` as an authorized redirect URI. For example, use `https://localhost:56241` and `https://localhost:56241/auth/google` locally.
2. **Configure the owner.** Set `Google.ClientId` and `Google.AllowedEmail` in [appsettings.json](../../src/Campuchia/appsettings.json). Both values are required. Use the primary address Google returns for the account.
3. **Sign in.** Validate Google's paired CSRF values and use Google's .NET verifier to check the token signature, audience, issuer and expiry. Require a verified Gmail or Google-hosted Workspace address matching the configured address, ignoring case. Reject a mismatch with `403` before finding or creating the account by `Provider` and `ProviderUserId`. Refresh the private `Email` and `Name` from the verified Google profile. Store the verified email in the protected session cookie and recheck access on every request. [Google ID token verification](https://developers.google.com/identity/gsi/web/guides/verify-google-id-token)

Use ASP.NET Core cookie authentication over HTTPS with a host-only `Secure`, `HttpOnly`, `SameSite=Lax` cookie. A random session key in the protected cookie identifies a server-side session by its hash. Check expiry and admission on each request. Sign-out removes the session and clears the cookie. Require an antiforgery token for writes and sign-out. Send private pages and data with `Cache-Control: no-store` and recheck the session on history restore.

Protect the editor, including direct access to `/index.html`, and all host APIs. Unsigned API requests return `401`. Take `AccountId` from the session. Filter the list by that account and all detail and edit requests by both account and event ID. Return the same `404` for an unknown event or another account's event. Scope every member and expense lookup to the authorized event. Reject client-supplied ownership and cross-event references before writing.

## Draft storage and identities

Use `Microsoft.Data.Sqlite` in the existing application. An account owns many events. Each event has its own roster, including exactly one host with member number zero. A friend on a roster needs no login. The event's host label can differ between events owned by the same account.

### SQLite schema

Use PascalCase for table, column and index names to match the C# model. SQLite generates the internal integer keys for accounts, events, expenses and members. The extra `AUTOINCREMENT` keyword prevents reuse of a committed ID after deletion, so an old editor reference cannot identify a new expense. Google subjects and event codes retain their original text values. [SQLite integer keys](https://www.sqlite.org/autoinc.html)

**All timestamps are UTC.** Store and return them in a consistent ISO 8601 format, such as `2026-12-23T18:00:00.000Z`. Timestamp column names omit the UTC suffix. `EventDate` is a calendar date chosen by the host, stored as `YYYY-MM-DD`. At the instant above, a new event defaults to `2026-12-24` in Vietnam.

**All amounts are VND.** Store each expense in `Expenses.Amount` as SQLite `REAL`. Require positive whole đồng within the 12-digit limit. These integers are exactly representable in that range. Use integer division and remainders for the split. A future release can add `Currency` if needed.

The app initializes the database on startup from [Schema.sql](../../src/Campuchia/Schema.sql) and enables foreign keys on every connection. During development, recreate the database after a schema change. The application validates calendar dates and enforces E01's normalization and case-insensitive comparison of accented names. [Development reset instructions](../../README.md#reset-the-development-database)

```sql
PRAGMA foreign_keys = ON;
BEGIN TRANSACTION;

CREATE TABLE Accounts (
    AccountId INTEGER PRIMARY KEY AUTOINCREMENT,
    Provider TEXT NOT NULL CHECK (length(Provider) > 0),
    ProviderUserId TEXT NOT NULL CHECK (length(ProviderUserId) > 0),
    Email TEXT,
    Name TEXT,
    DisplayName TEXT,
    CreatedAt TEXT NOT NULL,
    UNIQUE (Provider, ProviderUserId)
) STRICT;

CREATE TABLE HostSessions (
    SessionKeyHash TEXT PRIMARY KEY,
    AccountId INTEGER NOT NULL REFERENCES Accounts(AccountId),
    ExpiresAt TEXT NOT NULL
) STRICT;

CREATE TABLE Events (
    EventId INTEGER PRIMARY KEY AUTOINCREMENT,
    AccountId INTEGER NOT NULL REFERENCES Accounts(AccountId),
    EventCode TEXT NOT NULL UNIQUE CHECK (
        length(EventCode) = 4 AND EventCode NOT GLOB '*[^A-Z0-9]*'
    ),
    Title TEXT NOT NULL CHECK (length(trim(Title)) > 0),
    EventDate TEXT NOT NULL,
    CreateKey TEXT NOT NULL,
    Revision INTEGER NOT NULL DEFAULT 1 CHECK (Revision >= 1),
    LastMemberNo INTEGER NOT NULL DEFAULT 0 CHECK (LastMemberNo BETWEEN 0 AND 46655),
    UpdatedAt TEXT NOT NULL,
    UNIQUE (AccountId, CreateKey)
) STRICT;

CREATE INDEX EventsByAccountDate ON Events(AccountId, EventDate DESC);

CREATE TABLE Members (
    MemberId INTEGER PRIMARY KEY AUTOINCREMENT,
    EventId INTEGER NOT NULL REFERENCES Events(EventId),
    MemberNo INTEGER NOT NULL CHECK (MemberNo BETWEEN 0 AND 46655),
    DisplayName TEXT NOT NULL CHECK (length(trim(DisplayName)) BETWEEN 1 AND 48),
    Archived INTEGER NOT NULL DEFAULT 0 CHECK (Archived IN (0, 1)),
    UNIQUE (EventId, MemberNo),
    CHECK (MemberNo <> 0 OR Archived = 0)
) STRICT;

CREATE TABLE Expenses (
    ExpenseId INTEGER PRIMARY KEY AUTOINCREMENT,
    EventId INTEGER NOT NULL REFERENCES Events(EventId),
    Label TEXT NOT NULL CHECK (length(trim(Label)) BETWEEN 1 AND 60),
    Amount REAL NOT NULL CHECK (Amount BETWEEN 1 AND 999999999999 AND Amount = CAST(Amount AS INTEGER))
) STRICT;

CREATE INDEX ExpensesByEvent ON Expenses(EventId);

CREATE TABLE ExpenseMembers (
    ExpenseId INTEGER NOT NULL REFERENCES Expenses(ExpenseId) ON DELETE CASCADE,
    MemberId INTEGER NOT NULL REFERENCES Members(MemberId),
    PRIMARY KEY (ExpenseId, MemberId)
) STRICT;

COMMIT;
```

**Account profiles.** `ProviderUserId` holds Google's subject for the `Google` provider. The provider and its ID identify the login, and `AccountId` owns the events. `DisplayName` is reserved for a future user override. New drafts use the override when present, then `Name`, then **Chủ nhóm** if the provider has supplied no name. The event stores the chosen host label when it is created. Existing host labels stay with their events.

**Ordering and identity.** Use `WHERE AccountId = @currentAccount ORDER BY EventDate DESC, EventId ASC` for the list. Display expenses by `ExpenseId` and members by `MemberNo`. A member's database key is unique across events. Each event has its own short numbers, starting at zero for the host. Every E02 event is a draft. E03 adds publication state.

**Expense membership.** The pair in `ExpenseMembers` prevents double selection. The foreign keys ensure both rows exist. The application checks that every selected member belongs to the expense's event and is active before saving. Keep this check in the single save path. The two-column table alone permits cross-event links through direct SQL, so test the rule through the API. Edits cannot change the event that owns a member or expense.

**Event codes.** Normalize lowercase ASCII input to uppercase and require exactly four characters from `A–Z` and `0–9`. A suggestion is available at the time it is shown. The unique constraint decides at commit. If two drafts claim the same suggestion, preserve the losing form, show **Mã sự kiện đã được sử dụng** and suggest another code. Allow changes while the stored state is draft. E03 locks the code at publication.

**Member IDs.** Allocate the next counter value when the server accepts an addition. Encode it as three uppercase base-36 characters, padded with zeros. The host is `000`, Lan `001`, Minh `002` and An `003`. A rename changes the label only. Archive a removed member and keep the counter. The next friend after An gets `004`, including after a restart. At `ZZZ`, reject further additions with a Vietnamese explanation. Allocate the member and advance the counter in the same transaction.

**Removing a friend.** Name the affected expenses when asking for confirmation. On save, remove the friend's selections and archive the member together. If an expense would have nobody selected, identify it and ask the host to edit or delete it before removal. Adding a new friend leaves all existing selections intact.

## Saving a draft

| Request | Result |
| --- | --- |
| `GET /api/host/events` | List the signed-in account's events with summaries. |
| `GET /api/host/events/new-defaults` | Return a suggested code, today's date in Vietnam and the signed-in account's host name. |
| `POST /api/host/events` | Create the event from the title, date, event code and creation key. Set host member `000` from the signed-in account and return the saved draft at revision 1. |
| `GET /api/host/events/{id}` | Load the draft, its current revision and the calculated breakdown. |
| `POST /api/host/events/{id}/changes` | Send one confirmed change and the revision the editor last loaded. Return the updated draft and breakdown. |

### Create once

Opening **Tạo sự kiện** generates a random `CreateKey` in the browser. Keep it for that form through retries. On the first submit, save the event and host together. If the same account submits that key again, open the existing draft with its current values. The database enforces one event per account and key, including simultaneous submissions. Use a fresh key for a new form.

This one field covers the point before the browser knows the new event's database ID. The visible event code can change, so it cannot reliably identify an earlier attempt. If another form claims the same code, show the code error and keep the form open. Only creation uses `CreateKey`.

### Edit once

The browser sends a change such as “add Kem for 80.000 ₫, shared by Lan and Minh” or “set the amount of expense 12 to 90.000 ₫.” The browser keeps its inputs and disables Save while waiting. The server handles the change in one SQLite write transaction.

1. Load the account's event. Compare its `Revision` with the one the browser sent. If they differ, return `409 Conflict` with the current owned draft and totals. Stop before making any changes.
2. Apply the proposed edit to a working copy. Validate event details and identities, then run the existing C# calculator to check the roster, amounts and selections. Return field errors in the editor. [Calculator](../../src/Campuchia/Calculator.cs) · [Validation](../../src/Campuchia/BillValidation.cs)
3. Write the changed rows, increase `Revision` by one and set `UpdatedAt`. Commit together. A failed transaction leaves the previous bill intact. Show **Đã lưu** only after the server confirms success.

Use a write transaction that acquires the SQLite write lock before reading the revision, so two requests cannot both pass the check and commit against the same revision. The editor needs only the current number. It keeps no earlier versions of the draft.

### When the connection drops

Setting an existing expense to 80.000 ₫ twice has the same result if nothing else changed. Adding a new 80.000 ₫ expense twice would charge the group 160.000 ₫. Two identical bills can also be intentional, so comparing their names and amounts cannot settle the question.

Keep the form and last confirmed totals visible. Show **Chưa xác nhận đã lưu**. **Thử lại** resends the pending edit with the **original revision**. Ordinary Save after a connection failure follows the same rule. Suppose the browser sent the edit at revision 7.

| What happened | What the host sees on retry |
| --- | --- |
| The server never saved the change and the draft is still at 7 | The save succeeds at 8. Kem appears once. |
| The save succeeded but its response was lost | The server sees 8 and returns the saved bill. The host can see Kem and close the pending form. The retry adds nothing. |
| Another tab saved a change | The server returns the latest bill. The host reviews it alongside the pending input, then discards the input or explicitly confirms a new save against the latest revision. |

Use one review flow whenever the revision has changed. Show the latest expenses and totals, preserve the pending edit, and offer **Bỏ thay đổi** and **Lưu thay đổi**. Require a fresh confirmation before applying the edit to that version. If the target was deleted, explain what changed and return to the current draft. The trade-off is one manual check after a lost confirmation. The server cannot tell which earlier request produced the current bill.

### Why a single host still needs a version check

You open lunch at 600.000 ₫ in two tabs. One tab corrects it to 640.000 ₫. The other tab still shows 600.000 ₫ and tries to save 620.000 ₫. The revision check gives you a chance to see the 640.000 ₫ correction before replacing it. Section 7 of the spec calls for this two-tab behavior. [Access and records](../../Bill-Sharing-Spec-v0.2.md#7-access-and-records)

### Reopening and storage

Store the expense amount and who shared it. When the host opens a draft, load the roster, expenses and selections together and run the same calculator as on save. For Kem, 80.000 ₫ shared by Lan and Minh gives each 40.000 ₫. Add each person's shares across expenses to obtain the totals.

The local database defaults to `src/Campuchia/App_Data/campuchia.db` when running the project. Set `DataDirectory` to override the directory. Mount a persistent volume at `/data` in Docker with write access for the container's non-root user. Use HTTPS for sign-in and authenticated requests. When terminating TLS at a proxy, configure ASP.NET Core to recognize the HTTPS scheme from that trusted proxy. A recreated container may require a fresh sign-in. [E02 acceptance criteria](acceptance.md)
