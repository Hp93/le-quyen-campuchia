using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Campuchia;

public sealed record ConfirmPayment(string? MemberId, string[]? DueIds, long Amount,
    string? Method, string? PaidAt, string? Reason, string? Reference = null);

public sealed record ReversePayment(string? PaymentId, string? Reason);

public sealed partial class Events
{
    private const long MaxExactAmount = 9_007_199_254_740_991;

    private sealed record PaymentDetails(long MemberId, long Amount, string Method, string PaidAt, string? Reference);

    private sealed record PaymentEntry(long Id, PaymentDetails Details, string Reason, long? ReversesEntryId);


    #region Payment history and writes

    public IResult PaymentHistory(long account, long id)
    {
        using var connection = database.Open();

        using var tx = connection.BeginTransaction(deferred: true);

        var draft = Load(tx, account, id);

        if (draft is null)
            return Results.NotFound();

        var view = View(tx, draft, includeLines: false);

        var members = view.Members.ToDictionary(member => member.Code);

        var entries = tx.Query("""
            SELECT p.EntryId, m.MemberNo, m.DisplayName, p.Amount, p.Method, p.PaidAt, p.Reference, p.Reason,
                   p.ActorAccountId, COALESCE(a.DisplayName, a.Name, 'Chủ nhóm'), p.RecordedAt,
                   p.ReversesEntryId, r.EntryId
            FROM PaymentEntries p
            JOIN Members m ON m.MemberId = p.MemberId
            JOIN Accounts a ON a.AccountId = p.ActorAccountId
            LEFT JOIN PaymentEntries r ON r.ReversesEntryId = p.EntryId
            WHERE p.EventId = @p0 ORDER BY p.EntryId DESC
            """, row => new
            {
                entryId = row.GetInt64(0), memberCode = ShortCode(row.GetInt32(1), 3), memberName = row.GetString(2),
                amountVnd = row.GetInt64(3), method = row.GetString(4), paidAt = row.GetString(5),
                reference = row.IsDBNull(6) ? null : row.GetString(6), reason = row.GetString(7),
                actorId = row.GetInt64(8), actorName = row.GetString(9), recordedAt = row.GetString(10),
                reversesEntryId = row.IsDBNull(11) ? (long?)null : row.GetInt64(11),
                reversedByEntryId = row.IsDBNull(12) ? (long?)null : row.GetInt64(12)
            }, id);

        return Results.Ok(new
        {
            draft.Revision,
            openDues = OpenDueSummaries(tx, id),
            entries = entries.Select(entry => new
            {
                entryId = entry.entryId.ToString(), entry.memberCode, entry.memberName, entry.amountVnd, entry.method, entry.paidAt,
                kind = entry.reversesEntryId is not null ? "reversal" : entry.amountVnd < 0 ? "refund" : "payment",
                entry.reference, entry.reason, entry.actorId, entry.actorName, entry.recordedAt, entry.reversesEntryId,
                entry.reversedByEntryId,
                breakdown = ReceiptBreakdown(tx, id, entry.reversesEntryId ?? entry.entryId),
                canReverse = entry.reversesEntryId is null && entry.reversedByEntryId is null &&
                    members.TryGetValue(entry.memberCode, out var member) && member.Status != "review" &&
                    CanReverseAmount(view, member, entry.amountVnd)
            }).ToArray()
        });
    }

    public IResult ConfirmPayment(long account, long id, ConfirmPayment input) => Settle(account, id, input, refund: false);

    public IResult RecordRefund(long account, long id, ConfirmPayment input) => Settle(account, id, input, refund: true);

    public IResult ReversePayment(long account, long id, ReversePayment input)
    {
        using var connection = database.Open();

        using var tx = connection.BeginTransaction(deferred: false);

        var draft = Load(tx, account, id);

        if (draft is null)
            return Results.NotFound();

        var reason = PaymentReason(input.Reason, 180);

        var paymentId = PositiveId(input.PaymentId, "paymentId");

        var original = FindPayment(tx, id, "EntryId", paymentId);

        if (original is null)
            return Results.NotFound();

        draft = draft with { View = View(tx, draft) };

        var existing = FindPayment(tx, id, "ReversesEntryId", paymentId);

        if (existing is not null)
            return existing.Reason == reason ? PaymentSaved(existing.Id, draft, tx)
                : PaymentConflict("payment_already_reversed", draft, tx);

        if (original.ReversesEntryId is not null)
            return PaymentConflict("payment_already_reversed", draft, tx);

        var memberCode = PaymentMemberCode(tx, id, original.Details.MemberId);

        var member = draft.View!.Members.SingleOrDefault(m => m.Code == memberCode);

        if (member is null || member.Status == "review" || !CanReverseAmount(draft.View, member, original.Details.Amount))
            return PaymentConflict("payment_ineligible", draft, tx);

        return CommitPayment(tx, draft, account, original.Details, reason, original.Id,
            ReadDues(tx, id, "PaymentEntryId = @p1", original.Id));
    }

    #endregion


    #region Payment storage and validation

    private IResult Settle(long account, long id, ConfirmPayment input, bool refund)
    {
        using var connection = database.Open();

        using var tx = connection.BeginTransaction(deferred: false);

        var draft = Load(tx, account, id);

        if (draft is null)
            return Results.NotFound();

        var reason = PaymentReason(input.Reason, 280);

        var details = ConfirmDetails(input);

        if (refund)
            details = details with { Amount = -details.Amount };

        if (input.DueIds is not { Length: > 0 })
            throw new BillError("dueIds", "required");

        var ids = input.DueIds.Select(value => PositiveId(value, "dueIds")).ToHashSet();

        if (ids.Count != input.DueIds.Length)
            throw new BillError("dueIds", "duplicate_id");

        var memberCode = PaymentMemberCode(tx, id, details.MemberId);

        if (memberCode is null)
            return Results.NotFound();

        var dues = ReadDues(tx, id, "MemberId = @p1", details.MemberId);

        var selected = dues.Where(row => ids.Contains(row.Id)).ToArray();

        if (selected.Length != ids.Count)
            return Results.NotFound();

        draft = draft with { View = View(tx, draft) };

        if (selected[0].PaymentId is long paymentId)
        {
            var original = FindPayment(tx, id, "EntryId", paymentId)!;

            return dues.Where(row => row.PaymentId == paymentId).Select(row => row.Id).ToHashSet().SetEquals(ids)
                && original.Details == details && original.Reason == reason
                ? PaymentSaved(original.Id, draft, tx) : PaymentConflict("payment_stale", draft, tx);
        }

        var open = ReadDues(tx, id, "MemberId = @p1 AND PaymentEntryId IS NULL AND SupersededAt IS NULL", details.MemberId);

        if (!ids.SetEquals(open.Select(row => row.Id)))
            return PaymentConflict("payment_stale", draft, tx);

        var member = draft.View!.Members.SingleOrDefault(m => m.Code == memberCode);

        if (member?.Status != (refund ? "refund_due" : "due") ||
            (!refund && !draft.Bill.Members.Any(m => m.Code == memberCode)))
            return PaymentConflict("payment_ineligible", draft, tx);

        if (open.Sum(row => row.Amount) != details.Amount || member.DueVnd - member.RefundDueVnd != details.Amount)
            return PaymentConflict("payment_due_changed", draft, tx);

        var totalReceived = draft.View.Members.Sum(m => m.NetRepaidVnd ?? 0);

        if (totalReceived > MaxExactAmount - details.Amount)
            throw new BillError("amount", "payment_total_limit");

        return CommitPayment(tx, draft, account, details, reason, null, open);
    }

    private static bool CanReverseAmount(FriendView view, FriendMember member, long amount) =>
        member.NetRepaidVnd >= amount && view.Members.Sum(row => row.NetRepaidVnd ?? 0) - amount <= MaxExactAmount;

    private IResult CommitPayment(SqliteTransaction tx, Draft draft, long account, PaymentDetails details,
        string reason, long? reversesEntryId, IReadOnlyList<DueLine> lines)
    {
        var journal = new Journal(tx, clock);

        var recordedAt = Database.Timestamp(DateTime.UtcNow);

        if (lines.Count == 0 || lines.Sum(line => line.Amount) != details.Amount)
            throw new InvalidOperationException("Receipt does not reconcile with its dues.");

        var entryId = tx.Number("""
            INSERT INTO PaymentEntries (EventId, MemberId, ActorAccountId, ActionId,
                Amount, Method, PaidAt, Reference, Reason, RecordedAt, ReversesEntryId)
            VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8, @p9, @p10)
            RETURNING EntryId
            """, draft.Id, details.MemberId, account, journal.ActionId, details.Amount, details.Method, details.PaidAt,
            (object?)details.Reference ?? DBNull.Value, reason, recordedAt, (object?)reversesEntryId ?? DBNull.Value)!.Value;

        if (reversesEntryId is null)
        {
            foreach (var line in lines)
            {
                var linked = tx.Number("""
                    UPDATE MemberDues SET PaymentEntryId = @p0 WHERE EventId = @p1 AND MemberId = @p2 AND DueId = @p3
                    AND PaymentEntryId IS NULL AND SupersededAt IS NULL RETURNING DueId
                    """, entryId, draft.Id, details.MemberId, line.Id);

                if (linked != line.Id)
                    throw new InvalidOperationException("The reviewed due could not be linked.");

                journal.Write("MemberDuesJournal", "Update", ("DueId", line.Id), ("PaymentEntryId", entryId));
            }
        }
        else
        {
            RefreshDues(tx, journal, draft, lines.Select(line => line.ExpenseId).Distinct().ToArray(), details.MemberId);
        }

        tx.Execute("UPDATE Events SET Revision = Revision + 1, UpdatedAt = @p0 WHERE EventId = @p1 AND AccountId = @p2",
            recordedAt, draft.Id, account);

        var current = draft with { Revision = draft.Revision + 1, UpdatedAt = recordedAt };

        current = current with { View = View(tx, current) };

        VerifyDues(tx, current);

        CloseInvalidRequests(tx, current, current.View!);

        var result = PaymentSaved(entryId, current, tx);

        tx.Commit();

        updates.Notify(draft.Id);

        return result;
    }

    private static PaymentEntry? FindPayment(SqliteTransaction tx, long eventId, string keyColumn, object key)
    {
        var sql = """
            SELECT EntryId, MemberId, Amount, Method, PaidAt, Reference, Reason, ReversesEntryId
            FROM PaymentEntries WHERE EventId = @p0 AND
            """;

        sql += keyColumn == "EntryId" ? " EntryId = @p1" : " ReversesEntryId = @p1";

        return tx.Query(sql, row => new PaymentEntry(row.GetInt64(0),
            new PaymentDetails(row.GetInt64(1), row.GetInt64(2), row.GetString(3), row.GetString(4),
                row.IsDBNull(5) ? null : row.GetString(5)), row.GetString(6),
            row.IsDBNull(7) ? null : row.GetInt64(7)), eventId, key).SingleOrDefault();
    }

    private static string? PaymentMemberCode(SqliteTransaction tx, long eventId, long memberId)
    {
        var number = tx.Number("SELECT MemberNo FROM Members WHERE EventId = @p0 AND MemberId = @p1", eventId, memberId);

        return number.HasValue ? ShortCode((int)number.Value, 3) : null;
    }

    private IResult PaymentSaved(long entryId, Draft draft, SqliteTransaction tx) =>
        Results.Ok(new
        {
            entryId = entryId.ToString(), draft = OwnerState(tx, draft),
            reversed = FindPayment(tx, draft.Id, "ReversesEntryId", entryId) is not null
        });

    private IResult PaymentConflict(string code, Draft draft, SqliteTransaction tx) =>
        Results.Conflict(new { code, draft = OwnerState(tx, draft) });

    private static long PositiveId(string? value, string field)
    {
        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
            throw new BillError(field, "required");

        return id;
    }

    private static string PaymentReason(string? reason, int limit)
    {
        reason = reason?.Trim();

        if (string.IsNullOrEmpty(reason))
            throw new BillError("reason", "payment_reason_required");

        if (reason.Length > limit || reason.Contains('\0'))
            throw new BillError("reason", limit == 280 ? "payment_reason_length" : "reversal_reason_length");

        return reason;
    }

    private static PaymentDetails ConfirmDetails(ConfirmPayment input)
    {
        if (!long.TryParse(input.MemberId, NumberStyles.None, CultureInfo.InvariantCulture, out var memberId) || memberId <= 0)
            throw new BillError("memberId", "unknown_participant");

        if (input.Amount is < 1 or > MaxExactAmount)
            throw new BillError("amount", "invalid_payment_amount");

        if (input.Method is not ("cash" or "verified_bank"))
            throw new BillError("method", "invalid_payment_method");

        var reference = input.Reference?.Trim();

        if (string.IsNullOrEmpty(reference))
            reference = null;

        if (reference is not null && (input.Method == "cash" || reference.Length > 60 || reference.Contains('\0')))
            throw new BillError("reference", "invalid_payment_reference");

        string[] formats = ["yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:ss.fffzzz",
            "yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.fff'Z'"];

        if (!DateTimeOffset.TryParseExact(input.PaidAt, formats, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var paidAt))
            throw new BillError("paidAt", "invalid_payment_time");

        return new PaymentDetails(memberId, input.Amount, input.Method, Database.Timestamp(paidAt.UtcDateTime), reference);
    }

    #endregion
}
