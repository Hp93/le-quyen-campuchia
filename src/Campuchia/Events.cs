using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace Campuchia;

public sealed record CreateDraft(Guid CreateKey, string Title, string Date, string Code);

public sealed record DraftChange(long Revision, string Kind, string? Id = null, string? Title = null,
    string? Date = null, string? Code = null, string? Name = null, string? Label = null,
    long Amount = 0, string[]? ParticipantIds = null);

public sealed record RosterMember(string Id, string Name, string Code);

public sealed record DraftExpense(string Id, string Label, long Amount, string[] ParticipantIds);

public sealed record DraftBill(string HostId, RosterMember[] Members, DraftExpense[] Expenses);

public sealed record Draft(long Id, string Title, string Date, string Code, long Revision, DraftBill Bill, Breakdown Result);

public sealed class Events(Database database)
{
    private const string Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";


    #region Draft access

    public object Defaults(long account)
    {
        using var connection = database.Open();

        using var tx = connection.BeginTransaction(deferred: true);

        var now = TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.UtcNow, "Asia/Ho_Chi_Minh");

        var start = RandomNumberGenerator.GetInt32(36 * 36 * 36 * 36);

        for (int i = 0; i < 36 * 36 * 36 * 36; i++)
        {
            var code = ShortCode(start + i, 4);

            if (tx.Number("SELECT EventId FROM Events WHERE EventCode = @p0", code) is null)
                return new { code, date = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), hostName = HostName(tx, account) };
        }

        throw new BillError("code", "codes_exhausted");
    }

    public object List(long account)
    {
        using var connection = database.Open();

        using var tx = connection.BeginTransaction(deferred: true);

        var ids = tx.Query("SELECT EventId FROM Events WHERE AccountId = @p0 ORDER BY EventDate DESC, EventId",
            row => row.GetInt64(0), account);

        return ids.Select(id =>
        {
            var draft = Load(tx, account, id)!;

            return new
            {
                draft.Id, draft.Title, draft.Code, draft.Date,
                count = draft.Bill.Members.Length,
                owing = draft.Result.Members.Count(m => m.Id != draft.Bill.HostId && m.CostVnd > 0),
                total = draft.Result.TotalVnd,
                collect = draft.Result.CollectVnd
            };
        }).ToArray();
    }

    public Draft? Get(long account, long id)
    {
        using var connection = database.Open();

        using var tx = connection.BeginTransaction(deferred: true);

        return Load(tx, account, id);
    }

    public Draft Create(long account, CreateDraft input)
    {
        if (input.CreateKey == Guid.Empty)
            throw new BillError("createKey", "required");

        using var connection = database.Open();

        using var tx = connection.BeginTransaction(deferred: false);

        var key = input.CreateKey.ToString();

        var existing = tx.Number("SELECT EventId FROM Events WHERE AccountId = @p0 AND CreateKey = @p1", account, key);

        if (existing.HasValue)
            return Load(tx, account, existing.Value)!;

        var (title, date, code) = Details(tx, input.Title, input.Date, input.Code, 0);

        var name = HostName(tx, account);

        var id = tx.Number("""
            INSERT INTO Events (AccountId, Title, EventDate, EventCode, CreateKey, UpdatedAt)
            VALUES (@p0, @p1, @p2, @p3, @p4, @p5) RETURNING EventId
            """, account, title, date, code, key, Database.Timestamp(DateTime.UtcNow))!.Value;

        tx.Execute("INSERT INTO Members (EventId, MemberNo, DisplayName) VALUES (@p0, 0, @p1)", id, name);

        var draft = Load(tx, account, id)!;

        tx.Commit();

        return draft;
    }

    public IResult Change(long account, long id, DraftChange change)
    {
        using var connection = database.Open();

        using var tx = connection.BeginTransaction(deferred: false);

        var draft = Load(tx, account, id);

        if (draft is null)
            return Results.NotFound();

        if (draft.Revision != change.Revision)
            return Results.Conflict(draft);

        switch (change.Kind)
        {
            case "details":
                var (title, date, code) = Details(tx, change.Title, change.Date, change.Code, id);

                tx.Execute("UPDATE Events SET Title = @p0, EventDate = @p1, EventCode = @p2 WHERE EventId = @p3",
                    title, date, code, id);

                break;

            case "addMember":
            case "renameMember":
            case "removeMember":
                ChangeMember(tx, draft, change);

                break;

            case "addExpense":
            case "editExpense":
            case "deleteExpense":
                ChangeExpense(tx, draft, change);

                break;

            default:
                throw new BillError("kind", "invalid_json");
        }

        tx.Execute("UPDATE Events SET Revision = Revision + 1, UpdatedAt = @p0 WHERE EventId = @p1 AND AccountId = @p2",
            Database.Timestamp(DateTime.UtcNow), id, account);

        // Recalculate before commit so invalid totals or selections roll back the entire edit.
        var updated = Load(tx, account, id)!;

        tx.Commit();

        return Results.Ok(updated);
    }

    #endregion


    #region Reading and validating the bill

    private static Draft? Load(SqliteTransaction tx, long account, long id)
    {
        var info = tx.Query("""
            SELECT Title, EventDate, EventCode, Revision FROM Events
            WHERE AccountId = @p0 AND EventId = @p1
            """, r => new { Title = r.GetString(0), Date = r.GetString(1), Code = r.GetString(2), Revision = r.GetInt64(3) },
            account, id).SingleOrDefault();

        if (info is null)
            return null;

        var members = tx.Query("""
            SELECT MemberId, DisplayName, MemberNo FROM Members
            WHERE EventId = @p0 AND Archived = 0 ORDER BY MemberNo
            """, r => new RosterMember(r.GetInt64(0).ToString(), r.GetString(1), ShortCode(r.GetInt32(2), 3)), id).ToArray();

        var selections = tx.Query("""
            SELECT s.ExpenseId, s.MemberId FROM ExpenseMembers s
            JOIN Expenses e ON e.ExpenseId = s.ExpenseId
            WHERE e.EventId = @p0 ORDER BY s.ExpenseId, s.MemberId
            """, r => (Expense: r.GetInt64(0), Member: r.GetInt64(1).ToString()), id)
            .ToLookup(row => row.Expense, row => row.Member);

        var expenses = tx.Query("""
            SELECT ExpenseId, Label, Amount FROM Expenses WHERE EventId = @p0 ORDER BY ExpenseId
            """, r => new DraftExpense(r.GetInt64(0).ToString(), r.GetString(1),
                checked((long)r.GetDouble(2)), selections[r.GetInt64(0)].ToArray()), id).ToArray();

        var bill = new DraftBill(members[0].Id, members, expenses);

        var result = Calculator.Calculate(new Bill(bill.HostId,
            members.Select(m => new Member(m.Id, m.Name)).ToArray(),
            expenses.Select(e => new Expense(e.Id, e.Label, e.Amount, e.ParticipantIds)).ToArray()));

        return new Draft(id, info.Title, info.Date, info.Code, info.Revision, bill, result);
    }

    private static (string, string, string) Details(SqliteTransaction tx, string? title, string? date, string? code, long id)
    {
        if (string.IsNullOrWhiteSpace(title) || title.Trim().Length > 70)
            throw new BillError("title", "invalid_title");

        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new BillError("date", "invalid_date");

        if (code is not { Length: 4 } || !code.All(char.IsAsciiLetterOrDigit))
            throw new BillError("code", "invalid_code");

        code = code.ToUpperInvariant();

        if (tx.Number("SELECT EventId FROM Events WHERE EventCode = @p0 AND EventId <> @p1", code, id).HasValue)
            throw new BillError("code", "duplicate_code");

        return (title.Trim(), date!, code);
    }

    private static string ShortCode(int number, int length)
    {
        var chars = new char[length];

        for (var i = length - 1; i >= 0; i--)
        {
            chars[i] = Alphabet[number % 36];

            number /= 36;
        }

        return new string(chars);
    }

    #endregion


    #region Member and expense edits

    private static string HostName(SqliteTransaction tx, long account)
    {
        var name = tx.Query("SELECT COALESCE(DisplayName, Name, '') FROM Accounts WHERE AccountId = @p0",
            row => row.GetString(0), account).Single().Trim();

        if (name.Length > 48)
        {
            var boundary = StringInfo.ParseCombiningCharacters(name).Last(index => index <= 48);

            name = name[..boundary].TrimEnd();
        }

        return name.Length == 0 ? "Chủ nhóm" : name;
    }

    private static string MemberName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new BillError("name", "name_required");

        name = name.Trim().Normalize();

        if (name.Length > 48)
            throw new BillError("name", "name_length");

        return name;
    }

    private static void ChangeMember(SqliteTransaction tx, Draft draft, DraftChange change)
    {
        if (change.Kind == "addMember")
        {
            var name = MemberName(change.Name);

            var number = tx.Number("""
                UPDATE Events SET LastMemberNo = LastMemberNo + 1
                WHERE EventId = @p0 AND LastMemberNo < 46655 RETURNING LastMemberNo
                """, draft.Id) ?? throw new BillError("name", "members_exhausted");

            tx.Execute("INSERT INTO Members (EventId, MemberNo, DisplayName) VALUES (@p0, @p1, @p2)", draft.Id, number, name);

            return;
        }

        if (!draft.Bill.Members.Any(m => m.Id == change.Id))
            throw new BillError("id", "unknown_participant");

        if (change.Kind == "renameMember")
        {
            if (draft.Bill.HostId == change.Id)
                throw new BillError("id", "host_name_readonly");

            tx.Execute("UPDATE Members SET DisplayName = @p0 WHERE EventId = @p1 AND MemberId = @p2",
                MemberName(change.Name), draft.Id, change.Id!);

            return;
        }

        if (draft.Bill.HostId == change.Id)
            throw new BillError("id", "host_required");

        if (draft.Bill.Expenses.Any(e => e.ParticipantIds.Length == 1 && e.ParticipantIds[0] == change.Id))
            throw new BillError("id", "sole_member");

        tx.Execute("DELETE FROM ExpenseMembers WHERE MemberId = @p0", change.Id!);

        tx.Execute("UPDATE Members SET Archived = 1 WHERE EventId = @p0 AND MemberId = @p1", draft.Id, change.Id!);
    }

    private static void ChangeExpense(SqliteTransaction tx, Draft draft, DraftChange change)
    {
        var expense = draft.Bill.Expenses.FirstOrDefault(e => e.Id == change.Id);

        if (change.Kind != "addExpense" && expense is null)
            throw new BillError("id", "unknown_expense");

        if (change.Kind == "deleteExpense")
        {
            tx.Execute("DELETE FROM Expenses WHERE EventId = @p0 AND ExpenseId = @p1", draft.Id, expense!.Id);

            return;
        }

        var label = change.Label?.Trim() ?? "";

        var candidate = new Expense("new", label, change.Amount, change.ParticipantIds ?? []);

        BillValidation.Check(new Bill(draft.Bill.HostId, draft.Bill.Members.Select(m => new Member(m.Id, m.Name)).ToArray(), [candidate]));

        long expenseId;

        if (change.Kind == "addExpense")
        {
            expenseId = tx.Number("INSERT INTO Expenses (EventId, Label, Amount) VALUES (@p0, @p1, @p2) RETURNING ExpenseId",
                draft.Id, label, (double)change.Amount)!.Value;
        }
        else
        {
            expenseId = long.Parse(expense!.Id, CultureInfo.InvariantCulture);

            tx.Execute("UPDATE Expenses SET Label = @p0, Amount = @p1 WHERE EventId = @p2 AND ExpenseId = @p3",
                label, (double)change.Amount, draft.Id, expenseId);

            tx.Execute("DELETE FROM ExpenseMembers WHERE ExpenseId = @p0", expenseId);
        }

        foreach (var member in candidate.ParticipantIds)
            tx.Execute("INSERT INTO ExpenseMembers (ExpenseId, MemberId) VALUES (@p0, @p1)", expenseId, member);
    }

    #endregion
}
