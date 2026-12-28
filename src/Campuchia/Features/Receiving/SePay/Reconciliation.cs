using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Campuchia;

internal sealed class ReconciliationOptions
{
    public ReconciliationOptions(IConfiguration configuration)
    {
        var interval = configuration["SePay:ReconciliationIntervalMinutes"];

        var minutes = interval is null ? 480 : int.TryParse(interval, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            && parsed is > 0 and <= (int)(uint.MaxValue / 60_000) ? parsed : throw new InvalidOperationException("Invalid SePay reconciliation interval.");

        Interval = TimeSpan.FromMinutes(minutes);

        var lookback = configuration["SePay:ReconciliationLookbackHours"];

        LookbackHours = lookback is null ? 48 : int.TryParse(lookback, NumberStyles.None, CultureInfo.InvariantCulture, out var hours)
            && hours is > 0 and <= 876000 ? hours : throw new InvalidOperationException("Invalid SePay reconciliation lookback.");
    }

    public TimeSpan Interval { get; }
    public int LookbackHours { get; }
}

public sealed class ReconciliationWake
{
    private readonly SemaphoreSlim ready = new(0, 1);

    public void Signal()
    {
        lock (ready)
        {
            if (ready.CurrentCount == 0)
                ready.Release();
        }
    }

    internal async Task<bool> Wait(TimeSpan interval, TimeProvider clock, CancellationToken cancellation)
    {
        using var timeout = new CancellationTokenSource(interval, clock);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, cancellation);

        try
        {
            await ready.WaitAsync(linked.Token);

            return true;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellation.IsCancellationRequested)
        {
            return false;
        }
    }
}

internal sealed class Reconciliation(Database database, IConfiguration configuration, TimeProvider clock, SePay provider,
    Events events, ShareUpdates updates, ReceivingKeys keys, ReconciliationWake wake,
    ReconciliationOptions options, ILogger<Reconciliation> logger) : BackgroundService
{
    private sealed record Profile(long Owner, long Revision, string? Uuid, byte[]? Token, string Environment, bool Active);

    private sealed record Scan(long Id, Profile Profile, string Token, DateTimeOffset From, DateTimeOffset To);


    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();

        var trigger = "startup";

        var interrupted = false;

        while (!stoppingToken.IsCancellationRequested)
        {
            (TimeSpan Delay, bool Retry) next;

            try
            {
                if (!interrupted)
                {
                    using var connection = database.Open();

                    using var tx = connection.BeginTransaction(deferred: false);

                    tx.Execute("""
                        UPDATE ReconciliationRuns SET Status='interrupted',CompletedAt=@p0,FailureReason='restart'
                        WHERE Status='running'
                        """, Stamp(clock.GetUtcNow()));

                    tx.Commit();

                    interrupted = true;
                }

                next = await Check(trigger, stoppingToken);
            }
            catch (SqliteException)
            {
                logger.LogWarning("SePay reconciliation database unavailable.");

                next = (TimeSpan.FromMinutes(1), true);
            }

            trigger = await wake.Wait(next.Delay, clock, stoppingToken) ? "verified"
                : next.Retry ? "retry" : "scheduled";
        }
    }


    private async Task<(TimeSpan Delay, bool Retry)> Check(string trigger, CancellationToken cancellation)
    {
        var scan = Start(trigger);

        if (scan is null)
            return (options.Interval, false);

        string? error = null;

        DateTimeOffset? retry = null;

        try
        {
            for (var page = 1; ; page++)
            {
                cancellation.ThrowIfCancellationRequested();

                var batch = await provider.ReadTransactions(scan.Profile.Environment, scan.Token, scan.Profile.Uuid!, scan.From, scan.To, page, cancellation);

                if (batch.Error is not null)
                {
                    error = batch.Error;

                    retry = batch.RetryAt;

                    break;
                }

                foreach (var row in batch.Rows)
                    Apply(scan, row);

                if (!batch.More)
                    break;

                await Task.Delay(TimeSpan.FromMilliseconds(500), cancellation);
            }
        }
        catch (Exception fault) when (fault is not OutOfMemoryException and not StackOverflowException)
        {
            error = cancellation.IsCancellationRequested ? "shutdown" :
                fault is InvalidOperationException && fault.Message == "profile_changed" ? "profile_changed" : "scan_failed";
        }

        Finish(scan, error);

        if (retry is { } retryAt && retryAt > clock.GetUtcNow())
            return (retryAt - clock.GetUtcNow(), true);

        return error is "scan_failed" or "provider_unavailable" or "rate_limited"
            ? (TimeSpan.FromSeconds(60 + Random.Shared.Next(0, 16)), true) : (options.Interval, false);
    }

    private Scan? Start(string trigger)
    {
        using var connection = database.Open();

        using var tx = connection.BeginTransaction(deferred: false);

        var profile = Current(tx);

        if (profile is null)
            return null;

        var end = DateTimeOffset.FromUnixTimeSeconds(clock.GetUtcNow().ToUnixTimeSeconds());

        var cutoff = end.AddHours(-options.LookbackHours);

        var earliest = profile.Active && profile.Uuid is not null ? tx.Query("""
            SELECT min(q.IssuedAt) FROM PaymentRequests q JOIN Events e USING (EventId)
            WHERE e.AccountId=@p0 AND e.CompletedAt IS NULL
              AND q.BankAccountUuid=@p1 AND q.Environment=@p2 AND (q.ClosedAt IS NULL OR q.CloseReason IN ('balance_changed','destination_changed'))
              AND NOT EXISTS (SELECT 1 FROM BankReceipts b WHERE b.RequestId=q.RequestId)
              AND EXISTS (SELECT 1 FROM Members m JOIN MemberDues d ON d.MemberId=m.MemberId AND d.EventId=m.EventId
                  WHERE m.MemberId=q.MemberId AND m.Archived=0 AND d.PaymentEntryId IS NULL AND d.SupersededAt IS NULL
                  GROUP BY d.MemberId HAVING sum(d.Amount)>0)
              AND NOT EXISTS (SELECT 1 FROM BankReceipts b JOIN PaymentRequests h USING (RequestId)
                  WHERE h.EventId=q.EventId AND h.MemberId=q.MemberId AND b.Decision IN ('retired','underpaid'))
            """, row => row.IsDBNull(0) ? null : row.GetString(0), profile.Owner, profile.Uuid, profile.Environment).Single() : null;

        var checkpoint = profile.Uuid is null ? null : tx.Query("""
            SELECT PeriodTo FROM ReconciliationRuns WHERE AccountId=@p0 AND Environment=@p2
                AND BankAccountUuid=@p1 AND Status='succeeded' ORDER BY PeriodTo DESC LIMIT 1
            """, row => row.GetString(0), profile.Owner, profile.Uuid, profile.Environment).SingleOrDefault();

        var token = keys.TryOpen(profile.Owner, profile.Environment, "api", profile.Token);

        var first = earliest is null ? end : DateTimeOffset.FromUnixTimeSeconds(Parse(earliest).ToUnixTimeSeconds());

        var last = checkpoint is null ? first : Parse(checkpoint);

        var requested = Later(first, last);

        var start = Later(cutoff, checkpoint is null ? first : Later(first, last.AddMinutes(-15)));

        var skip = !profile.Active ? "environment_inactive" : profile.Uuid is null || token is null ? "account_unavailable"
            : earliest is null ? "no_eligible_requests" : last > end || start > end ? "clock_skew" : null;

        var id = tx.Number("""
            INSERT INTO ReconciliationRuns(AccountId,Environment,BankAccountUuid,Trigger,StartedAt,CompletedAt,
                PeriodFrom,PeriodTo,LookbackHours,Truncated,Status,FailureReason)
            VALUES (@p0,@p11,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,@p10)
            ON CONFLICT DO NOTHING RETURNING RunId
            """, profile.Owner, (object?)profile.Uuid ?? DBNull.Value, trigger, Stamp(clock.GetUtcNow()),
                skip is null ? DBNull.Value : Stamp(clock.GetUtcNow()), skip is null ? Stamp(start) : DBNull.Value,
                skip is null ? Stamp(end) : DBNull.Value, options.LookbackHours, skip is null && requested < cutoff,
                skip is null ? "running" : "skipped", (object?)skip ?? DBNull.Value, profile.Environment);

        tx.Commit();

        return id is not null && skip is null ? new(id.Value, profile, token!, start, end) : null;
    }

    private void Apply(Scan scan, ApiObservation row)
    {
        using var connection = database.Open();

        using var tx = connection.BeginTransaction(deferred: false);

        EnsureCurrent(tx, scan);

        var (decision, eventId) = row.AccountUuid == scan.Profile.Uuid &&
            row.Payment.BookingTime is { } time && time >= scan.From && time <= scan.To
            ? events.ApplyBankPayment(tx, scan.Profile.Owner, scan.Profile.Environment, row.Payment, scan.Id) : (BankDecision.Ignored, null);

        tx.Execute("""
            UPDATE ReconciliationRuns SET TransactionsRetrieved=TransactionsRetrieved+1,
                PaymentsConfirmed=PaymentsConfirmed+@p0, ReviewsCreated=ReviewsCreated+@p1, TransactionsIgnored=TransactionsIgnored+@p2
            WHERE RunId=@p3 AND Status='running'
            """, decision == BankDecision.Credited, decision == BankDecision.Review, decision == BankDecision.Ignored, scan.Id);

        tx.Commit();

        if (eventId is long id)
            updates.Notify(id);
    }

    private void Finish(Scan scan, string? error)
    {
        using var connection = database.Open();

        using var tx = connection.BeginTransaction(deferred: false);

        if (error is null && !Matches(Current(tx), scan.Profile))
            error = "profile_changed";

        tx.Execute("""
            UPDATE ReconciliationRuns SET CompletedAt=@p0,Status=@p1,FailureReason=@p2 WHERE RunId=@p3 AND Status='running'
            """, Stamp(clock.GetUtcNow()), error is null ? "succeeded" : error == "shutdown" ? "interrupted" : "failed",
                (object?)error ?? DBNull.Value, scan.Id);

        tx.Commit();
    }

    private void EnsureCurrent(SqliteTransaction tx, Scan scan)
    {
        if (!Matches(Current(tx), scan.Profile))
            throw new InvalidOperationException("profile_changed");
    }

    private Profile? Current(SqliteTransaction tx) => tx.Query("""
        SELECT a.AccountId,s.Revision,p.BankAccountUuid,p.ApiToken,s.Environment,
               EXISTS (SELECT 1 FROM ReceivingChecks c WHERE c.AccountId=a.AccountId AND c.Environment=s.Environment
                  AND c.Kind='api' AND c.State='passed' AND c.Revision=s.Revision)
        FROM Accounts a JOIN ReceivingSettings s USING (AccountId)
        JOIN ReceivingProfiles p ON p.AccountId=a.AccountId AND p.Environment=s.Environment
        WHERE a.Provider='Google' AND a.Email=@p0 COLLATE NOCASE
          AND (SELECT count(*) FROM Accounts WHERE Provider='Google' AND Email=@p0 COLLATE NOCASE)=1
        """, row => new Profile(row.GetInt64(0), row.GetInt64(1), row.IsDBNull(2) ? null : row.GetString(2),
            row.IsDBNull(3) ? null : (byte[])row[3], row.GetString(4), row.GetBoolean(5)),
        (object?)configuration["Google:AllowedEmail"]?.Trim() ?? DBNull.Value).SingleOrDefault();

    private static bool Matches(Profile? current, Profile expected) =>
        current is { Active: true } && current.Owner == expected.Owner && current.Revision == expected.Revision &&
        current.Uuid == expected.Uuid && current.Environment == expected.Environment;

    private static DateTimeOffset Later(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    private static DateTimeOffset Parse(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);

    private static string Stamp(DateTimeOffset value) => Database.Timestamp(value.UtcDateTime);
}
