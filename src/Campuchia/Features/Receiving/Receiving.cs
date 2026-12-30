using System.Text;
using Microsoft.Data.Sqlite;
using QRCoder;

namespace Campuchia;

public sealed partial class Receiving(Database database, ReceivingKeys keys, SePay sePay,
    GoogleSettings google, WebhookDelivery delivery, TimeProvider clock, ILogger<Receiving> logger, ShareUpdates updates,
    Events events, ReconciliationWake reconciliation)
{
    private static readonly string[] Modes = ["test", "live"];


    private long Now => clock.GetUtcNow().ToUnixTimeSeconds();


    #region Receiving settings

    public IResult Get(long owner)
    {
        using var connection = database.Open();

        using var tx = connection.BeginTransaction(deferred: false);

        var settings = Settings(tx, owner);

        var target = delivery.Target(settings.Environment);

        tx.Execute("""
            DELETE FROM ReceivingChecks WHERE AccountId=@p0 AND Environment=@p1 AND Kind='webhook' AND Target IS NOT @p2
            """, owner, settings.Environment, Db(target.Identity));

        var snapshot = Snapshot(tx, owner);

        tx.Commit();

        return Results.Ok(snapshot);
    }

    public IResult Reveal(long owner, ReceivingRequest request)
    {
        using var connection = database.Open();

        using var tx = connection.BeginTransaction(deferred: true);

        return Guard(tx, owner, request) ?? Results.Ok(new { accountNumber = RequireRecipient(ReadProfile(tx, owner, request.Environment)).Number });
    }

    public IResult Sample(long owner, ReceivingRequest request)
    {
        using var connection = database.Open();

        using var tx = connection.BeginTransaction(deferred: true);

        if (Guard(tx, owner, request) is { } conflict)
            return conflict;

        var profile = RequireRecipient(ReadProfile(tx, owner, request.Environment));

        if (Checks(tx, owner, request.Environment).GetValueOrDefault("recipient")?.State is not ("passed" or "awaiting_confirmation"))
            return Conflict(tx, owner);

        using var data = QRCodeGenerator.GenerateQrCode($"QR mẫu · Không chuyển tiền\nTPBank\n{profile.Beneficiary}\n•••• {profile.Number![^4..]}",
            QRCodeGenerator.ECCLevel.M, forceUtf8: true);

        using var qr = new PngByteQRCode(data);

        return Results.Ok(new { png = Convert.ToBase64String(qr.GetGraphic(6)) });
    }

    public IResult Save(long owner, ReceivingRequest request, RecipientEdit? recipient, CredentialEdit? credentials)
    {
        using var connection = database.Open();

        using var tx = connection.BeginTransaction(deferred: false);

        if (Guard(tx, owner, request, credentials is not null) is { } conflict)
            return conflict;

        var saved = Settings(tx, owner);

        var profile = ReadProfile(tx, owner, request.Environment);

        var destinationChanged = request.Environment != saved.Environment;

        var tokenChanged = false;

        var secretChanged = false;

        if (recipient is not null)
        {
            var name = recipient.Beneficiary?.Trim().Normalize();

            var number = recipient.AccountNumber ?? profile.Number;

            if (name is null || name.EnumerateRunes().Count() is < 1 or > 60 || name.Any(char.IsControl))
                throw new BillError("beneficiary", "invalid_beneficiary");

            if (number is null || number.Length is < 6 or > 20 || number.Any(c => c is < '0' or > '9'))
                throw new BillError("accountNumber", "invalid_account_number");

            destinationChanged = name != profile.Beneficiary || number != profile.Number;

            profile = profile with { Beneficiary = name, Number = number };
        }

        if (credentials is not null)
        {
            var token = ValidateSecret(credentials.ApiToken, "apiToken");

            var secret = ValidateSecret(credentials.WebhookSecret, "webhookSecret");

            if (token is not null || secret is not null)
                CheckReuse(tx, owner, profile, token, secret);

            tokenChanged = token is not null;

            secretChanged = secret is not null;

            profile = profile with
            {
                Token = token is null ? profile.Token : keys.Protect(owner, profile.Environment, "api", token),
                Secret = secret is null ? profile.Secret : keys.Protect(owner, profile.Environment, "webhook", secret)
            };
        }

        if (destinationChanged || tokenChanged || secretChanged)
        {
            var revision = saved.Revision + 1;

            tx.Execute("""
                INSERT INTO ReceivingSettings VALUES (@p0,@p1,@p2,@p3,@p4)
                ON CONFLICT(AccountId) DO UPDATE SET Environment=excluded.Environment, Revision=excluded.Revision,
                    DestinationVersion=excluded.DestinationVersion, UpdatedAt=excluded.UpdatedAt
                """, owner, profile.Environment, revision, saved.DestinationVersion + (destinationChanged ? 1 : 0),
                Database.Timestamp(clock.GetUtcNow().UtcDateTime));

            tx.Execute("""
                INSERT INTO ReceivingProfiles (AccountId,Environment,Beneficiary,AccountNumber,ApiToken,WebhookSecret) VALUES (@p0,@p1,@p2,@p3,@p4,@p5)
                ON CONFLICT(AccountId,Environment) DO UPDATE SET Beneficiary=excluded.Beneficiary,
                    AccountNumber=excluded.AccountNumber, ApiToken=excluded.ApiToken, WebhookSecret=excluded.WebhookSecret
                """, owner, profile.Environment, Db(profile.Beneficiary), Db(profile.Number), Db(profile.Token), Db(profile.Secret));

            tx.Execute("""
                DELETE FROM ReceivingChecks WHERE AccountId=@p0 AND
                    (State IN ('pending','awaiting_confirmation') OR (Environment=@p1 AND
                    (@p2 OR (@p3 AND Kind IN ('recipient','api')) OR (@p4 AND Kind='webhook'))))
                """, owner, profile.Environment, destinationChanged, tokenChanged, secretChanged);

            if (destinationChanged)
                tx.Execute("UPDATE ReceivingProfiles SET BankAccountUuid=NULL WHERE AccountId=@p0 AND Environment=@p1",
                    owner, profile.Environment);

            tx.Execute("UPDATE ReceivingChecks SET Revision=@p2 WHERE AccountId=@p0 AND Environment=@p1",
                owner, profile.Environment, revision);
        }

        if (destinationChanged)
            tx.Execute("""
                UPDATE PaymentRequests SET ClosedAt=@p1, CloseReason='destination_changed'
                WHERE ClosedAt IS NULL AND EventId IN (SELECT EventId FROM Events WHERE AccountId=@p0)
                """, owner, Database.Timestamp(clock.GetUtcNow().UtcDateTime));

        var snapshot = Snapshot(tx, owner);

        CommitAndNotify(tx, owner);

        return Results.Ok(snapshot);
    }

    #endregion


    #region Profile and verification state

    private void CommitAndNotify(SqliteTransaction tx, long owner)
    {
        var ids = tx.Query("SELECT EventId FROM Events WHERE AccountId=@p0 AND ShareStatus='on'",
            row => row.GetInt64(0), owner);

        tx.Commit();

        foreach (var id in ids)
            updates.Notify(id);
    }

    private object Snapshot(SqliteTransaction tx, long owner)
    {
        var settings = Settings(tx, owner);

        var profile = ReadProfile(tx, owner, settings.Environment);

        var checks = Checks(tx, owner, profile.Environment);

        var target = delivery.Target(profile.Environment);

        var tokenReadable = keys.IsReadable(owner, profile.Environment, "api", profile.Token);

        var secretReadable = keys.IsReadable(owner, profile.Environment, "webhook", profile.Secret);

        var lookupPrerequisite = profile.Number is null ? "recipient_required" : profile.Token is null ? "token_required" :
            !tokenReadable ? "key_unavailable" : null;

        var recipient = View("recipient", lookupPrerequisite);

        var api = View("api", lookupPrerequisite);

        var webhook = View("webhook", profile.Secret is null ? "secret_required" : !secretReadable ? "key_unavailable" :
            target.Url is null ? "target_required" : null);

        return new
        {
            settings.Revision,
            settings.Environment,
            bank = "TPBank",
            profile.Beneficiary,
            lastFour = profile.Number?[^4..],
            modes = Modes.ToDictionary(mode => mode, mode =>
            {
                var saved = ReadProfile(tx, owner, mode);

                var destination = delivery.Target(mode);

                return new { hasApiToken = saved.Token is not null, hasWebhookSecret = saved.Secret is not null,
                    callbackUrl = destination.Url, deliveryMode = destination.Mode };
            }),
            recipient,
            api,
            webhook,
            reconciliation = tx.Query("""
                SELECT Status,LookbackHours,Truncated,FailureReason,
                    (SELECT max(PeriodTo) FROM ReconciliationRuns s WHERE s.AccountId=r.AccountId
                        AND s.Environment=r.Environment AND s.BankAccountUuid=r.BankAccountUuid AND s.Status='succeeded')
                FROM ReconciliationRuns r JOIN ReceivingProfiles p USING (AccountId,Environment)
                WHERE r.AccountId=@p0 AND r.Environment=@p1 AND r.BankAccountUuid IS p.BankAccountUuid
                ORDER BY r.RunId DESC LIMIT 1
                """, row => new { status = row.GetString(0), hours = row.GetInt32(1), truncated = row.GetBoolean(2),
                    reason = row.IsDBNull(3) ? null : row.GetString(3), checkedThrough = row.IsDBNull(4) ? null : row.GetString(4) },
                    owner, settings.Environment).SingleOrDefault(),
            verified = ReceivingReadiness.Passes(tx, owner, settings.Environment, settings.Revision,
                tokenReadable, secretReadable, target.Identity)
        };

        CheckView View(string kind, string? missing)
        {
            if (missing is not null)
                return new("unconfigured", missing);

            if (!checks.TryGetValue(kind, out var check) || kind == "webhook" && check.Target != target.Identity)
                return new("unchecked");

            var code = kind == "webhook" && check.State == "pending"
                ? tx.Query("SELECT Code FROM WebhookProbes WHERE AttemptId=@p0", r => r.GetString(0), check.AttemptId).SingleOrDefault()
                : null;

            return new(check.State, check.Reason, check.AttemptId, Instant(check.StartedAt),
                check.FinishedAt is long finished ? Instant(finished) : null, check.Evidence, code,
                code is null ? null : Instant(check.Deadline),
                check.Reason == "rate_limited" ? Instant(check.Deadline) : null);
        }
    }

    private Dictionary<string, Check> Checks(SqliteTransaction tx, long owner, string mode) =>
        tx.Query("""
            SELECT Kind,AttemptId,State,Reason,Evidence,Target,StartedAt,Deadline,FinishedAt
            FROM ReceivingChecks WHERE AccountId=@p0 AND Environment=@p1
            """, r => new Check(r.GetString(0), r.GetString(1), r.GetString(2), Str(r, 3), Str(r, 4),
            Str(r, 5), r.GetInt64(6), r.GetInt64(7), r.IsDBNull(8) ? null : r.GetInt64(8)), owner, mode)
            .Select(c => c.State == "pending" && c.Deadline <= Now
                ? c with { State = "expired", FinishedAt = c.Deadline, Reason = c.Kind == "webhook" ? "delivery_timeout" : "provider_unavailable" }
                : c).ToDictionary(c => c.Kind);

    private void CheckReuse(SqliteTransaction tx, long owner, Profile profile, string? token, string? secret)
    {
        foreach (var mode in Modes)
        {
            var saved = ReadProfile(tx, owner, mode);

            var oldToken = keys.TryOpen(owner, mode, "api", saved.Token);

            var oldSecret = keys.TryOpen(owner, mode, "webhook", saved.Secret);

            if (token is not null && (token == (mode == profile.Environment ? secret ?? oldSecret : oldSecret) ||
                mode != profile.Environment && token == oldToken))
                throw new BillError("apiToken", "credential_reused");

            if (secret is not null && (secret == (mode == profile.Environment ? token ?? oldToken : oldToken) ||
                mode != profile.Environment && secret == oldSecret))
                throw new BillError("webhookSecret", "credential_reused");
        }
    }

    private IResult? Guard(SqliteTransaction tx, long owner, ReceivingRequest request, bool switchMode = false)
    {
        if (!Modes.Contains(request.Environment))
            throw new BillError("environment", "invalid_environment");

        var settings = Settings(tx, owner);

        return settings.Revision != request.Revision || !switchMode && settings.Environment != request.Environment
            ? Conflict(tx, owner) : null;
    }

    private IResult Conflict(SqliteTransaction tx, long owner) =>
        Results.Conflict(new { code = "receiving_conflict", settings = Snapshot(tx, owner) });

    private static void ClearPass(SqliteTransaction tx, long owner, string mode, string kind) =>
        tx.Execute("DELETE FROM ReceivingChecks WHERE AccountId=@p0 AND Environment=@p1 AND Kind=@p2 AND State IN ('passed','awaiting_confirmation')",
            owner, mode, kind);

    private static Profile RequireRecipient(Profile profile) => profile.Number is null
        ? throw new BillError("accountNumber", "recipient_required") : profile;

    private static Setting Settings(SqliteTransaction tx, long owner) =>
        tx.Query("SELECT Environment,Revision,DestinationVersion FROM ReceivingSettings WHERE AccountId=@p0",
            r => new Setting(r.GetString(0), r.GetInt64(1), r.GetInt64(2)), owner).SingleOrDefault() ?? new("test", 0, 0);

    private static Profile ReadProfile(SqliteTransaction tx, long owner, string mode) =>
        tx.Query("SELECT Beneficiary,AccountNumber,ApiToken,WebhookSecret FROM ReceivingProfiles WHERE AccountId=@p0 AND Environment=@p1",
            r => new Profile(mode, Str(r, 0), Str(r, 1), Bytes(r, 2), Bytes(r, 3)), owner, mode).SingleOrDefault()
            ?? new(mode, null, null, null, null);

    private static string? ValidateSecret(string? value, string path)
    {
        if (string.IsNullOrEmpty(value))
            return null;

        if (value.Any(char.IsControl) || value != value.Trim() || Encoding.UTF8.GetByteCount(value) > 4096 ||
            path == "apiToken" && value.Any(c => c is < '!' or > '~'))
            throw new BillError(path, "invalid_credential");

        return value;
    }

    #endregion


    #region Stored values

    private static DateTimeOffset Instant(long unix) => DateTimeOffset.FromUnixTimeSeconds(unix);

    private static object Db(object? value) => value ?? DBNull.Value;

    private static string? Str(SqliteDataReader r, int col) => r.IsDBNull(col) ? null : r.GetString(col);

    private static byte[]? Bytes(SqliteDataReader r, int col) => r.IsDBNull(col) ? null : (byte[])r[col];


    private sealed record Setting(string Environment, long Revision, long DestinationVersion);

    private sealed record Profile(string Environment, string? Beneficiary, string? Number, byte[]? Token, byte[]? Secret);

    private sealed record Check(string Kind, string AttemptId, string State, string? Reason, string? Evidence,
        string? Target, long StartedAt, long Deadline, long? FinishedAt);

    private sealed record CheckView(string State, string? Reason = null, string? AttemptId = null,
        DateTimeOffset? StartedAt = null, DateTimeOffset? FinishedAt = null, string? Evidence = null,
        string? Code = null, DateTimeOffset? ExpiresAt = null, DateTimeOffset? RetryAfter = null);

    #endregion
}
