using Microsoft.Data.Sqlite;

namespace Campuchia;

public sealed partial class Events
{
    private sealed record HistoricalMember(string Id, string Code, string Name);

    private sealed record HistoricalExpense(string Label, long Amount, HistoricalMember[] Participants,
        long Each, long HostRemainder, long Share);


    #region Owner breakdown and reconciliation

    private static OwnerDue[] OpenDueSummaries(SqliteTransaction tx, long eventId) =>
        tx.Query("""
            SELECT d.DueId, d.MemberId, m.MemberNo, d.Amount,
                   coalesce(e.Label, (SELECT j.Label FROM ExpenseJournal j WHERE j.ExpenseId = d.ExpenseId
                       AND j.Label IS NOT NULL ORDER BY j.JournalId DESC LIMIT 1))
            FROM MemberDues d JOIN Members m ON m.MemberId = d.MemberId
            LEFT JOIN Expenses e ON e.ExpenseId = d.ExpenseId
            WHERE d.EventId = @p0 AND d.PaymentEntryId IS NULL AND d.SupersededAt IS NULL
            ORDER BY d.DueId
            """, row => new OwnerDue(row.GetInt64(0).ToString(), row.GetInt64(1).ToString(), ShortCode(row.GetInt32(2), 3),
                row.GetInt64(3), row.IsDBNull(4) ? "Khoản chi đã xóa" : row.GetString(4)), eventId).ToArray();

    private static void VerifyDues(SqliteTransaction tx, Draft draft)
    {
        var shares = draft.Result.Members.Where(member => member.Id != draft.Bill.HostId)
            .ToDictionary(member => long.Parse(member.Id), member => member.CostVnd);

        var receipts = tx.Query("""
            SELECT MemberId, SUM(Amount) FROM PaymentEntries p
            WHERE EventId = @p0 AND ReversesEntryId IS NULL
            AND NOT EXISTS (SELECT 1 FROM PaymentEntries r WHERE r.ReversesEntryId = p.EntryId)
            GROUP BY MemberId
            """, row => (Id: row.GetInt64(0), Amount: row.GetInt64(1)), draft.Id)
            .ToDictionary(row => row.Id, row => row.Amount);

        var openLines = ReadDues(tx, draft.Id, "PaymentEntryId IS NULL AND SupersededAt IS NULL");

        var open = openLines.GroupBy(row => row.MemberId).ToDictionary(group => group.Key, group => group.Sum(row => row.Amount));

        if (shares.Keys.Union(receipts.Keys).Union(open.Keys).Any(member =>
            shares.GetValueOrDefault(member) - receipts.GetValueOrDefault(member) != open.GetValueOrDefault(member)))
            throw new InvalidOperationException("The current bill and outstanding dues do not reconcile.");

        var allocations = tx.Query("""
            SELECT d.MemberId, d.ExpenseId, SUM(d.Amount)
            FROM MemberDues d JOIN PaymentEntries p ON p.EntryId = d.PaymentEntryId
            WHERE d.EventId = @p0 AND p.ReversesEntryId IS NULL
                AND NOT EXISTS (SELECT 1 FROM PaymentEntries r WHERE r.ReversesEntryId = p.EntryId)
            GROUP BY d.MemberId, d.ExpenseId
            """, row => (Key: (row.GetInt64(0), row.GetInt64(1)), Amount: row.GetInt64(2)), draft.Id)
            .ToDictionary(row => row.Key, row => row.Amount);

        var current = ExpenseShares(draft).ToDictionary(row => row.Key, row => row.Value);

        var residuals = openLines.ToDictionary(row => (row.MemberId, row.ExpenseId), row => row.Amount);

        if (current.Keys.Union(allocations.Keys).Union(residuals.Keys).Any(key =>
            checked(current.GetValueOrDefault(key) - allocations.GetValueOrDefault(key)) != residuals.GetValueOrDefault(key)))
            throw new InvalidOperationException("Expense shares and signed due allocations do not reconcile.");
    }

    private static object[] ReceiptBreakdown(SqliteTransaction tx, long eventId, long receiptId) =>
        ReadDues(tx, eventId, "PaymentEntryId = @p1", receiptId)
            .Select(line => DescribeDue(tx, line)).ToArray();

    private static object DescribeDue(SqliteTransaction tx, DueLine line)
    {
        var action = tx.Query("""
            SELECT ActionId FROM MemberDuesJournal WHERE DueId = @p0 AND JournalActionType = 'Add'
            """, row => row.GetString(0), line.Id).SingleOrDefault();

        if (action is null)
            return new { dueId = line.Id.ToString(), line.Amount, complete = false };

        var bounds = tx.Query("""
            SELECT min(JournalId), max(JournalId) FROM (
                SELECT JournalId FROM ExpenseJournal WHERE ActionId = @p0
                UNION ALL SELECT JournalId FROM ExpenseMemberJournal WHERE ActionId = @p0
                UNION ALL SELECT JournalId FROM MemberJournal WHERE ActionId = @p0
                UNION ALL SELECT JournalId FROM MemberDuesJournal WHERE ActionId = @p0
            )
            """, row => (First: row.GetInt64(0), Last: row.GetInt64(1)), action).Single();

        var before = ExpenseAt(tx, line.ExpenseId, line.MemberId, bounds.First - 1);

        var after = ExpenseAt(tx, line.ExpenseId, line.MemberId, bounds.Last);

        var deletion = after is null ? tx.Number("""
            SELECT min(j.JournalId)
            FROM ExpenseJournal d JOIN (
                SELECT ActionId, JournalId FROM ExpenseJournal
                UNION ALL SELECT ActionId, JournalId FROM ExpenseMemberJournal
                UNION ALL SELECT ActionId, JournalId FROM MemberJournal
                UNION ALL SELECT ActionId, JournalId FROM MemberDuesJournal
            ) j ON j.ActionId = d.ActionId
            WHERE d.ExpenseId = @p0 AND d.JournalId <= @p1 AND d.JournalActionType = 'Delete'
            """, line.ExpenseId, bounds.Last) : null;

        var lastKnown = before is null && deletion.HasValue
            ? ExpenseAt(tx, line.ExpenseId, line.MemberId, deletion.Value - 1) : null;

        var settled = tx.Query("""
            SELECT d.DueId, d.PaymentEntryId, d.Amount
            FROM MemberDues d JOIN PaymentEntries p ON p.EntryId = d.PaymentEntryId
            WHERE d.ExpenseId = @p0 AND d.MemberId = @p1
              AND EXISTS (SELECT 1 FROM MemberDuesJournal j WHERE j.ActionId = p.ActionId
                          AND j.PaymentEntryId = p.EntryId AND j.JournalId <= @p2)
              AND NOT EXISTS (SELECT 1 FROM PaymentEntries r JOIN MemberDuesJournal j ON j.ActionId = r.ActionId
                              WHERE r.ReversesEntryId = p.EntryId AND j.JournalId <= @p2)
            ORDER BY d.DueId
            """, row => new { dueId = row.GetInt64(0).ToString(), entryId = row.GetInt64(1).ToString(),
                amount = row.GetInt64(2) }, line.ExpenseId, line.MemberId, bounds.Last);

        var complete = (before is not null || after is not null || lastKnown is not null) &&
            (after?.Share ?? 0) - settled.Sum(row => row.amount) == line.Amount;

        return new { dueId = line.Id.ToString(), line.Amount, before, after, lastKnown, settled, complete };
    }

    private static HistoricalExpense? ExpenseAt(SqliteTransaction tx, long expenseId, long memberId, long cutoff)
    {
        var expense = tx.Query("""
            SELECT
                (SELECT Label FROM ExpenseJournal WHERE ExpenseId = @p0 AND Label IS NOT NULL
                 AND JournalId <= @p1 ORDER BY JournalId DESC LIMIT 1),
                (SELECT Amount FROM ExpenseJournal WHERE ExpenseId = @p0 AND Amount IS NOT NULL
                 AND JournalId <= @p1 ORDER BY JournalId DESC LIMIT 1)
            WHERE (SELECT JournalActionType FROM ExpenseJournal WHERE ExpenseId = @p0 AND JournalId <= @p1
                   ORDER BY JournalId DESC LIMIT 1) <> 'Delete'
            """, row => (Label: row.GetString(0), Amount: checked((long)row.GetDouble(1))), expenseId, cutoff);

        if (expense.Count == 0)
            return null;

        var participants = tx.Query("""
            SELECT s.MemberId, m.MemberNo,
                (SELECT n.DisplayName FROM MemberJournal n WHERE n.MemberId = s.MemberId
                 AND n.JournalId <= @p1 AND n.DisplayName IS NOT NULL ORDER BY n.JournalId DESC LIMIT 1)
            FROM ExpenseMemberJournal s JOIN MemberJournal m ON m.MemberId = s.MemberId
            WHERE s.ExpenseId = @p0 AND s.JournalId <= @p1 AND s.JournalActionType = 'Add'
              AND m.JournalActionType = 'Add' AND m.JournalId <= @p1
              AND s.JournalId = (SELECT max(j.JournalId) FROM ExpenseMemberJournal j
                                 WHERE j.ExpenseId = s.ExpenseId AND j.MemberId = s.MemberId AND j.JournalId <= @p1)
            ORDER BY m.MemberNo
            """, row => new HistoricalMember(row.GetInt64(0).ToString(), ShortCode(row.GetInt32(1), 3),
                row.GetString(2)), expenseId, cutoff).ToArray();

        if (participants.Length == 0)
            return null;

        var (label, amount) = expense.Single();

        var each = Math.DivRem(amount, participants.Length, out var remainder);

        return new HistoricalExpense(label, amount, participants, each, remainder,
            participants.Any(person => person.Id == memberId.ToString()) ? each : 0);
    }

    #endregion
}
