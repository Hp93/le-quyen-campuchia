using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Campuchia;

public sealed partial class Receiving
{
    public IResult Confirm(long owner, RecipientConfirmation input)
    {
        using var connection = database.Open();

        using var tx = connection.BeginTransaction(deferred: false);

        if (Guard(tx, owner, new(input.Revision, input.Environment)) is { } conflict)
            return conflict;

        var check = Checks(tx, owner, input.Environment).GetValueOrDefault("recipient");

        if (check is not { State: "awaiting_confirmation" } || check.AttemptId != input.AttemptId)
            return Conflict(tx, owner);

        tx.Execute("""
            UPDATE ReceivingChecks SET State='passed', Reason=NULL, Evidence='owner_confirmed', ConfirmedBy=@p0, FinishedAt=@p3
            WHERE AccountId=@p0 AND Environment=@p1 AND AttemptId=@p2
            """, owner, input.Environment, input.AttemptId, Now);

        var snapshot = Snapshot(tx, owner);

        CommitAndNotify(tx, owner);

        return Results.Ok(snapshot);
    }

    public async Task<IResult> Run(long owner, ReceivingRequest request, bool api, CancellationToken cancellation)
    {
        using var connection = database.Open();

        var kind = api ? "api" : "recipient";

        var attempt = Guid.NewGuid().ToString("N");

        Profile profile;

        string token;

        using (var tx = connection.BeginTransaction(deferred: false))
        {
            if (Guard(tx, owner, request) is { } conflict)
                return conflict;

            profile = RequireRecipient(ReadProfile(tx, owner, request.Environment));

            token = keys.Open(owner, profile.Environment, "api", profile.Token)
                ?? throw new BillError("apiToken", "token_required");

            var checks = Checks(tx, owner, profile.Environment);

            if (checks.Values.Any(c => c.Kind != "webhook" && (c.State == "pending" ||
                c.Reason == "rate_limited" && c.Deadline > Now)))
                return Conflict(tx, owner);

            Start(tx, owner, request, kind, attempt, Now + 10, null);

            if (api)
                StartDelivery(tx, owner, request, profile);

            CommitAndNotify(tx, owner);
        }

        var result = await sePay.Find(profile.Environment, token, profile.Number!, cancellation);

        using (var tx = connection.BeginTransaction(deferred: false))
        {
            var check = Checks(tx, owner, profile.Environment).GetValueOrDefault(kind);

            if (Settings(tx, owner).Revision != request.Revision || check?.AttemptId != attempt ||
                check.State is not ("pending" or "expired"))
                return Conflict(tx, owner);

            if (check.State == "expired" && result.Reason != "provider_unavailable")
                return Conflict(tx, owner);

            var reason = result.Reason;

            var supplied = !string.IsNullOrWhiteSpace(result.Holder);

            var mismatch = supplied && !string.Equals(Name(profile.Beneficiary!), Name(result.Holder!), StringComparison.OrdinalIgnoreCase);

            var state = check.State == "expired" ? "expired"
                : reason is not null || !api && mismatch ? "failed"
                : api || supplied ? "passed" : "awaiting_confirmation";

            var evidence = !api && state == "passed" ? "provider_matched" : null;

            reason ??= !api && mismatch ? "name_mismatch" : !api && !supplied ? "name_missing" : null;

            tx.Execute("""
                UPDATE ReceivingChecks SET State=@p3, Reason=@p4, Evidence=@p5, FinishedAt=@p6, Deadline=@p7
                WHERE AccountId=@p0 AND Environment=@p1 AND Kind=@p2
                """, owner, profile.Environment, kind, state, Db(reason), Db(evidence), Now,
                result.RetryAfter?.ToUnixTimeSeconds() ?? check.Deadline);

            var accessFailed = reason is "account_missing" or "unusable_link" or "invalid_token" or "api_forbidden"
                or "account_inactive" or "account_type" or "account_connection" or "account_va_only";

            if (api && (mismatch || accessFailed))
                ClearPass(tx, owner, profile.Environment, "recipient");

            if (!api && accessFailed)
                ClearPass(tx, owner, profile.Environment, "api");

            if (state is ("passed" or "awaiting_confirmation") && result.BankAccountUuid is { } uuid)
            {
                var old = tx.Query("SELECT BankAccountUuid FROM ReceivingProfiles WHERE AccountId=@p0 AND Environment=@p1",
                    row => row.IsDBNull(0) ? null : row.GetString(0), owner, request.Environment).Single();

                if (old is not null && old != uuid)
                {
                    tx.Execute("UPDATE ReceivingSettings SET DestinationVersion=DestinationVersion+1 WHERE AccountId=@p0", owner);

                    tx.Execute("""
                        UPDATE PaymentRequests SET ClosedAt=@p1,CloseReason='destination_changed'
                        WHERE ClosedAt IS NULL AND EventId IN (SELECT EventId FROM Events WHERE AccountId=@p0)
                        """, owner, Database.Timestamp(clock.GetUtcNow().UtcDateTime));

                    ClearPass(tx, owner, profile.Environment, api ? "recipient" : "api");

                    ClearPass(tx, owner, profile.Environment, "webhook");
                }

                tx.Execute("UPDATE ReceivingProfiles SET BankAccountUuid=@p2 WHERE AccountId=@p0 AND Environment=@p1",
                    owner, request.Environment, uuid);
            }

            var snapshot = Snapshot(tx, owner);

            CommitAndNotify(tx, owner);

            if (state == "passed")
                reconciliation.Signal();

            logger.Log(state is "failed" or "expired" ? LogLevel.Warning : LogLevel.Information,
                "SePay receiving check {Check} in {Environment} ended as {State}. Reason {Reason}. AttemptId {AttemptId}. TraceId {TraceId}",
                kind, profile.Environment, state, reason, attempt, System.Diagnostics.Activity.Current?.TraceId.ToString());

            return Results.Ok(snapshot);
        }
    }


    private void StartDelivery(SqliteTransaction tx, long owner, ReceivingRequest request, Profile profile)
    {
        var target = delivery.Target(profile.Environment);

        if (target.Identity is null || !keys.IsReadable(owner, profile.Environment, "webhook", profile.Secret))
            return;

        var attempt = Guid.NewGuid().ToString("N");

        var deadline = Now + 300;

        for (var i = 0; i < 10; i++)
        {
            var code = "CPC" + RandomCode(4) + "000" + RandomCode(2);

            if (tx.Number("""
                INSERT INTO WebhookProbes (AttemptId,Code,AccountId,Environment,Revision,Deadline)
                VALUES (@p0,@p1,@p2,@p3,@p4,@p5) ON CONFLICT(Code) DO NOTHING RETURNING 1
                """, attempt, code, owner, profile.Environment, request.Revision, deadline) == 1)
            {
                Start(tx, owner, request, "webhook", attempt, deadline, target.Identity);

                return;
            }
        }

        throw new InvalidOperationException("Could not allocate a diagnostic code.");
    }

    private void Start(SqliteTransaction tx, long owner, ReceivingRequest request, string kind, string attempt,
        long deadline, string? target) =>
        tx.Execute("""
            INSERT INTO ReceivingChecks (AccountId,Environment,Kind,Revision,AttemptId,State,Target,StartedAt,Deadline)
            VALUES (@p0,@p1,@p2,@p3,@p4,'pending',@p5,@p6,@p7)
            ON CONFLICT(AccountId,Environment,Kind) DO UPDATE SET Revision=excluded.Revision,
                AttemptId=excluded.AttemptId,State='pending',Reason=NULL,Evidence=NULL,ConfirmedBy=NULL,
                Target=excluded.Target,StartedAt=excluded.StartedAt,Deadline=excluded.Deadline,FinishedAt=NULL
            """, owner, request.Environment, kind, request.Revision, attempt, Db(target), Now, deadline);

    private static string RandomCode(int length) => RandomNumberGenerator.GetString("0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ", length);

    private static string Name(string name) => Regex.Replace(name.Trim().Normalize(), @"\s+", " ");
}
