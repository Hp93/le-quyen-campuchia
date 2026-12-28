using Microsoft.Data.Sqlite;

namespace Campuchia;

internal sealed record QrDestination(long Version, string AccountNumber, string Beneficiary, string BankAccountUuid, string Environment);

public sealed class ReceivingReadiness(IConfiguration configuration, IWebHostEnvironment hosting, ReceivingKeys keys)
{
    internal QrDestination? ForEvent(SqliteTransaction tx, long eventId)
    {
        var email = configuration["Google:AllowedEmail"]?.Trim();

        if (string.IsNullOrEmpty(email))
            return null;

        var profile = tx.Query("""
            SELECT s.AccountId,s.Revision,s.DestinationVersion,p.AccountNumber,p.Beneficiary,p.ApiToken,p.WebhookSecret,p.BankAccountUuid,s.Environment
            FROM Events e JOIN ReceivingSettings s ON s.AccountId=e.AccountId
            JOIN ReceivingProfiles p ON p.AccountId=s.AccountId AND p.Environment=s.Environment
            WHERE e.EventId=@p0 AND s.DestinationVersion>0
              AND p.BankAccountUuid IS NOT NULL AND p.AccountNumber IS NOT NULL AND p.Beneficiary IS NOT NULL
              AND s.AccountId=(SELECT CASE WHEN COUNT(*)=1 THEN MAX(AccountId) END FROM Accounts
                               WHERE Provider='Google' AND Email=@p1 COLLATE NOCASE)
            """, r => (Owner: r.GetInt64(0), Revision: r.GetInt64(1),
                Destination: new QrDestination(r.GetInt64(2), r.GetString(3), r.GetString(4), r.GetString(7), r.GetString(8)),
                Token: r.IsDBNull(5) ? null : (byte[])r[5], Secret: r.IsDBNull(6) ? null : (byte[])r[6]),
            eventId, email).SingleOrDefault();

        if (profile.Destination is null)
            return null;

        var environment = profile.Destination.Environment;

        return Passes(tx, profile.Owner, environment, profile.Revision,
            keys.IsReadable(profile.Owner, environment, "api", profile.Token),
            keys.IsReadable(profile.Owner, environment, "webhook", profile.Secret),
            Receiving.Target(configuration, hosting, environment).Identity) ? profile.Destination : null;
    }

    internal static bool Passes(SqliteTransaction tx, long owner, string mode, long revision,
        bool apiReadable, bool webhookReadable, string? target)
    {
        if (!apiReadable || !webhookReadable || target is null)
            return false;

        return tx.Number("""
            SELECT COUNT(*) FROM ReceivingChecks c JOIN ReceivingProfiles p USING (AccountId,Environment)
            WHERE c.AccountId=@p0 AND c.Environment=@p1 AND c.Revision=@p2 AND c.State='passed'
              AND p.AccountNumber IS NOT NULL AND p.Beneficiary IS NOT NULL
              AND (c.Kind<>'webhook' OR c.Target=@p3)
            """, owner, mode, revision, target) == 3;
    }
}
