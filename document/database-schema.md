# Campuchia database schema

**E04 design for review.** The application currently creates seven tables. The proposal adds `MemberDues` and four delta journals for a total of twelve application tables. `PaymentEntries` links each recorded payment or reversal to its action. The first six tables below describe the existing schema. [Current SQL](../src/Campuchia/Schema.sql) · [E04 solution](E04/solution.md) · [Acceptance criteria](E04/acceptance.md)

## Database setup and conventions

- The default file is `src/Campuchia/App_Data/campuchia.db` when running locally. Set `DataDirectory` to place the file in another directory. Startup applies the embedded schema in a transaction and enables foreign keys on every connection. Development and tests assume the latest schema. [Database rules](../AGENTS.md#database)
- All proposed tables use SQLite `STRICT` typing. Columns marked nullable below permit SQL `NULL`. Timestamp columns use UTC ISO 8601 text with milliseconds. `EventDate` is a calendar date in `YYYY-MM-DD` format.
- All monetary columns are named `Amount` and represent whole VND. `Expenses.Amount` uses `REAL` with a whole-number check. `PaymentEntries.Amount` and the proposed signed `MemberDues.Amount` use `INTEGER`. The amounts are numeric and the database has no currency column.

[Database startup](../src/Campuchia/Database.cs) · [Repository rules](../AGENTS.md)

## Proposed relationships

The diagram shows the operational foreign keys. The four journals retain original key values independently of the live rows. [Journal tables](#journal-tables)

```mermaid
erDiagram
    Accounts ||--o{ HostSessions : authenticates
    Accounts ||--o{ Events : owns
    Accounts ||--o{ PaymentEntries : records
    Events ||--o{ Members : has
    Events ||--o{ Expenses : has
    Events ||--o{ PaymentEntries : has
    Expenses ||--o{ ExpenseMembers : splits_through
    Members ||--o{ ExpenseMembers : participates_through
    Members ||--o{ PaymentEntries : receives_credit_through
    PaymentEntries |o--o| PaymentEntries : reverses
    Events ||--o{ MemberDues : contains
    Members ||--o{ MemberDues : owes
    PaymentEntries |o--o{ MemberDues : settles
```

## Accounts

A verified host account. Google sign-in looks up the account by the provider's stable subject and updates the provider profile fields when the host signs in.

| Column | SQLite type | Purpose |
| --- | --- | --- |
| `AccountId` | INTEGER | Auto-incrementing primary key. |
| `Provider` | TEXT | Nonempty identity provider name. The application writes `Google`. |
| `ProviderUserId` | TEXT | Nonempty provider subject. Unique together with `Provider`. |
| `Email` | TEXT, nullable | Email returned at sign-in. The host session check compares it with the email in the session. |
| `Name` | TEXT, nullable | Provider profile name. |
| `DisplayName` | TEXT, nullable | Optional preferred name. Name lookups for new event hosts and payment history use it first when present. |
| `CreatedAt` | TEXT | When the account row was first created. |

[Host sign-in and sessions](../src/Campuchia/HostAccess.cs)

## HostSessions

Revocable server-side sessions for signed-in hosts. Sign-out deletes the session row. Sign-in removes expired rows.

| Column | SQLite type | Purpose |
| --- | --- | --- |
| `SessionKeyHash` | TEXT | Primary key containing the hash of the session key. |
| `AccountId` | INTEGER | Foreign key to the authenticated account. |
| `ExpiresAt` | TEXT | Expiry time. Session checks require it to be later than the current time. |

## Receiving settings

E06 stores one active environment and configuration revision per owner in `ReceivingSettings`. `ReceivingProfiles` stores a separate TPBank recipient and encrypted credentials per owner and environment. Account numbers are digit strings so leading zeros survive. The destination version advances on recipient or environment changes.

`ReceivingChecks` stores the current recipient, API and webhook results per profile. `WebhookProbes` reserves unique diagnostic codes and keeps the accepted SePay ID and receipt time. The environment and SePay ID form a unique pair for accepted probes. Diagnostic writes never modify the event ledger. See the [E06 solution](E06/solution.md#state-storage-and-concurrency).

## Events

One saved bill. `AccountId` scopes owner operations. `EventCode` identifies the public URL when sharing is on.

| Column | SQLite type | Purpose |
| --- | --- | --- |
| `EventId` | INTEGER | Auto-incrementing primary key used by owner routes and foreign keys. |
| `AccountId` | INTEGER | Foreign key to the owner. |
| `EventCode` | TEXT | Globally unique code of four uppercase ASCII letters or digits. Locks at first publication. |
| `Title` | TEXT | Nonblank event name. |
| `EventDate` | TEXT | Date selected by the host. |
| `CreateKey` | TEXT | Client-generated identifier for retrying event creation. Unique per account. |
| `Revision` | INTEGER | Current version for checking stale writes. Starts at 1 and increases on each saved edit, confirmation, or reversal. |
| `LastMemberNo` | INTEGER | Last allocated member number, from 0 to 46,655. Starts at 0 and grows as friends join. |
| `UpdatedAt` | TEXT | Server timestamp of the latest saved bill edit or payment change, initialized when the event is created. |
| `ShareStatus` | TEXT | `draft`, `on`, or `off`. Defaults to `draft`. Only `on` allows public reads. Changing sharing leaves the bill revision and update time intact. |

The `EventsByAccountDate` index supports listing an account's events by date. [Event store](../src/Campuchia/Events.cs)

## Members

The event's roster. The application creates the host as member number 0 and renders it as `000`. Other numbers are displayed as three-character base-36 codes. Archiving preserves identity for payment history.

| Column | SQLite type | Purpose |
| --- | --- | --- |
| `MemberId` | INTEGER | Auto-incrementing primary key. Stable through rename and archiving. |
| `EventId` | INTEGER | Foreign key to the member's event. |
| `MemberNo` | INTEGER | Event-local number from 0 to 46,655. Unique with `EventId`. |
| `DisplayName` | TEXT | Member name, with a database check of 1–48 characters after trimming. |
| `Archived` | INTEGER | `0` for active and `1` for archived. Defaults to `0`. The host cannot be archived. |

The unique `MembersByEventAndId` index lets the payment table enforce that its member belongs to its event. The application checks active names for uniqueness within an event.

## Expenses

The expenses paid by the event host. Who shares each expense is stored in `ExpenseMembers`.

| Column | SQLite type | Purpose |
| --- | --- | --- |
| `ExpenseId` | INTEGER | Auto-incrementing primary key. |
| `EventId` | INTEGER | Foreign key to the event. The `ExpensesByEvent` index supports loading its expenses. |
| `Label` | TEXT | Expense description, with a database check of 1–60 characters after trimming. |
| `Amount` | REAL | Positive whole VND from 1 to 999,999,999,999. The database checks that the value has no fractional part. |

## ExpenseMembers

One row per person selected to share an expense.

| Column | SQLite type | Purpose |
| --- | --- | --- |
| `ExpenseId` | INTEGER | Foreign key to the expense. Deleting an expense cascades to its selections. |
| `MemberId` | INTEGER | Foreign key to the selected member. |

The composite primary key `(ExpenseId, MemberId)` prevents duplicate selections. The application checks that each selection belongs to the same event and that every expense has at least one active participant. Removing a member clears their expense selections and archives their roster row.

## MemberDues

**Proposed new table.** Each row represents one signed obligation or adjustment for one friend. A friend can have many open rows. One confirmation links every open row for that friend, including negative adjustments. The receipt amount equals the signed sum of its linked lines. A reversal points to the original confirmation and owns no lines.

| Column | SQLite type | Purpose |
| --- | --- | --- |
| `DueId` | INTEGER | Positive auto-incrementing primary key. Never reuse an ID, even when a reversal restores the same amount. |
| `EventId` | INTEGER | Foreign key to the event. |
| `MemberId` | INTEGER | Composite foreign key with `EventId` to `Members`. The server excludes the host. |
| `ExpenseId` | INTEGER | Required positive ID of the expense that generated this due or adjustment. |
| `Amount` | INTEGER | Signed whole VND. Positive means the friend owes money. Negative means the host owes money. Exclude zero. |
| `CreatedAt` | TEXT | Server time when this due was issued. |
| `SupersededAt` | TEXT, nullable | Server time when a changed calculation retired an open line. |
| `PaymentEntryId` | INTEGER, nullable | Composite foreign key with `EventId` and `MemberId` to the confirmation in `PaymentEntries`. Many lines may reference the same confirmation. |

### Lifecycle and constraints

| Derived state | PaymentEntryId | SupersededAt | Included in open balance |
| --- | --- | --- | --- |
| Open | Null | Null | Yes |
| Superseded | Null | Set | No |
| Settled | Set | Null | No, including after reversal |

Enforce mutually exclusive terminal fields with a check constraint. Set only one field once on an open row. Preserve all other values and retain terminal rows. The application verifies that a linked entry is a confirmation. A reversal leaves existing links intact and triggers recalculation with fresh open IDs as needed.

Use a partial unique index on `(EventId, MemberId, ExpenseId)` for open expense lines. Index `(EventId, MemberId, PaymentEntryId)` for history and retry lookups. Use the existing composite parent keys on members and payments.

The app physically deletes expenses. Validate the source expense against the owned event, using the prior bill for a deletion. Keep the historical expense ID after deletion. The existing auto-incrementing expense key prevents ID reuse.

## PaymentEntries

Private history for incoming payments and outgoing refunds recorded by the owner. The application appends a separate reversal if the owner corrects a mistaken entry.

| Column | SQLite type | Purpose |
| --- | --- | --- |
| `EntryId` | INTEGER | Positive auto-incrementing primary key. |
| `EventId` | INTEGER | Foreign key to the event whose balance changes. |
| `MemberId` | INTEGER | Member receiving payment credit. A composite foreign key with `EventId` enforces membership in the event. |
| `ActorAccountId` | INTEGER | Foreign key to the account that recorded the action. |
| `ActionId` | TEXT | Proposed unique server-generated UUID shared with journal rows for this confirmation or reversal. Each new reversal has its own UUID. |
| `Amount` | INTEGER | Signed whole VND amount with a nonzero magnitude up to 9,007,199,254,740,991. Incoming payments are positive and refunds are negative. A reversal copies the signed original amount. |
| `Method` | TEXT | `cash` or `verified_bank`. A reversal copies the original method. |
| `PaidAt` | TEXT | Transfer time supplied by the host for the payment or refund. A reversal copies the original transfer time. |
| `Reference` | TEXT, nullable | Optional verified bank reference of 1–60 characters, stored as text to preserve leading zeros. |
| `Reason` | TEXT | Required private reason. The limit is 280 characters for confirmations and 180 for reversals. |
| `RecordedAt` | TEXT | Server time when this action was recorded. For a reversal, this is when the reversal was recorded. |
| `ReversesEntryId` | INTEGER, nullable | Empty for original payments and refunds. For a reversal, links to an original entry in the same event and for the same member. Uniqueness permits one reversal per original. |

The `PaymentEntriesByEvent` index supports reading history newest first by entry ID. The unique key on `(EventId, MemberId, EntryId)` backs the reversal's composite foreign key. Net repayments sum signed original entries with no linked reversal. At zero balance, the last effective entry by ID determines the paid or refunded status. [Payment writes and history](../src/Campuchia/Events.Payments.cs) · [Settlement calculation](../src/Campuchia/FriendView.cs)

### Retry identity

An exact payment or refund retry matches the complete set linked to one entry and its normalized details, including direction. A reversal retry matches the original entry and reversal reason. The event revision guards bill edits. The server assigns `ActionId` to connect entries with their journal rows. [Refund write rules](E05/solution.md#apply-exactly-once)

## Journal tables

Each of the four proposed journals mirrors its source table's identifiers and fields. Store the common columns below plus the source columns in the next four sections. Each journal has its own primary key constraint on `JournalId`. The original key values are required and may repeat across journal rows. **Journal tables have no foreign key constraints.** Their history survives deletion of source records.

| Common column | SQLite type | Purpose |
| --- | --- | --- |
| `JournalId` | INTEGER | Positive primary key. The proposed writer assigns values in order across all four journals. |
| `ActionId` | TEXT | Required random UUID, generated once per business operation. Reuse across all journal tables and rows touched by the same operation. |
| `JournalDateTime` | TEXT | Required UTC time read separately when inserting this particular row. Store milliseconds, including when several readings happen to match. |
| `JournalActionType` | TEXT | Required. Restrict to `Add`, `Update` and `Delete`. Describes this row's change within the operation. |

Append one row per actual source-row change. Add stores the initial state, including default values. Update stores only changed values alongside the source key and common columns. Delete records just the key and common columns. Omit no-op writes. Journal payload columns are nullable and have no source defaults. Source-table uniqueness and required-field checks belong on the live tables. The server validates each journal action against the source change in the same transaction.

For Update, null means the field was untouched. The only nullable source fields in these four tables are `MemberDues.SupersededAt` and `MemberDues.PaymentEntryId`. Each can be set once. Reversals retain the link and issue fresh lines, so neither field ever needs an explicit update to null. A future field that can be cleared would require a way to distinguish clearing from omission.

### ExpenseJournal

| Source column | SQLite type | Delta rule |
| --- | --- | --- |
| `ExpenseId` | INTEGER | Required original key on every row. |
| `EventId` | INTEGER, nullable | Owning event on Add. |
| `Label` | TEXT, nullable | Initial description or new description on rename. |
| `Amount` | REAL, nullable | Initial or revised whole-VND expense total. |

An amount-only edit fills `Amount` and leaves `Label` and `EventId` null. To recover an expense before deletion, replay the original Add and later changes up to the required boundary.

### ExpenseMemberJournal

| Source column | SQLite type | Delta rule |
| --- | --- | --- |
| `ExpenseId` | INTEGER | Required first part of the original key. |
| `MemberId` | INTEGER | Required second part of the original key. |

This source contains only its composite key. Use Add for a new selection and Delete for a removed selection. Journal the set difference even if the implementation replaces the complete selection list. Capture each removal before cascading deletes. A removed person can later be added back with another Add.

### MemberJournal

| Source column | SQLite type | Delta rule |
| --- | --- | --- |
| `MemberId` | INTEGER | Required original key. |
| `EventId` | INTEGER, nullable | Owning event on Add. |
| `MemberNo` | INTEGER, nullable | Stable roster number on Add, including zero for the host. |
| `DisplayName` | TEXT, nullable | Original or revised name. |
| `Archived` | INTEGER, nullable | Initial 0 or new state on archival. |

Member removal is an Update setting `Archived` to 1. Preserve all earlier names and reconstruct historical participant codes from the recorded member numbers.

### MemberDuesJournal

| Source column | SQLite type | Delta rule |
| --- | --- | --- |
| `DueId` | INTEGER | Required original key. |
| `EventId` | INTEGER, nullable | Owning event on Add. |
| `MemberId` | INTEGER, nullable | Friend on Add. |
| `ExpenseId` | INTEGER, nullable | Source expense on Add, including an adjustment caused by deletion. |
| `Amount` | INTEGER, nullable | Signed whole-VND amount on Add. |
| `CreatedAt` | TEXT, nullable | Source due's issue time on Add. The journal records its own write time separately. |
| `SupersededAt` | TEXT, nullable | Set on the Update retiring an open due. |
| `PaymentEntryId` | INTEGER, nullable | Set on the Update linking an open due to its confirmation. |

A single confirmation produces an Update per settled line. Each shares the receipt's action UUID. A reversal preserves those Updates and uses its own action UUID for replacement lines and any supersessions. `PaymentEntries` already retains both financial actions as immutable rows.

### Ordering and indexes

**Proposed tie handling.** After acquiring the non-deferred SQLite write lock, read the highest `JournalId` in each journal once. Start at one above the greatest value, or 1 for empty journals. Increment for each journal insert within the transaction. The application supplies the integer primary keys explicitly. Independent per-table counters would overlap. All writers use this allocation rule, and committed journal rows are append-only.

Group rows by `ActionId`. Use `JournalId` order across tables to replay changes even when timestamps coincide or the clock moves backwards. Journal timestamps are the observed times of individual writes. A UUID identifies a group and has no chronological meaning. The event revision remains the concurrency check for bill edits. This proposal needs no action table or journal revision column.

Index each journal by `(ActionId, JournalId)` and by its source key followed by `JournalId`. For participant history use `(ExpenseId, MemberId, JournalId)`. To reconstruct a due, find its Add and replay the complete creation action, including all member and expense deltas. Look up effective payments and reversals through their `ActionId` at the same boundary. [Reconstruction example and rules](E04/solution.md#reconstruct-a-receipt)

## Reconciliation

For every member and expense, compare signed open dues with current shares less effective signed allocations after each financial change. Every original payment and refund links to at least one due. The signed sum of its linked lines equals the entry amount even after reversal.

## PaymentRequests

Each row records one issued Test VietQR for a friend. The request stores the amount, destination and transfer reference as they were when issued. [E07 design](E07/solution.md#request-identity-and-storage)

| Fields | Meaning |
| --- | --- |
| `RequestId`, `EventId`, `MemberId` | Internal request ID and composite foreign key to the event member. |
| `Version`, `Reference` | Unique version 1–1,295 per event and member. The 12-character reference is globally unique. Retained rows reserve previous versions. |
| `Amount` | Positive whole VND as INTEGER, up to 9,999,999,999,999. |
| `Environment`, `DestinationVersion`, `Bank`, `AccountNumber`, `Beneficiary` | Test mode, receiving destination version, TPBank and the issued recipient snapshot. Account numbers preserve leading zeros. |
| `IssuedAt`, `ClosedAt`, `CloseReason` | UTC issuance time and optional closure time and reason. A partial unique index permits one open row per member. Sharing and verification can temporarily hide an open row. |

[Delivery plan](EPICS.md)
