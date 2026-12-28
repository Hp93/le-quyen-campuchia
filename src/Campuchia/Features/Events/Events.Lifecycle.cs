using Microsoft.Data.Sqlite;

namespace Campuchia;

public sealed record EventLifecycleChange(long Revision);

public sealed partial class Events
{
    public IResult SetCompletion(long account, long id, EventLifecycleChange change, bool complete)
    {
        using var connection = database.Open();

        using var tx = connection.BeginTransaction(deferred: false);

        var draft = Load(tx, account, id);

        if (draft is null)
            return Results.NotFound();

        if ((draft.CompletedAt is not null) == complete)
            return Results.Ok(OwnerState(tx, draft));

        if (draft.Revision != change.Revision)
            return Results.Conflict(OwnerState(tx, draft));

        var now = Database.Timestamp(utcClock.GetUtcNow().UtcDateTime);

        tx.Execute("""
            UPDATE Events SET CompletedAt=@p0, CollectionCycle=CollectionCycle+@p1,
                Revision=Revision+1, UpdatedAt=@p2 WHERE EventId=@p3
            """, complete ? now : DBNull.Value, complete ? 0 : 1, now, id);

        if (complete)
            tx.Execute("""
                UPDATE PaymentRequests SET ClosedAt=@p0, CloseReason='event_done'
                WHERE EventId=@p1 AND ClosedAt IS NULL
                """, now, id);

        var result = OwnerState(tx, Load(tx, account, id)!);

        tx.Commit();

        updates.Notify(id);

        return Results.Ok(result);
    }
}
