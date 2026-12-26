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

