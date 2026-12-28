using Microsoft.Data.Sqlite;

namespace Campuchia;

public sealed record JournalTime(TimeProvider Clock);

public sealed partial class Events
{
    private sealed class Journal(SqliteTransaction tx, JournalTime clock)
    {
        private long? lastId;

        public string ActionId { get; } = Guid.NewGuid().ToString();


        public void Write(string table, string action, params (string Column, object? Value)[] fields)
        {
            lastId ??= tx.Number("""
                SELECT max(Id) FROM (
                    SELECT coalesce(max(JournalId), 0) AS Id FROM ExpenseJournal
                    UNION ALL SELECT coalesce(max(JournalId), 0) FROM ExpenseMemberJournal
                    UNION ALL SELECT coalesce(max(JournalId), 0) FROM MemberJournal
                    UNION ALL SELECT coalesce(max(JournalId), 0) FROM MemberDuesJournal
                )
                """)!.Value;

            lastId = checked(lastId.Value + 1);

            var columns = string.Join(", ", fields.Select(field => field.Column));

            var values = string.Join(", ", fields.Select((_, index) => $"@p{index + 4}"));

            object[] parameters = [lastId.Value, ActionId, Database.Timestamp(clock.Clock.GetUtcNow().UtcDateTime), action,
                .. fields.Select(field => field.Value ?? DBNull.Value)];

            tx.Execute($"""
                INSERT INTO {table} (JournalId, ActionId, JournalDateTime, JournalActionType, {columns})
                VALUES (@p0, @p1, @p2, @p3, {values})
                """, parameters);
        }
    }

    private sealed record DueLine(long Id, long MemberId, long ExpenseId, long Amount, long? PaymentId);


    #region Bill deltas and dues

    private static long[] RecordBillChanges(Journal journal, long eventId, DraftBill? before, DraftBill after)
    {
        var oldMembers = (before?.Members ?? []).ToDictionary(member => member.Id);

        var newMembers = after.Members.ToDictionary(member => member.Id);

        foreach (var member in after.Members)
        {
            var old = oldMembers.GetValueOrDefault(member.Id);

            if (old is null)
                journal.Write("MemberJournal", "Add", ("MemberId", member.Id), ("EventId", eventId),
                    ("MemberNo", DecodeMemberCode(member.Code)), ("DisplayName", member.Name), ("Archived", 0));
            else if (old.Name != member.Name)
                journal.Write("MemberJournal", "Update", ("MemberId", member.Id), ("DisplayName", member.Name));
        }

        foreach (var member in oldMembers.Values.Where(member => !newMembers.ContainsKey(member.Id)))
            journal.Write("MemberJournal", "Update", ("MemberId", member.Id), ("Archived", 1));

        var oldExpenses = (before?.Expenses ?? []).ToDictionary(expense => expense.Id);

        var newExpenses = after.Expenses.ToDictionary(expense => expense.Id);

        var changed = new List<long>();

        foreach (var id in oldExpenses.Keys.Union(newExpenses.Keys))
        {
            var old = oldExpenses.GetValueOrDefault(id);

            var current = newExpenses.GetValueOrDefault(id);

            var removed = (old?.ParticipantIds ?? []).Except(current?.ParticipantIds ?? []).ToArray();

            var added = (current?.ParticipantIds ?? []).Except(old?.ParticipantIds ?? []).ToArray();

            if (current is not null && old is not null && old.Label == current.Label &&
                old.Amount == current.Amount && removed.Length == 0 && added.Length == 0)
                continue;

            changed.Add(long.Parse(id));

            foreach (var member in removed)
                journal.Write("ExpenseMemberJournal", "Delete", ("ExpenseId", id), ("MemberId", member));

            if (current is null)
                journal.Write("ExpenseJournal", "Delete", ("ExpenseId", id));
            else if (old is null)
                journal.Write("ExpenseJournal", "Add", ("ExpenseId", id), ("EventId", eventId),
                    ("Label", current.Label), ("Amount", current.Amount));
            else if (old.Label != current.Label || old.Amount != current.Amount)
                journal.Write("ExpenseJournal", "Update", ("ExpenseId", id),
                    ("Label", old.Label == current.Label ? null : current.Label),
                    ("Amount", old.Amount == current.Amount ? null : current.Amount));

            foreach (var member in added)
                journal.Write("ExpenseMemberJournal", "Add", ("ExpenseId", id), ("MemberId", member));
        }

        return [.. changed];
    }

    private static int DecodeMemberCode(string code) =>
        code.Aggregate(0, (number, digit) => number * 36 + Alphabet.IndexOf(digit));

    private static List<DueLine> ReadDues(SqliteTransaction tx, long eventId, string predicate, params object[] values) =>
        tx.Query($"""
            SELECT DueId, MemberId, ExpenseId, Amount, PaymentEntryId FROM MemberDues
            WHERE EventId = @p0 AND ({predicate}) ORDER BY DueId
            """, row => new DueLine(row.GetInt64(0), row.GetInt64(1), row.GetInt64(2), row.GetInt64(3),
            row.IsDBNull(4) ? null : row.GetInt64(4)), [eventId, .. values]);

    private static void RefreshDues(SqliteTransaction tx, Journal journal, Draft draft, long[] changedExpenses,
        long? onlyMember = null)
    {
        if (changedExpenses.Length == 0)
            return;

        var expenseIds = changedExpenses.ToHashSet();

        var shares = ExpenseShares(draft, expenseIds)
            .Where(row => onlyMember is null || row.Key.MemberId == onlyMember)
            .ToDictionary(row => row.Key, row => row.Value);

        var open = ReadDues(tx, draft.Id, "PaymentEntryId IS NULL AND SupersededAt IS NULL")
            .Where(row => expenseIds.Contains(row.ExpenseId) && (onlyMember is null || row.MemberId == onlyMember))
            .ToDictionary(row => (row.MemberId, row.ExpenseId));

        var settled = ReadDues(tx, draft.Id, """
            PaymentEntryId IS NOT NULL AND NOT EXISTS (
                SELECT 1 FROM PaymentEntries reversal WHERE reversal.ReversesEntryId = MemberDues.PaymentEntryId
            )
            """).Where(row => expenseIds.Contains(row.ExpenseId) && (onlyMember is null || row.MemberId == onlyMember))
            .GroupBy(row => (row.MemberId, row.ExpenseId)).ToDictionary(group => group.Key, group => group.Sum(row => row.Amount));

        foreach (var key in shares.Keys.Union(open.Keys).Union(settled.Keys))
        {
            if (open.TryGetValue(key, out var existing))
            {
                var supersededAt = Database.Timestamp(DateTime.UtcNow);

                tx.Execute("UPDATE MemberDues SET SupersededAt = @p0 WHERE DueId = @p1", supersededAt, existing.Id);

                journal.Write("MemberDuesJournal", "Update", ("DueId", existing.Id), ("SupersededAt", supersededAt));
            }

            var amount = checked(shares.GetValueOrDefault(key) - settled.GetValueOrDefault(key));

            if (amount == 0)
                continue;

            var createdAt = Database.Timestamp(DateTime.UtcNow);

            var id = tx.Number("""
                INSERT INTO MemberDues (EventId, MemberId, ExpenseId, Amount, CreatedAt)
                VALUES (@p0, @p1, @p2, @p3, @p4) RETURNING DueId
                """, draft.Id, key.MemberId, key.ExpenseId, amount, createdAt)!.Value;

            journal.Write("MemberDuesJournal", "Add", ("DueId", id), ("EventId", draft.Id),
                ("MemberId", key.MemberId), ("ExpenseId", key.ExpenseId), ("Amount", amount), ("CreatedAt", createdAt));
        }
    }

    private static IEnumerable<KeyValuePair<(long MemberId, long ExpenseId), long>> ExpenseShares(
        Draft draft, HashSet<long>? expenseIds = null)
    {
        var splits = draft.Result.Splits.ToDictionary(split => split.ExpenseId);

        foreach (var expense in draft.Bill.Expenses)
        {
            var expenseId = long.Parse(expense.Id);

            if (expenseIds is not null && !expenseIds.Contains(expenseId))
                continue;

            foreach (var member in expense.ParticipantIds.Where(id => id != draft.Bill.HostId))
                yield return new((long.Parse(member), expenseId), splits[expense.Id].EachVnd);
        }
    }

    #endregion
}
