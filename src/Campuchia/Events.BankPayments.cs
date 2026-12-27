using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Campuchia;

internal sealed record BankObservation(long? WebhookId, string? ApiId, string? Bank, string? Number, string? Direction,
    long Amount, string? Code, string? Content, string? Reference, string? Date, bool VirtualAccount)
{
    internal DateTimeOffset? BookingTime => DateTime.TryParseExact(Date, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
        DateTimeStyles.None, out var date) ? new DateTimeOffset(date, TimeSpan.FromHours(7)) : null;
}

internal enum BankDecision { Ignored, Credited, Review }

public sealed partial class Events
{
    internal (BankDecision Decision, long? EventId) ApplyBankPayment(SqliteTransaction tx, long owner, string environment,
        BankObservation payment, long? runId = null)
    {
        if (payment.Direction != "in" || payment.VirtualAccount || payment.Amount <= 0 ||
            !string.Equals(payment.Bank, "TPBank", StringComparison.OrdinalIgnoreCase) ||
            payment.BookingTime is not { } booked || !PaymentReference(payment))
            return (BankDecision.Ignored, null);

        var request = tx.Query("""
            SELECT q.RequestId,q.EventId,q.MemberId,q.Amount,q.IssuedAt,q.CloseReason,q.DestinationVersion,q.BankAccountUuid
            FROM PaymentRequests q JOIN Events e USING(EventId)
            JOIN Members m ON m.EventId=q.EventId AND m.MemberId=q.MemberId
            JOIN ReceivingSettings s ON s.AccountId=e.AccountId
            JOIN ReceivingProfiles p ON p.AccountId=s.AccountId AND p.Environment=s.Environment
            WHERE q.Reference=@p0 AND e.AccountId=@p1 AND e.CompletedAt IS NULL AND e.ShareStatus<>'draft'
                AND e.CollectionCycle=q.CollectionCycle AND m.Archived=0 AND s.Environment=@p3 AND q.Environment=@p3
                AND q.AccountNumber=@p2 AND p.AccountNumber=@p2 AND p.BankAccountUuid=q.BankAccountUuid
                AND (q.CloseReason IS NULL OR q.CloseReason IN ('balance_changed','destination_changed'))
            """, row => (Id: row.GetInt64(0), Event: row.GetInt64(1), Member: row.GetInt64(2), Amount: row.GetInt64(3),
                Issued: row.GetString(4), Closed: !row.IsDBNull(5), Version: row.GetInt64(6)), payment.Code!, owner,
                (object?)payment.Number ?? DBNull.Value, environment).SingleOrDefault();

        if (request.Id == 0 || booked.ToUnixTimeSeconds() <
            DateTimeOffset.Parse(request.Issued, CultureInfo.InvariantCulture).ToUnixTimeSeconds())
            return (BankDecision.Ignored, null);

        var draft = Load(tx, owner, request.Event)!;

        var view = View(tx, draft, includeLines: false);

        var member = view.Members.Single(row => row.Code == PaymentMemberCode(tx, request.Event, request.Member));

        var dues = ReadDues(tx, draft.Id, "MemberId=@p1 AND PaymentEntryId IS NULL AND SupersededAt IS NULL", request.Member);

        var amount = dues.Sum(line => line.Amount);

        if (member.Status != "due" || amount <= 0 || payment.Amount > amount || payment.Amount > request.Amount)
            return (BankDecision.Ignored, null);

        VerifyDues(tx, draft);

        if (!request.Closed && (amount != request.Amount ||
            tx.Number("SELECT DestinationVersion FROM ReceivingSettings WHERE AccountId=@p0", owner) != request.Version))
            throw new InvalidOperationException("Open request disagrees with current dues or destination.");

        var decision = request.Closed ? "retired" : payment.Amount < amount ? "underpaid" : "credited";

        if (decision == "credited" && view.Members.Sum(row => row.NetRepaidVnd ?? 0) > MaxExactAmount - amount)
            return (BankDecision.Ignored, null);

        var now = Database.Timestamp(utcClock.GetUtcNow().UtcDateTime);

        var paidAt = Database.Timestamp(booked.UtcDateTime);

        var reference = payment.Reference?.Trim();

        var receipt = tx.Number("""
            INSERT INTO BankReceipts (RequestId,Environment,WebhookTransactionId,ApiTransactionId,Amount,PaidAt,
                ReceivedAt,ReferenceCode,Decision,RunId)
            VALUES (@p0,@p9,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8)
            ON CONFLICT DO NOTHING RETURNING ReceiptId
            """, request.Id, (object?)payment.WebhookId ?? DBNull.Value, (object?)payment.ApiId ?? DBNull.Value,
                payment.Amount, paidAt, now, reference is { Length: > 0 and <= 60 } && !reference.Any(char.IsControl)
                    ? reference : DBNull.Value, decision, (object?)runId ?? DBNull.Value, environment);

        if (receipt is null)
            return (BankDecision.Ignored, null);

        if (decision == "credited")
        {
            var closed = tx.Number("""
                UPDATE PaymentRequests SET ClosedAt=@p0, CloseReason='paid' WHERE RequestId=@p1
                    AND ClosedAt IS NULL AND Amount=@p2 RETURNING RequestId
                """, now, request.Id, amount);

            if (closed != request.Id)
                throw new InvalidOperationException("The payment request could not be closed.");

            WritePayment(tx, draft, null, new(request.Member, amount, "sepay", paidAt, null),
                "SePay · Tự động", null, dues, request.Id);

            return (BankDecision.Credited, draft.Id);
        }

        CloseInvalidRequests(tx, draft, View(tx, draft, includeLines: false));

        tx.Execute("UPDATE Events SET Revision=Revision+1, UpdatedAt=@p0 WHERE EventId=@p1", now, draft.Id);

        return (BankDecision.Review, draft.Id);
    }


    private static bool PaymentReference(BankObservation payment) =>
        payment.Code is { Length: 12 } code && code.StartsWith("CPC", StringComparison.Ordinal) &&
        code.All(char.IsAsciiLetterOrDigit) && code == code.ToUpperInvariant() &&
        payment.Content is { } content &&
        Regex.Matches(content, @"(?<![\p{L}\p{N}])CPC[A-Z0-9]{9}(?![\p{L}\p{N}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
            is { Count: 1 } matches && matches[0].Value == code;
}
