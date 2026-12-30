using System.Text.RegularExpressions;

namespace Campuchia;

public sealed partial class Receiving
{
    public IResult Accept(string environment, IHeaderDictionary headers, byte[] body)
    {
        using var connection = database.Open();

        using var tx = connection.BeginTransaction(deferred: false);

        var email = google.AllowedEmail;

        var owners = tx.Query("SELECT AccountId FROM Accounts WHERE Provider='Google' AND Email=@p0 COLLATE NOCASE",
            r => r.GetInt64(0), Db(email));

        if (owners.Count != 1)
            return RejectWebhook(environment, "owner_unavailable");

        var owner = owners[0];

        if (Settings(tx, owner).Environment != environment)
            return RejectWebhook(environment, "environment_inactive");

        var target = delivery.Target(environment);

        if (target.Url is null)
            return RejectWebhook(environment, "callback_target_unconfigured");

        var profile = ReadProfile(tx, owner, environment);

        var secret = keys.Open(owner, environment, "webhook", profile.Secret);

        if (secret is null)
            return RejectWebhook(environment, "webhook_secret_missing");

        if (ReceivingWebhook.AuthenticationFailure(headers, body, secret, Now) is { } failure)
            return RejectWebhook(environment, failure);

        var notification = ReceivingWebhook.Parse(body);

        var memo = notification.Content?.Trim();

        var check = Checks(tx, owner, environment).GetValueOrDefault("webhook");

        if (notification.Id > 0 && tx.Number("""
            SELECT 1 FROM WebhookProbes WHERE Environment=@p0 AND SePayId=@p1
            UNION ALL SELECT 1 FROM BankReceipts WHERE Environment=@p0 AND WebhookTransactionId=@p1 LIMIT 1
            """, environment, notification.Id) is not null)
            return Results.Ok(new { success = true });

        var changed = false;

        if (check is { State: "pending" } && check.Target == target.Identity &&
            notification is { Id: > 0, Direction: "in", Amount: > 0 } &&
            (environment == "live" || notification.Amount == 1000) && notification.Number == profile.Number &&
            string.Equals(notification.Bank, "TPBank", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrEmpty(memo) && (string.IsNullOrWhiteSpace(notification.Code) || notification.Code == memo))
        {
            var accepted = tx.Number("""
                UPDATE OR IGNORE WebhookProbes SET SePayId=@p2, ReceivedAt=@p3
                WHERE AttemptId=@p0 AND Code=@p1 AND Deadline>@p3 AND SePayId IS NULL RETURNING 1
                """, check.AttemptId, memo, notification.Id, Now);

            changed = accepted == 1;

            if (changed)
                tx.Execute("""
                    UPDATE ReceivingChecks SET State='passed',FinishedAt=@p1 WHERE AttemptId=@p0
                    """, check.AttemptId, Now);
        }

        if (changed)
            CommitAndNotify(tx, owner);
        else
        {
            var payment = new BankObservation(notification.Id, null, notification.Bank, notification.Number,
                notification.Direction, notification.Amount, notification.Content,
                notification.Reference, notification.Date, !string.IsNullOrWhiteSpace(notification.SubAccount));

            if (notification.Id <= 0 || notification.Amount <= 0 || notification.Direction is not ("in" or "out") ||
                string.IsNullOrWhiteSpace(notification.Bank) || string.IsNullOrWhiteSpace(notification.Number) || payment.BookingTime is null)
                return Diagnostic(notification.Code) || Diagnostic(notification.Content)
                    ? Results.Ok(new { success = true }) : Results.BadRequest();

            var (_, eventId) = events.ApplyBankPayment(tx, owner, environment, payment);

            tx.Commit();

            if (eventId is long id)
                updates.Notify(id);
        }

        return Results.Ok(new { success = true });
    }


    private static bool Diagnostic(string? text) => text is not null &&
        Regex.IsMatch(text, @"CPC[A-Z0-9]{4}000[A-Z0-9]{2}",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private IResult RejectWebhook(string environment, string reason)
    {
        logger.LogWarning("SePay webhook returned HTTP 401 in {Environment}. Reason {Reason}.", environment, reason);

        return Results.Unauthorized();
    }
}
