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
            UPDATE Events SET CompletedAt=@p0, Revision=Revision+1, UpdatedAt=@p1 WHERE EventId=@p2
            """, complete ? now : DBNull.Value, now, id);

        var result = OwnerState(tx, Load(tx, account, id)!);

        tx.Commit();

        updates.Notify(id);

        return Results.Ok(result);
    }
}
