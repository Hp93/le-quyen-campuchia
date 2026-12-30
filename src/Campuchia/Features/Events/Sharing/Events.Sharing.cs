using Microsoft.Data.Sqlite;

namespace Campuchia;

public sealed record SharingChange(string From, string To);

public sealed partial class Events
{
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
                    HasOpenRequest = draft.CompletedAt is null && history.FirstOrDefault().Open
                };
            }).ToArray()
        };
    }

    private static long? FindShared(SqliteTransaction tx, string code) =>
        tx.Number("SELECT EventId FROM Events WHERE EventCode = @p0 AND ShareStatus = 'on'", code);
}
