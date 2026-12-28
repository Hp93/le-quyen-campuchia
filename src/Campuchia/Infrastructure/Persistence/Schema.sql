CREATE TABLE IF NOT EXISTS Accounts (
    AccountId INTEGER PRIMARY KEY AUTOINCREMENT,
    Provider TEXT NOT NULL CHECK (length(Provider) > 0),
    ProviderUserId TEXT NOT NULL CHECK (length(ProviderUserId) > 0),
    Email TEXT,
    Name TEXT,
    DisplayName TEXT,
    CreatedAt TEXT NOT NULL,
    UNIQUE (Provider, ProviderUserId)
) STRICT;

CREATE TABLE IF NOT EXISTS HostSessions (
    SessionKeyHash TEXT PRIMARY KEY,
    AccountId INTEGER NOT NULL REFERENCES Accounts(AccountId),
    ExpiresAt TEXT NOT NULL
) STRICT;

CREATE TABLE IF NOT EXISTS ReceivingSettings (
    AccountId INTEGER PRIMARY KEY REFERENCES Accounts(AccountId),
    Environment TEXT NOT NULL CHECK (Environment IN ('test','live')),
    Revision INTEGER NOT NULL CHECK (Revision > 0),
    DestinationVersion INTEGER NOT NULL CHECK (DestinationVersion >= 0),
    UpdatedAt TEXT NOT NULL
) STRICT;

CREATE TABLE IF NOT EXISTS ReceivingProfiles (
    AccountId INTEGER NOT NULL REFERENCES Accounts(AccountId),
    Environment TEXT NOT NULL CHECK (Environment IN ('test','live')),
    Beneficiary TEXT,
    AccountNumber TEXT CHECK (length(AccountNumber) BETWEEN 6 AND 20 AND AccountNumber NOT GLOB '*[^0-9]*'),
    ApiToken BLOB,
    WebhookSecret BLOB,
    BankAccountUuid TEXT,
    CHECK ((Beneficiary IS NULL) = (AccountNumber IS NULL)),
    PRIMARY KEY (AccountId, Environment)
) STRICT;

CREATE TABLE IF NOT EXISTS ReceivingChecks (
    AccountId INTEGER NOT NULL,
    Environment TEXT NOT NULL,
    Kind TEXT NOT NULL CHECK (Kind IN ('recipient','api','webhook')),
    Revision INTEGER NOT NULL,
    AttemptId TEXT NOT NULL,
    State TEXT NOT NULL CHECK (State IN ('pending','awaiting_confirmation','passed','failed','expired')),
    Reason TEXT,
    Evidence TEXT,
    ConfirmedBy INTEGER REFERENCES Accounts(AccountId),
    Target TEXT,
    StartedAt INTEGER NOT NULL,
    Deadline INTEGER NOT NULL,
    FinishedAt INTEGER,
    PRIMARY KEY (AccountId, Environment, Kind),
    FOREIGN KEY (AccountId, Environment) REFERENCES ReceivingProfiles(AccountId, Environment)
) STRICT;

CREATE TABLE IF NOT EXISTS WebhookProbes (
    AttemptId TEXT PRIMARY KEY,
    Code TEXT NOT NULL UNIQUE,
    AccountId INTEGER NOT NULL,
    Environment TEXT NOT NULL,
    Revision INTEGER NOT NULL,
    Deadline INTEGER NOT NULL,
    SePayId INTEGER,
    ReceivedAt INTEGER,
    UNIQUE (Environment, SePayId),
    FOREIGN KEY (AccountId, Environment) REFERENCES ReceivingProfiles(AccountId, Environment)
) STRICT;

CREATE TABLE IF NOT EXISTS Events (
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
    CompletedAt TEXT,
    CollectionCycle INTEGER NOT NULL DEFAULT 1 CHECK (CollectionCycle > 0),
    ShareStatus TEXT NOT NULL DEFAULT 'draft' CHECK (ShareStatus IN ('draft', 'on', 'off')),
    UNIQUE (AccountId, CreateKey)
) STRICT;

CREATE INDEX IF NOT EXISTS EventsByAccountDate ON Events(AccountId, EventDate DESC);

CREATE TABLE IF NOT EXISTS Members (
    MemberId INTEGER PRIMARY KEY AUTOINCREMENT,
    EventId INTEGER NOT NULL REFERENCES Events(EventId),
    MemberNo INTEGER NOT NULL CHECK (MemberNo BETWEEN 0 AND 46655),
    DisplayName TEXT NOT NULL CHECK (length(trim(DisplayName)) BETWEEN 1 AND 48),
    Archived INTEGER NOT NULL DEFAULT 0 CHECK (Archived IN (0, 1)),
    UNIQUE (EventId, MemberNo),
    CHECK (MemberNo <> 0 OR Archived = 0)
) STRICT;

CREATE TABLE IF NOT EXISTS Expenses (
    ExpenseId INTEGER PRIMARY KEY AUTOINCREMENT,
    EventId INTEGER NOT NULL REFERENCES Events(EventId),
    Label TEXT NOT NULL CHECK (length(trim(Label)) BETWEEN 1 AND 60),
    Amount REAL NOT NULL CHECK (Amount BETWEEN 1 AND 999999999999 AND Amount = CAST(Amount AS INTEGER))
) STRICT;

CREATE INDEX IF NOT EXISTS ExpensesByEvent ON Expenses(EventId);

CREATE TABLE IF NOT EXISTS ExpenseMembers (
    ExpenseId INTEGER NOT NULL REFERENCES Expenses(ExpenseId) ON DELETE CASCADE,
    MemberId INTEGER NOT NULL REFERENCES Members(MemberId),
    PRIMARY KEY (ExpenseId, MemberId)
) STRICT;

CREATE UNIQUE INDEX IF NOT EXISTS MembersByEventAndId ON Members(EventId, MemberId);

CREATE TABLE IF NOT EXISTS PaymentRequests (
    RequestId INTEGER PRIMARY KEY,
    EventId INTEGER NOT NULL,
    MemberId INTEGER NOT NULL,
    Version INTEGER NOT NULL CHECK (Version BETWEEN 1 AND 1295),
    Reference TEXT NOT NULL UNIQUE CHECK (length(Reference) = 12 AND Reference NOT GLOB '*[^A-Z0-9]*'
        AND substr(Reference,1,3) = 'CPC' AND substr(Reference,8,3) <> '000' AND substr(Reference,11,2) <> '00'),
    Amount INTEGER NOT NULL CHECK (Amount BETWEEN 1 AND 9999999999999),
    Environment TEXT NOT NULL CHECK (Environment IN ('test','live')),
    DestinationVersion INTEGER NOT NULL CHECK (DestinationVersion > 0),
    Bank TEXT NOT NULL CHECK (Bank = 'TPBank'),
    AccountNumber TEXT NOT NULL CHECK (length(AccountNumber) BETWEEN 6 AND 20 AND AccountNumber NOT GLOB '*[^0-9]*'),
    BankAccountUuid TEXT NOT NULL,
    CollectionCycle INTEGER NOT NULL CHECK (CollectionCycle > 0),
    Beneficiary TEXT NOT NULL CHECK (length(Beneficiary) BETWEEN 1 AND 60),
    IssuedAt TEXT NOT NULL,
    ClosedAt TEXT,
    CloseReason TEXT CHECK (CloseReason IN ('paid','balance_changed','member_removed','destination_changed','review','event_done')),
    CHECK ((ClosedAt IS NULL) = (CloseReason IS NULL)),
    UNIQUE (EventId, MemberId, Version),
    UNIQUE (EventId, MemberId, RequestId),
    FOREIGN KEY (EventId, MemberId) REFERENCES Members(EventId, MemberId)
) STRICT;

CREATE UNIQUE INDEX IF NOT EXISTS OpenPaymentRequest ON PaymentRequests(EventId, MemberId) WHERE ClosedAt IS NULL;

CREATE TABLE IF NOT EXISTS PaymentEntries (
    EntryId INTEGER PRIMARY KEY AUTOINCREMENT CHECK (EntryId > 0),
    EventId INTEGER NOT NULL REFERENCES Events(EventId),
    MemberId INTEGER NOT NULL,
    ActorAccountId INTEGER REFERENCES Accounts(AccountId),
    ActionId TEXT NOT NULL UNIQUE CHECK (length(ActionId) = 36),
    Amount INTEGER NOT NULL CHECK (Amount <> 0 AND Amount BETWEEN -9007199254740991 AND 9007199254740991),
    Method TEXT NOT NULL CHECK (Method IN ('cash', 'verified_bank', 'sepay')),
    PaidAt TEXT NOT NULL,
    Reference TEXT CHECK (Reference IS NULL OR (Method = 'verified_bank' AND length(Reference) BETWEEN 1 AND 60)),
    Reason TEXT NOT NULL CHECK (
        length(trim(Reason)) BETWEEN 1 AND CASE WHEN ReversesEntryId IS NULL THEN 280 ELSE 180 END
    ),
    RecordedAt TEXT NOT NULL,
    ReversesEntryId INTEGER UNIQUE CHECK (ReversesEntryId < EntryId),
    RequestId INTEGER UNIQUE,
    CHECK ((Method = 'sepay' AND ActorAccountId IS NULL AND Amount > 0 AND RequestId IS NOT NULL
        AND Reference IS NULL AND ReversesEntryId IS NULL) OR (Method <> 'sepay' AND ActorAccountId IS NOT NULL)),
    CHECK (RequestId IS NULL OR (Amount > 0 AND ReversesEntryId IS NULL)),
    FOREIGN KEY (EventId, MemberId, RequestId) REFERENCES PaymentRequests(EventId, MemberId, RequestId),
    UNIQUE (EventId, MemberId, EntryId),
    FOREIGN KEY (EventId, MemberId) REFERENCES Members(EventId, MemberId),
    FOREIGN KEY (EventId, MemberId, ReversesEntryId) REFERENCES PaymentEntries(EventId, MemberId, EntryId)
) STRICT;

CREATE INDEX IF NOT EXISTS PaymentEntriesByEvent ON PaymentEntries(EventId, EntryId DESC);


CREATE TABLE IF NOT EXISTS MemberDues (
    DueId INTEGER PRIMARY KEY AUTOINCREMENT CHECK (DueId > 0),
    EventId INTEGER NOT NULL REFERENCES Events(EventId),
    MemberId INTEGER NOT NULL,
    ExpenseId INTEGER NOT NULL CHECK (ExpenseId > 0),
    Amount INTEGER NOT NULL CHECK (Amount <> 0 AND Amount BETWEEN -9007199254740991 AND 9007199254740991),
    CreatedAt TEXT NOT NULL,
    SupersededAt TEXT,
    PaymentEntryId INTEGER,
    CHECK (SupersededAt IS NULL OR PaymentEntryId IS NULL),
    FOREIGN KEY (EventId, MemberId) REFERENCES Members(EventId, MemberId),
    FOREIGN KEY (EventId, MemberId, PaymentEntryId) REFERENCES PaymentEntries(EventId, MemberId, EntryId)
) STRICT;

CREATE UNIQUE INDEX IF NOT EXISTS OpenDueByExpense ON MemberDues(EventId, MemberId, ExpenseId)
WHERE SupersededAt IS NULL AND PaymentEntryId IS NULL;

CREATE INDEX IF NOT EXISTS DuesByPayment ON MemberDues(EventId, MemberId, PaymentEntryId);
CREATE INDEX IF NOT EXISTS DuesByReceipt ON MemberDues(PaymentEntryId);

CREATE TABLE IF NOT EXISTS ExpenseJournal (
    JournalId INTEGER PRIMARY KEY CHECK (JournalId > 0),
    ActionId TEXT NOT NULL CHECK (length(ActionId) = 36),
    JournalDateTime TEXT NOT NULL,
    JournalActionType TEXT NOT NULL CHECK (JournalActionType IN ('Add', 'Update', 'Delete')),
    ExpenseId INTEGER NOT NULL,
    EventId INTEGER,
    Label TEXT,
    Amount REAL
) STRICT;

CREATE INDEX IF NOT EXISTS ExpenseJournalByAction ON ExpenseJournal(ActionId, JournalId);
CREATE INDEX IF NOT EXISTS ExpenseJournalBySource ON ExpenseJournal(ExpenseId, JournalId);

CREATE TABLE IF NOT EXISTS ExpenseMemberJournal (
    JournalId INTEGER PRIMARY KEY CHECK (JournalId > 0),
    ActionId TEXT NOT NULL CHECK (length(ActionId) = 36),
    JournalDateTime TEXT NOT NULL,
    JournalActionType TEXT NOT NULL CHECK (JournalActionType IN ('Add', 'Update', 'Delete')),
    ExpenseId INTEGER NOT NULL,
    MemberId INTEGER NOT NULL
) STRICT;

CREATE INDEX IF NOT EXISTS ExpenseMemberJournalByAction ON ExpenseMemberJournal(ActionId, JournalId);
CREATE INDEX IF NOT EXISTS ExpenseMemberJournalBySource ON ExpenseMemberJournal(ExpenseId, MemberId, JournalId);

CREATE TABLE IF NOT EXISTS MemberJournal (
    JournalId INTEGER PRIMARY KEY CHECK (JournalId > 0),
    ActionId TEXT NOT NULL CHECK (length(ActionId) = 36),
    JournalDateTime TEXT NOT NULL,
    JournalActionType TEXT NOT NULL CHECK (JournalActionType IN ('Add', 'Update', 'Delete')),
    MemberId INTEGER NOT NULL,
    EventId INTEGER,
    MemberNo INTEGER,
    DisplayName TEXT,
    Archived INTEGER
) STRICT;

CREATE INDEX IF NOT EXISTS MemberJournalByAction ON MemberJournal(ActionId, JournalId);
CREATE INDEX IF NOT EXISTS MemberJournalBySource ON MemberJournal(MemberId, JournalId);

CREATE TABLE IF NOT EXISTS MemberDuesJournal (
    JournalId INTEGER PRIMARY KEY CHECK (JournalId > 0),
    ActionId TEXT NOT NULL CHECK (length(ActionId) = 36),
    JournalDateTime TEXT NOT NULL,
    JournalActionType TEXT NOT NULL CHECK (JournalActionType IN ('Add', 'Update', 'Delete')),
    DueId INTEGER NOT NULL,
    EventId INTEGER,
    MemberId INTEGER,
    ExpenseId INTEGER,
    Amount INTEGER,
    CreatedAt TEXT,
    SupersededAt TEXT,
    PaymentEntryId INTEGER
) STRICT;

CREATE INDEX IF NOT EXISTS MemberDuesJournalByAction ON MemberDuesJournal(ActionId, JournalId);
CREATE INDEX IF NOT EXISTS MemberDuesJournalBySource ON MemberDuesJournal(DueId, JournalId);

CREATE TABLE IF NOT EXISTS ReconciliationRuns (
    RunId INTEGER PRIMARY KEY,
    AccountId INTEGER NOT NULL,
    Environment TEXT NOT NULL CHECK (Environment IN ('test','live')),
    BankAccountUuid TEXT,
    Trigger TEXT NOT NULL CHECK (Trigger IN ('startup','scheduled','retry','verified')),
    StartedAt TEXT NOT NULL,
    CompletedAt TEXT,
    PeriodFrom TEXT,
    PeriodTo TEXT,
    LookbackHours INTEGER NOT NULL CHECK (LookbackHours > 0),
    Truncated INTEGER NOT NULL DEFAULT 0 CHECK (Truncated IN (0,1)),
    Status TEXT NOT NULL CHECK (Status IN ('running','succeeded','failed','interrupted','skipped')),
    TransactionsRetrieved INTEGER NOT NULL DEFAULT 0 CHECK (TransactionsRetrieved >= 0),
    PaymentsConfirmed INTEGER NOT NULL DEFAULT 0 CHECK (PaymentsConfirmed >= 0),
    ReviewsCreated INTEGER NOT NULL DEFAULT 0 CHECK (ReviewsCreated >= 0),
    TransactionsIgnored INTEGER NOT NULL DEFAULT 0 CHECK (TransactionsIgnored >= 0),
    FailureReason TEXT,
    CHECK ((Status = 'running') = (CompletedAt IS NULL)),
    CHECK ((PeriodFrom IS NULL AND PeriodTo IS NULL) OR
        (PeriodFrom IS NOT NULL AND PeriodTo IS NOT NULL AND BankAccountUuid IS NOT NULL
        AND unixepoch(PeriodTo) - unixepoch(PeriodFrom) BETWEEN 0 AND LookbackHours * 3600)),
    CHECK (TransactionsRetrieved = PaymentsConfirmed + ReviewsCreated + TransactionsIgnored),
    FOREIGN KEY (AccountId, Environment) REFERENCES ReceivingProfiles(AccountId, Environment)
) STRICT;

CREATE INDEX IF NOT EXISTS ReconciliationCheckpoint
ON ReconciliationRuns(AccountId, Environment, BankAccountUuid, Status, PeriodTo DESC);

CREATE UNIQUE INDEX IF NOT EXISTS RunningReconciliation
ON ReconciliationRuns(AccountId, Environment) WHERE Status = 'running';

CREATE TABLE IF NOT EXISTS BankReceipts (
    ReceiptId INTEGER PRIMARY KEY,
    RequestId INTEGER NOT NULL UNIQUE REFERENCES PaymentRequests(RequestId),
    Environment TEXT NOT NULL CHECK (Environment IN ('test','live')),
    WebhookTransactionId INTEGER CHECK (WebhookTransactionId > 0),
    ApiTransactionId TEXT CHECK (length(ApiTransactionId) = 36),
    Amount INTEGER NOT NULL CHECK (Amount > 0),
    PaidAt TEXT NOT NULL,
    ReceivedAt TEXT NOT NULL,
    ReferenceCode TEXT,
    Decision TEXT NOT NULL CHECK (Decision IN ('credited','underpaid','retired')),
    RunId INTEGER REFERENCES ReconciliationRuns(RunId),
    CHECK ((WebhookTransactionId IS NULL) <> (ApiTransactionId IS NULL)),
    CHECK ((ApiTransactionId IS NULL) = (RunId IS NULL)),
    UNIQUE (Environment, WebhookTransactionId),
    UNIQUE (Environment, ApiTransactionId)
) STRICT;
