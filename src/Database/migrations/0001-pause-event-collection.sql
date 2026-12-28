-- Upgrade the pre-pause schema from user_version 0 to 1.
-- Run with the app stopped, using a fresh SQLite connection that stops on error.
PRAGMA foreign_keys = ON;
BEGIN IMMEDIATE;

CREATE TEMP TABLE MigrationCheck (Passed INTEGER NOT NULL CHECK (Passed = 1));
INSERT INTO MigrationCheck
SELECT user_version = 0 FROM pragma_user_version;

-- Restore only the latest request retired by the current completion.
-- Leave the event completed so collection stays paused until the host reopens it.
UPDATE PaymentRequests AS q
SET ClosedAt = NULL, CloseReason = NULL
WHERE q.CloseReason = 'event_done'
  AND EXISTS (
      SELECT 1
      FROM Events e
      JOIN Members m ON m.EventId = e.EventId AND m.MemberId = q.MemberId
      JOIN ReceivingSettings s ON s.AccountId = e.AccountId
      JOIN ReceivingProfiles p ON p.AccountId = s.AccountId AND p.Environment = s.Environment
      WHERE e.EventId = q.EventId AND e.CompletedAt = q.ClosedAt
        AND e.CollectionCycle = q.CollectionCycle
        AND m.Archived = 0 AND m.MemberNo <> 0
        AND s.Environment = q.Environment AND s.DestinationVersion = q.DestinationVersion
        AND p.AccountNumber = q.AccountNumber AND p.BankAccountUuid = q.BankAccountUuid
        AND p.Beneficiary = q.Beneficiary
  )
  AND NOT EXISTS (
      SELECT 1 FROM PaymentRequests other
      WHERE other.EventId = q.EventId AND other.MemberId = q.MemberId
        AND (other.Version > q.Version OR other.ClosedAt IS NULL)
  )
  AND q.Amount = (
      SELECT SUM(d.Amount) FROM MemberDues d
      WHERE d.EventId = q.EventId AND d.MemberId = q.MemberId
        AND d.SupersededAt IS NULL AND d.PaymentEntryId IS NULL
  )
  AND NOT EXISTS (SELECT 1 FROM PaymentEntries pe WHERE pe.RequestId = q.RequestId)
  AND NOT EXISTS (
      SELECT 1 FROM BankReceipts b JOIN PaymentRequests r USING (RequestId)
      WHERE r.EventId = q.EventId AND r.MemberId = q.MemberId
        AND (b.RequestId = q.RequestId OR b.Decision IN ('underpaid','retired'))
  );

ALTER TABLE PaymentRequests DROP COLUMN CollectionCycle;
ALTER TABLE Events DROP COLUMN CollectionCycle;

INSERT INTO MigrationCheck
SELECT NOT EXISTS (SELECT 1 FROM pragma_foreign_key_check);
DROP TABLE MigrationCheck;

PRAGMA user_version = 1;
COMMIT;
