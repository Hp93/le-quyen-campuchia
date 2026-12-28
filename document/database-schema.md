# Campuchia database schema

[Schema.sql](../src/Campuchia/Infrastructure/Persistence/Schema.sql) defines 19 application tables, including the four receiving tables, [issued QR requests](#paymentrequests) and four journals. See also [lifecycle and bank settlement](#lifecycle-and-bank-settlement).

## Database setup and conventions

- The default file is `src/Campuchia/App_Data/campuchia.db` when running locally. Set `DataDirectory` to place the file in another directory. Startup applies the embedded schema in a transaction and enables foreign keys on every connection. Existing production databases use versioned SQL upgrades. [Migration instructions](../scripts/migrations/README.md)
- All implemented tables use SQLite `STRICT` typing. Columns marked nullable below permit SQL `NULL`. UTC timestamps use ISO 8601 text with milliseconds except for the integer Unix seconds in receiving checks and probes. `EventDate` is a calendar date in `YYYY-MM-DD` format.
- All monetary columns are named `Amount` and represent whole VND. `Expenses.Amount` uses `REAL` with a whole-number check. `PaymentEntries.Amount` and signed `MemberDues.Amount` use `INTEGER`. The amounts are numeric and the database has no currency column.

[Database startup](../src/Campuchia/Infrastructure/Persistence/Database.cs) · [Repository rules](../AGENTS.md)

## Current relationships

The diagram shows the operational foreign keys. The four journals retain original key values independently of the live rows. [Journal tables](#journal-tables)

```mermaid
erDiagram
    Accounts ||--o{ HostSessions : authenticates
    Accounts ||--o{ Events : owns
    Accounts ||--o| ReceivingSettings : configures
    Accounts ||--o{ ReceivingProfiles : maintains
    Accounts |o--o{ ReceivingChecks : confirms
    ReceivingProfiles ||--o{ ReceivingChecks : verifies
    ReceivingProfiles ||--o{ WebhookProbes : tests
    Members ||--o{ PaymentRequests : requests
    Accounts |o--o{ PaymentEntries : records
    PaymentRequests |o--o| PaymentEntries : settles_through
    PaymentRequests ||--o| BankReceipts : records
    ReceivingProfiles ||--o{ ReconciliationRuns : scans
    ReconciliationRuns |o--o{ BankReceipts : finds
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

[Host sign-in and sessions](../src/Campuchia/Features/HostAccess/HostAccess.cs)

## HostSessions

Revocable server-side sessions for signed-in hosts. Sign-out deletes the session row. Sign-in removes expired rows.

| Column | SQLite type | Purpose |
| --- | --- | --- |
| `SessionKeyHash` | TEXT | Primary key containing the hash of the session key. |
| `AccountId` | INTEGER | Foreign key to the authenticated account. |
| `ExpiresAt` | TEXT | Expiry time. Session checks require it to be later than the current time. |

## Receiving settings

[Receiving verification](solution.md#receiving-verification) uses four tables. In each, `AccountId` is INTEGER and `Environment` is TEXT. Profile foreign keys use both columns. Keep account numbers as digit strings and credentials as protected binary values. Diagnostic writes never settle an event.

| Table | Columns and keys | Rules |
| --- | --- | --- |
| `ReceivingSettings` | `AccountId` INTEGER primary key referencing `Accounts`, `Environment` TEXT, `Revision` and `DestinationVersion` INTEGER, `UpdatedAt` TEXT. | One active `test` or `live` selection per owner. Revision is positive. Destination version starts at zero and advances on a change to recipient or environment. |
| `ReceivingProfiles` | Primary key `(AccountId, Environment)`, owner foreign key to `Accounts`. Nullable TEXT `Beneficiary`, `AccountNumber`, `BankAccountUuid` and nullable BLOB `ApiToken`, `WebhookSecret`. | One profile per owner and environment (`test` or `live`). New requests require the verified SePay account UUID. The app clears it on a destination change. Beneficiary and number must both be supplied or both absent. Account numbers have 6–20 digits. |
| `ReceivingChecks` | Primary key `(AccountId, Environment, Kind)`, profile foreign key, INTEGER `Revision`, TEXT `Kind`, `AttemptId` and `State`, nullable TEXT `Reason`, `Evidence`, `Target` and nullable INTEGER `ConfirmedBy` referencing `Accounts`. INTEGER `StartedAt`, `Deadline` and nullable `FinishedAt`. | One current check per kind (`recipient`, `api` or `webhook`). State is `pending`, `awaiting_confirmation`, `passed`, `failed` or `expired`. |
| `WebhookProbes` | TEXT `AttemptId` primary key and unique `Code`. Profile foreign key `(AccountId, Environment)`. INTEGER `Revision`, `Deadline`, nullable INTEGER `SePayId` and `ReceivedAt`. | Retain probe codes. UNIQUE `(Environment, SePayId)` prevents one delivery passing multiple checks. |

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
| `Revision` | INTEGER | Current version for checking stale writes. Minimum and default 1. Increases on edits, payments, reversals, completion and reopening. |
| `LastMemberNo` | INTEGER | Last allocated member number, from 0 to 46,655. Starts at 0 and grows as friends join. |
| `UpdatedAt` | TEXT | Server time of creation or the latest bill, payment or lifecycle change. |
| `CompletedAt` | TEXT, nullable | UTC time of manual or automatic completion. Null while running. Reopening clears it. |
| `ShareStatus` | TEXT | `draft`, `on`, or `off`. Defaults to `draft`. Only `on` allows public reads. Changing sharing leaves the bill revision and update time intact. |

The `EventsByAccountDate` index on `(AccountId, EventDate DESC)` supports listing an account's events by date. [Event store](../src/Campuchia/Features/Events/Events.cs)

## Members

The event's roster. The application creates the host as member number 0 and renders it as `000`. Other numbers are displayed as three-character base-36 codes. Archiving preserves identity for payment history.

| Column | SQLite type | Purpose |
| --- | --- | --- |
| `MemberId` | INTEGER | Auto-incrementing primary key. Stable through rename and archiving. |
| `EventId` | INTEGER | Foreign key to the member's event. |
| `MemberNo` | INTEGER | Event-local number from 0 to 46,655. Unique with `EventId`. |
| `DisplayName` | TEXT | Member name, with a database check of 1–48 characters after trimming. |
| `Archived` | INTEGER | `0` for active and `1` for archived. Defaults to `0`. The host cannot be archived. |

The unique `MembersByEventAndId` index on `(EventId, MemberId)` backs the composite foreign keys from `PaymentRequests`, `PaymentEntries` and `MemberDues`. The application checks active names for uniqueness within an event.

## Expenses

The expenses paid by the event host. Who shares each expense is stored in `ExpenseMembers`.

| Column | SQLite type | Purpose |
| --- | --- | --- |
| `ExpenseId` | INTEGER | Auto-incrementing primary key. |
| `EventId` | INTEGER | Foreign key to the event. The `ExpensesByEvent` index on `EventId` supports loading its expenses. |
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

Each row represents one signed obligation or adjustment for one friend. A friend can have many open rows. One confirmation links every open row for that friend, including negative adjustments. The receipt amount equals the signed sum of its linked lines. A reversal points to the original confirmation and owns no lines.

| Column | SQLite type | Purpose |
| --- | --- | --- |
| `DueId` | INTEGER | Positive auto-incrementing primary key. Never reuse an ID, even when a reversal restores the same amount. |
| `EventId` | INTEGER | Foreign key to the event. |
| `MemberId` | INTEGER | Composite foreign key with `EventId` to `Members`. The server excludes the host. |
| `ExpenseId` | INTEGER | Required positive ID of the expense that generated this due or adjustment. |
| `Amount` | INTEGER | Signed whole VND. Positive means the friend owes money. Negative means the host owes money. Magnitude must be between 1 and 9,007,199,254,740,991. |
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

The partial unique index `OpenDueByExpense` covers `(EventId, MemberId, ExpenseId)` for open lines. `DuesByPayment` indexes `(EventId, MemberId, PaymentEntryId)` and `DuesByReceipt` indexes `PaymentEntryId`. Use the existing composite parent keys on members and payments.

The app physically deletes expenses. Validate the source expense against the owned event, using the prior bill for a deletion. Keep the historical expense ID after deletion. The existing auto-incrementing expense key prevents ID reuse.

## PaymentEntries

Private history of manual payments, refunds and automatic SePay credits. The application appends a separate reversal if the owner corrects a mistaken entry.

| Column | SQLite type | Purpose |
| --- | --- | --- |
| `EntryId` | INTEGER | Positive auto-incrementing primary key. |
| `EventId` | INTEGER | Foreign key to the event whose balance changes. |
| `MemberId` | INTEGER | Member receiving payment credit. A composite foreign key with `EventId` enforces membership in the event. |
| `ActorAccountId` | INTEGER, nullable | Foreign key to `Accounts`. Required for manual actions and null for SePay. |
| `ActionId` | TEXT | Unique 36-character server-generated UUID shared with journal rows for this confirmation or reversal. Each new reversal has its own UUID. |
| `Amount` | INTEGER | Signed whole VND amount with a nonzero magnitude up to 9,007,199,254,740,991. Incoming payments are positive and refunds are negative. A reversal copies the signed original amount. |
| `Method` | TEXT | `cash`, `verified_bank` or `sepay`. Manual reversals copy the original method. The app rejects reversals of SePay credits. |
| `PaidAt` | TEXT | Host-supplied time for manual entries or bank booking time for SePay. A reversal copies the original transfer time. |
| `Reference` | TEXT, nullable | Allowed only for `verified_bank`. Optional bank reference of 1–60 characters, stored as text to preserve leading zeros. |
| `Reason` | TEXT | After trimming, 1–280 characters for original entries or 1–180 for reversals. |
| `RecordedAt` | TEXT | Server time when this action was recorded. For a reversal, this is when the reversal was recorded. |
| `ReversesEntryId` | INTEGER, nullable | Empty for original payments and refunds. For a reversal, links to an original entry in the same event and for the same member. Must be smaller than `EntryId`. Uniqueness permits one reversal per original. |
| `RequestId` | INTEGER, nullable | Unique. Composite foreign key with `EventId` and `MemberId` to `PaymentRequests`. Only positive original payments may link a request. Required for SePay, optional for manual payments. |

The `PaymentEntriesByEvent` index on `(EventId, EntryId DESC)` supports reading history newest first by entry ID. The unique key on `(EventId, MemberId, EntryId)` backs the composite foreign keys for reversals and due allocations. A manual payment links the open request if one exists. Reversing it preserves that link. Net repayments sum signed original entries with no linked reversal. At zero balance, the last effective entry by ID determines the paid or refunded status. [Payment writes and history](../src/Campuchia/Features/Events/Payments/Events.Payments.cs) · [Settlement calculation](../src/Campuchia/Features/Events/Sharing/FriendView.cs)

### Retry identity

An exact payment or refund retry matches the complete set linked to one entry and its normalized details, including direction. A reversal retry matches the original entry and reversal reason. The event revision guards bill edits. The server assigns `ActionId` to connect entries with their journal rows. [Refund write rules](solution.md#ledger-and-history)

## Journal tables

Each of the four journals mirrors its source table's identifiers and fields. Store the common columns below plus the source columns in the next four sections. Each journal has its own primary key constraint on `JournalId`. The original key values are required and may repeat across journal rows. **Journal tables have no foreign key constraints.** Their history survives deletion of source records.

| Common column | SQLite type | Purpose |
| --- | --- | --- |
| `JournalId` | INTEGER | Positive primary key. The writer assigns values in order across all four journals. |
| `ActionId` | TEXT | Required 36-character random UUID, generated once per business operation. Reuse across all journal tables and rows touched by the same operation. |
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

**Tie handling.** After acquiring the non-deferred SQLite write lock, read the highest `JournalId` in each journal once. Start at one above the greatest value, or 1 for empty journals. Increment for each journal insert within the transaction. The application supplies the integer primary keys explicitly. Independent per-table counters would overlap. All writers use this allocation rule, and committed journal rows are append-only.

Group rows by `ActionId`. Use `JournalId` order across tables to replay changes even when timestamps coincide or the clock moves backwards. Journal timestamps are the observed times of individual writes. A UUID identifies a group and has no chronological meaning. The event revision remains the concurrency check for bill edits.

Each journal has two indexes. The `ByAction` index covers `(ActionId, JournalId)` and `BySource` covers its source key followed by `JournalId`. For participant history use `(ExpenseId, MemberId, JournalId)`. To reconstruct a due, find its Add and replay the complete creation action, including all member and expense deltas. Look up effective payments and reversals through their `ActionId` at the same boundary. [Ledger and history](solution.md#ledger-and-history)

## Reconciliation

For every member and expense, compare signed open dues with current shares less effective signed allocations after each financial change. Every original payment and refund links to at least one due. The signed sum of its linked lines equals the entry amount even after reversal.

## PaymentRequests

Each row records one [payment request](solution.md#request-identity) for both direct transfers and VietQR. Publishing saves eligible requests. A shared bill read saves any missing replacements before returning their CPC references. Opening the QR reuses the same request.

| Column | SQLite type | Purpose |
| --- | --- | --- |
| `RequestId` | INTEGER | Primary key. The unique key `(EventId, MemberId, RequestId)` backs the foreign key from `PaymentEntries`. Retain all issued rows. |
| `EventId`, `MemberId` | INTEGER | Required composite foreign key to `Members(EventId, MemberId)`. The application excludes the host. |
| `Version` | INTEGER | 1–1,295, encoded as two base-36 digits from `01` to `ZZ`. UNIQUE `(EventId, MemberId, Version)`. |
| `Reference` | TEXT | Globally unique 12-character uppercase ASCII alphanumeric message beginning with `CPC`, with nonzero member and version segments. The application composes the event, member and version, for example `CPCTAP100101`. |
| `Amount` | INTEGER | Exact outstanding whole VND from 1 to 9,999,999,999,999. |
| `Environment`, `DestinationVersion` | TEXT, INTEGER | `test` or `live` and a positive version of the verified destination at issuance. |
| `Bank`, `AccountNumber`, `Beneficiary` | TEXT | Immutable snapshot of `TPBank`, 6–20 digits preserving leading zeros and a name of 1–60 characters. |
| `BankAccountUuid` | TEXT | Verified SePay account identifier at issuance. |
| `IssuedAt` | TEXT | UTC issuance timestamp. |
| `ClosedAt`, `CloseReason` | TEXT, nullable pair | Both null while open. Close once with a UTC time and `paid`, `balance_changed`, `member_removed`, `destination_changed` or `review`. The schema also accepts the historical `event_done` reason. |

The unique partial index `OpenPaymentRequest` covers `(EventId, MemberId) WHERE ClosedAt IS NULL`. Allocate the next version under the writer lock using the greatest stored version. Never wrap or reuse a reference. Changing the debt, removing a member or changing the destination retires affected requests within the corresponding write. Sharing off or temporary verification loss only hides eligible requests. No image bytes or credentials are stored here. [QR lifecycle](../src/Campuchia/Features/Events/Payments/Events.PaymentQr.cs)

## Lifecycle and bank settlement

### Event lifecycle and request identity

The host can complete an event with outstanding dues. The last incoming payment sets `CompletedAt` in the same transaction when no dues, refunds or payment reviews remain. Setting `CompletedAt` pauses settlement, QR offers and bank reconciliation for the event. Reopening clears `CompletedAt`. The same open reference becomes usable again if the request still matches the member's outstanding amount and the receiving account. Balance or receiving account changes retire affected requests under the normal rules, including receiving account changes made while the event is completed. Reopening preserves existing closure reasons. Migration 0001 restores eligible latest requests retired by the current completion so they can resume on reopen. Other historical `event_done` rows keep their closure reason. [Event lifecycle](../src/Campuchia/Features/Events/Events.Lifecycle.cs) · [QR lifecycle](../src/Campuchia/Features/Events/Payments/Events.PaymentQr.cs)

Bank matching applies the usual amount, destination and booking-time checks to transfers observed after reopening, including a transfer booked during the pause and delivered again. Reconciliation can recover transfers within its regular scan window. [Bank matching](../src/Campuchia/Features/Events/Payments/Events.BankPayments.cs) · [Reconciliation](../src/Campuchia/Features/Receiving/SePay/Reconciliation.cs)

### BankReceipts

One private source record for an automatic settlement or the first actionable exception on an issued request. Do not import the bank feed. No receipt for an ignored observation, including overpayment, already settled dues or a completed event.

| Column | SQLite type | Purpose |
| --- | --- | --- |
| `ReceiptId` | INTEGER | Primary key. |
| `RequestId` | INTEGER | Required unique foreign key to `PaymentRequests`. The request identifies the event, member, owner and immutable destination. |
| `Environment` | TEXT | `test` or `live`, matching the issued request. |
| `WebhookTransactionId` | INTEGER, nullable | Positive transaction ID from a signed webhook. Unique with `Environment`. |
| `ApiTransactionId` | TEXT, nullable | 36-character transaction UUID from the transaction API. Unique with `Environment`. Exactly one of the two provider IDs is populated. Keep the first accepted source. |
| `Amount` | INTEGER | Positive whole VND actually reported. A credit requires the exact positive sum of open dues. |
| `PaidAt`, `ReceivedAt` | TEXT | UTC bank booking time and server observation time. |
| `ReferenceCode` | TEXT, nullable | Private bank reference. Never a uniqueness key. |
| `Decision` | TEXT | `credited`, `underpaid` or `retired`. The latter two suspend collection without changing dues. |
| `RunId` | INTEGER, nullable | Foreign key to `ReconciliationRuns` for API observations only. |

For `credited`, require one `sepay` entry with the same request and amount at commit. Verify all and only the current open dues for that member were linked. For an exception, the receipt alone allocates nothing. Read outstanding holds through the original request. Retain the original decision across edits and reopening. Uniqueness of the two source IDs protects retries within each source. Conditional request closure, unique `PaymentEntries.RequestId` and conditional due allocation protect against the other source reporting the same transfer under a different ID. Never require ID translation or a second receipt.

### ReconciliationRuns

Persist one row per attempted check for a configured owner and the selected receiving profile, including failed, interrupted, empty and skipped runs. This table also supplies the checkpoint. No separate mutable cursor is needed.

| Column | SQLite type | Purpose |
| --- | --- | --- |
| `RunId` | INTEGER | Primary key. |
| `AccountId`, `Environment` | INTEGER, TEXT | Composite foreign key to `ReceivingProfiles`. Environment must be `test` or `live`. |
| `BankAccountUuid` | TEXT, nullable | Snapshot of the account being scanned. Required for a scan. May be absent for an unconfigured skip. |
| `Trigger` | TEXT | `startup`, `scheduled`, `retry` or `verified`. |
| `StartedAt`, `CompletedAt` | TEXT, second nullable | UTC start and terminal time. Only `running` has no completion time. |
| `PeriodFrom`, `PeriodTo` | TEXT, nullable pair | Actual inclusive UTC query interval. Null for no query. For a scan, require `PeriodFrom ≤ PeriodTo` and duration at most `LookbackHours`. |
| `LookbackHours` | INTEGER | Positive configured hard limit captured for this run. The application supplies 48 when unconfigured. SQL requires an explicit value. |
| `Truncated` | INTEGER | 0 or 1, default 0. Set when the requested history extends beyond the limit. No later automatic backfill. |
| `Status` | TEXT | `running`, `succeeded`, `failed`, `interrupted` or `skipped`. |
| `TransactionsRetrieved`, `PaymentsConfirmed`, `ReviewsCreated`, `TransactionsIgnored` | INTEGER | Nonnegative counters defaulting to zero. Count processed API observations, including repeated rows. A check requires the first count to equal the sum of the other three in every state. |
| `FailureReason` | TEXT, nullable | Safe reason code for failure, interruption or skip. No payloads or account details. |

The `ReconciliationCheckpoint` index on `(AccountId, Environment, BankAccountUuid, Status, PeriodTo DESC)` supports finding the latest successful end time. The unique partial index `RunningReconciliation` enforces one running scan per profile on `(AccountId, Environment) WHERE Status='running'`. The single application instance marks unfinished runs interrupted on restart. Retain completed runs. Derive the start of any skipped history from the prior successful end or earliest relevant issuance, and the actual `PeriodFrom`. Update counters with each processed outcome in the same transaction, then mark success only after every page has committed. A capped success covers only its recorded interval. Skips and failures never move the checkpoint.

[Automatic recovery rules](solution.md#reconciliation)

### Retention

Reconciliation records scheduled attempts, including skips, plus startup, verification and retry attempts. If growth warrants pruning, retain active runs, the latest successful checkpoint per owner, environment and bank account UUID, and all runs referenced by `BankReceipts.RunId`.

`WebhookProbes` grow with webhook verification attempts and have no automatic pruning. Before expiring probes, preserve rows needed by active checks and the successful transaction IDs used for webhook deduplication. Sign-in deletes expired `HostSessions`, and sign-out deletes the current session. Keep event journals and payment records together if event-level archival is introduced.
