using System.Globalization;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;

namespace Campuchia;

public sealed record CreateDraft(Guid CreateKey, string Title, string Date, string Code);

public sealed record DraftChange(long Revision, string Kind, string? Id = null, string? Title = null,
    string? Date = null, string? Code = null, string? Name = null, string? Label = null,
    long Amount = 0, string[]? ParticipantIds = null);

public sealed record RosterMember(string Id, string Name, string Code);

public sealed record DraftExpense(string Id, string Label, long Amount, string[] ParticipantIds);

public sealed record DraftBill(string HostId, RosterMember[] Members, DraftExpense[] Expenses);

public sealed record Draft(long Id, string Title, string Date, string Code, long Revision, DraftBill Bill, Breakdown Result,
    string ShareStatus, string UpdatedAt)
{
    public string? CompletedAt { get; init; }
    public long CollectionCycle { get; init; }
    public FriendView? View { get; init; }
    public OwnerDue[] OpenDues { get; init; } = [];
    public bool RequiresCorrectionPreview { get; init; }
    public QrWarning[] QrWarnings { get; init; } = [];
    public string? SharingBlock { get; init; }
}

public sealed record QrWarning(string MemberCode, string Name, string Code);

public sealed record OwnerDue(string DueId, string MemberId, string MemberCode, long Amount, string Label);

public sealed record SharingChange(string From, string To);

public sealed partial class Events(Database database, ShareUpdates updates, SettlementReader settlements, JournalTime clock,
    IDataProtectionProvider protection, ReceivingReadiness qrReadiness, TimeProvider utcClock, ILogger<Events> logger)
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

            var view = View(tx, draft, includeLines: false);

            var owing = view.Members.Where(member => member.NeedsSettlementTracking).ToArray();

            return new
            {
                draft.Id, draft.Title, draft.Code, draft.Date, draft.ShareStatus, view.Status,
                count = view.ActiveMemberCount,
                owing = owing.Length,
                settled = owing.Count(m => m.Status is "paid" or "refunded"),
                total = draft.Result.TotalVnd,
                collect = owing.Sum(m => m.DueVnd),
                refund = owing.Sum(m => m.RefundDueVnd)
            };
        }).ToArray();
    }

    public Draft? Get(long account, long id)
    {
        using var connection = database.Open();

        using var tx = connection.BeginTransaction(deferred: true);

        var draft = Load(tx, account, id);

        return draft is null ? null : OwnerState(tx, draft);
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
        {
            var saved = Load(tx, account, existing.Value)!;

            return saved with { View = View(tx, saved) };
        }

        var (title, date, code) = Details(tx, input.Title, input.Date, input.Code, 0);

        var name = HostName(tx, account);

        var id = tx.Number("""
            INSERT INTO Events (AccountId, Title, EventDate, EventCode, CreateKey, UpdatedAt)
            VALUES (@p0, @p1, @p2, @p3, @p4, @p5) RETURNING EventId
            """, account, title, date, code, key, Database.Timestamp(DateTime.UtcNow))!.Value;

        tx.Execute("INSERT INTO Members (EventId, MemberNo, DisplayName) VALUES (@p0, 0, @p1)", id, name);

        var draft = Load(tx, account, id)!;

        RecordBillChanges(new Journal(tx, clock), id, null, draft.Bill);

        draft = draft with { View = View(tx, draft) };

        tx.Commit();

        return draft;
    }

    public IResult Change(long account, long id, DraftChange change, string? previewToken)
    {
        using var connection = database.Open();

        using var tx = connection.BeginTransaction(deferred: false);

        var draft = Load(tx, account, id);

        if (draft is null)
            return Results.NotFound();

        if (draft.CompletedAt is not null || draft.Revision != change.Revision)
            return Results.Conflict(OwnerState(tx, draft));

        Draft? proposed = null;

        if (IsCorrection(change))
        {
            var facts = settlements.Read(tx, id);

            if ((previewToken is not null || RequiresPreview(tx, draft, facts)) &&
                !MatchesPreview(previewToken, account, draft, change))
                return Results.Conflict(OwnerState(tx, draft));

            var bill = CorrectedBill(draft, change);

            proposed = ProposedDraft(tx, draft, bill, facts);
        }

        var journal = new Journal(tx, clock);

        switch (change.Kind)
        {
            case "details":
                if (draft.ShareStatus != "draft" && !string.Equals(change.Code, draft.Code, StringComparison.OrdinalIgnoreCase))
                    throw new BillError("code", "code_locked");

                var (title, date, code) = Details(tx, change.Title, change.Date, change.Code, id);

                tx.Execute("UPDATE Events SET Title = @p0, EventDate = @p1, EventCode = @p2 WHERE EventId = @p3",
                    title, date, code, id);

                break;

            case "addMember":
            case "renameMember":
                ChangeMember(tx, draft, change);

                break;

            case "addExpense":
            case "editExpense":
            case "deleteExpense":
            case "removeMember":
                WriteCorrection(tx, draft, change, proposed!.Bill);

                break;

            default:
                throw new BillError("kind", "invalid_json");
        }

        tx.Execute("UPDATE Events SET Revision = Revision + 1, UpdatedAt = @p0 WHERE EventId = @p1 AND AccountId = @p2",
            Database.Timestamp(DateTime.UtcNow), id, account);

        // Recalculate before commit so invalid totals or selections roll back the entire edit.
        var updated = Load(tx, account, id)!;

        var changedExpenses = RecordBillChanges(journal, id, draft.Bill, updated.Bill);

        RefreshDues(tx, journal, updated, changedExpenses);

        VerifyDues(tx, updated);

        CloseInvalidRequests(tx, updated, View(tx, updated, includeLines: false));

        updated = OwnerState(tx, updated);

        if (proposed is not null && !SameFinancialView(proposed.View!, updated.View!))
            throw new InvalidOperationException("The saved balances do not match the correction.");

        tx.Commit();

        updates.Notify(id);

        return Results.Ok(updated);
    }

    #endregion


    #region Sharing

    public FriendView? Preview(long account, long id)
    {
        using var connection = database.Open();

        using var tx = connection.BeginTransaction(deferred: true);

        var draft = Load(tx, account, id);

        return draft is null ? null : WithReferenceHistory(tx, draft, View(tx, draft));
    }

    public IResult Share(long account, long id, SharingChange change)
    {
        using var connection = database.Open();

        using var tx = connection.BeginTransaction(deferred: false);

        var draft = Load(tx, account, id);

        if (draft is null)
            return Results.NotFound();

        if ((change.From, change.To) is not (("draft", "on") or ("on", "off") or ("off", "on")))
            throw new BillError("sharing", "invalid_sharing");

        if (draft.ShareStatus != change.To && draft.ShareStatus != change.From)
            return Results.Conflict(new { shareStatus = draft.ShareStatus });

        if (draft.ShareStatus == "draft" && draft.Bill.Expenses.Length == 0)
            throw new BillError("expenses", "publish_requires_expense");

        if (change.To == "on" && SharingView(tx, draft, View(tx, draft, includeLines: false), issue: true).Block is { } block)
            throw new BillError("sharing", block);

        if (draft.ShareStatus == change.To)
        {
            tx.Commit();

            return Results.Ok(new { shareStatus = change.To, path = "/s/" + draft.Code });
        }

        tx.Execute("UPDATE Events SET ShareStatus = @p0 WHERE EventId = @p1 AND AccountId = @p2",
            change.To, id, account);

        tx.Commit();

        updates.Notify(id);

        return Results.Ok(new { shareStatus = change.To, path = "/s/" + draft.Code });
    }

    public long? SharedId(string code)
    {
        using var connection = database.Open();

        using var tx = connection.BeginTransaction(deferred: true);

        if (FindShared(tx, code) is not long id)
            return null;

        var draft = Load(tx, null, id)!;

        return SharingView(tx, draft, View(tx, draft, includeLines: false)).Block is null ? id : null;
    }

    public FriendView? Shared(string code) => ReadShared(code, issue: false);


    private FriendView? ReadShared(string code, bool issue)
    {
        using var connection = database.Open();

        using var tx = connection.BeginTransaction(deferred: !issue);

        var id = FindShared(tx, code);

        if (!id.HasValue)
            return null;

        var draft = Load(tx, null, id.Value)!;

        var sharing = SharingView(tx, draft, View(tx, draft), issue);

        if (sharing.Block is not null)
            return null;

        // Recheck under a write lock only when a new balance or destination needs a reference.
        if (!issue && sharing.View.Members.Any(member => member.QrKey is not null && member.PaymentReference is null))
        {
            tx.Rollback();

            return ReadShared(code, issue: true);
        }

        var result = WithReferenceHistory(tx, draft, sharing.View);

        tx.Commit();

        return result;
    }

    private static FriendView WithReferenceHistory(SqliteTransaction tx, Draft draft, FriendView view)
    {
        if (draft.ShareStatus == "draft")
            return view;

        var references = tx.Query("""
            SELECT m.MemberNo, q.Reference, q.ClosedAt IS NULL
            FROM PaymentRequests q JOIN Members m USING (EventId, MemberId)
            WHERE q.EventId=@p0
            ORDER BY m.MemberNo, q.Version DESC
            """, row => (Code: ShortCode(row.GetInt32(0), 3), Reference: row.GetString(1), Open: row.GetBoolean(2)), draft.Id)
            .ToLookup(row => row.Code);

        return view with
        {
            Members = view.Members.Select(member =>
            {
                var history = references[member.Code].ToArray();

                return member with
                {
                    PaymentReference = history.FirstOrDefault().Reference,
                    PaymentReferences = history.Select(row => row.Reference).ToArray(),
                    HasOpenRequest = history.FirstOrDefault().Open
                };
            }).ToArray()
        };
    }

    #endregion


    #region Reading and validating the bill

    private static long? FindShared(SqliteTransaction tx, string code) =>
        tx.Number("SELECT EventId FROM Events WHERE EventCode = @p0 AND ShareStatus = 'on'", code);

    private FriendView View(SqliteTransaction tx, Draft draft, bool includeLines = true)
    {
        var facts = settlements.Read(tx, draft.Id);

        return FriendView.Build(draft, facts, ArchivedMembers(tx, draft.Id), includeLines);
    }

    private static List<RosterMember> ArchivedMembers(SqliteTransaction tx, long id) =>
        tx.Query("""
            SELECT MemberId, DisplayName, MemberNo FROM Members
            WHERE EventId = @p0 AND Archived = 1 ORDER BY MemberNo
            """, r => new RosterMember(r.GetInt64(0).ToString(), r.GetString(1), ShortCode(r.GetInt32(2), 3)), id);

    private static Draft? Load(SqliteTransaction tx, long? account, long id)
    {
        var info = tx.Query("""
            SELECT Title, EventDate, EventCode, Revision, ShareStatus, UpdatedAt, CompletedAt, CollectionCycle FROM Events
            WHERE EventId = @p0 AND (@p1 IS NULL OR AccountId = @p1)
            """, r => new { Title = r.GetString(0), Date = r.GetString(1), Code = r.GetString(2), Revision = r.GetInt64(3),
                ShareStatus = r.GetString(4), UpdatedAt = r.GetString(5), CompletedAt = r.IsDBNull(6) ? null : r.GetString(6), Cycle = r.GetInt64(7) }, id, (object?)account ?? DBNull.Value).SingleOrDefault();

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

        var result = Calculate(bill);

        return new Draft(id, info.Title, info.Date, info.Code, info.Revision, bill, result, info.ShareStatus, info.UpdatedAt)
        {
            CompletedAt = info.CompletedAt, CollectionCycle = info.Cycle
        };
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

        if (draft.Bill.HostId == change.Id)
            throw new BillError("id", "host_name_readonly");

        tx.Execute("UPDATE Members SET DisplayName = @p0 WHERE EventId = @p1 AND MemberId = @p2",
            MemberName(change.Name), draft.Id, change.Id!);
    }

    private static void WriteCorrection(SqliteTransaction tx, Draft draft, DraftChange change, DraftBill bill)
    {
        if (change.Kind == "removeMember")
        {
            tx.Execute("DELETE FROM ExpenseMembers WHERE MemberId = @p0", change.Id!);

            tx.Execute("UPDATE Members SET Archived = 1 WHERE EventId = @p0 AND MemberId = @p1", draft.Id, change.Id!);

            return;
        }

        if (change.Kind == "deleteExpense")
        {
            tx.Execute("DELETE FROM Expenses WHERE EventId = @p0 AND ExpenseId = @p1", draft.Id, change.Id!);

            return;
        }

        var candidate = bill.Expenses.Single(e => e.Id == (change.Kind == "addExpense" ? NewExpense : change.Id));

        long expenseId;

        if (change.Kind == "addExpense")
        {
            expenseId = tx.Number("INSERT INTO Expenses (EventId, Label, Amount) VALUES (@p0, @p1, @p2) RETURNING ExpenseId",
                draft.Id, candidate.Label, (double)candidate.Amount)!.Value;
        }
        else
        {
            expenseId = long.Parse(candidate.Id, CultureInfo.InvariantCulture);

            tx.Execute("UPDATE Expenses SET Label = @p0, Amount = @p1 WHERE EventId = @p2 AND ExpenseId = @p3",
                candidate.Label, (double)candidate.Amount, draft.Id, expenseId);

            tx.Execute("DELETE FROM ExpenseMembers WHERE ExpenseId = @p0", expenseId);
        }

        foreach (var member in candidate.ParticipantIds)
            tx.Execute("INSERT INTO ExpenseMembers (ExpenseId, MemberId) VALUES (@p0, @p1)", expenseId, member);
    }

    #endregion
}
