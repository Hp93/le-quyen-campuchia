using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Data.Sqlite;

namespace Campuchia;

public sealed partial class Events
{
    private const int MaxQrVersion = 1295;


    public async Task<IResult> PaymentQr(HttpContext context, string code, string memberCode, string operation)
    {
        var request = context.Request;

        var key = request.Headers["X-QR-Key"];

        if (operation == "download")
        {
            if (request.ContentLength is not (> 0 and <= 128) ||
                request.ContentType != "application/x-www-form-urlencoded")
                return Results.BadRequest();

            var form = await request.ReadFormAsync(context.RequestAborted);

            if (form.Count != 1)
                return Results.BadRequest();

            key = form["qrKey"];
        }
        else if (request.ContentLength is > 0 ||
            context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true &&
            await request.Body.ReadAsync(new byte[1], context.RequestAborted) != 0)
            return Results.BadRequest();

        var result = CheckQr(context, code, memberCode, operation, key);

        if (result.Error is not null)
            return result.Error;

        var payment = result.Payment!;

        if (operation == "open")
            return Results.Ok(payment);

        if (operation == "status")
            return Results.Ok(new { payment.QrKey, payment.Name });

        byte[] png;

        try
        {
            png = VietQr.Render(payment.AccountNumber, payment.Amount, payment.Reference, payment.Environment == "test");
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException)
        {
            logger.LogWarning("Unable to render a payment QR.");

            return Results.StatusCode(503);
        }

        var current = CheckQr(context, code, memberCode, operation, key);

        var filename = payment.Environment == "test" ? "campuchia-thu-nghiem.png" : "campuchia.png";

        return current.Error ?? Results.File(png, "image/png", operation == "download" ? filename : null);
    }


    private (QrPayment? Payment, IResult? Error) CheckQr(HttpContext context, string code, string memberCode,
        string operation, Microsoft.Extensions.Primitives.StringValues key)
    {
        using var connection = database.Open();

        using var tx = connection.BeginTransaction(deferred: operation != "open");

        if (FindShared(tx, code) is not long eventId)
            return (null, Results.NotFound());

        var draft = Load(tx, null, eventId)!;

        var sharing = SharingView(tx, draft, View(tx, draft, includeLines: false));

        if (sharing.Block is not null)
            return (null, Results.NotFound());

        if (draft.CompletedAt is not null)
            return (null, QrConflict("event_done"));

        var roster = draft.Bill.Members.SingleOrDefault(row => row.Code == memberCode);

        if (roster is null)
            return (null, Results.NotFound());

        var request = context.Request;

        var validKey = key.Count == 1 && key[0] is { Length: 64 } value && value.All(char.IsAsciiHexDigitUpper);

        if (!validKey || request.QueryString.HasValue)
        {
            logger.LogWarning("Payment QR returned HTTP 400. Key valid {ValidKey}, query present {HasQuery}.",
                validKey, request.QueryString.HasValue);

            return (null, Results.BadRequest(new { code = "invalid_request" }));
        }

        var site = request.Headers["Sec-Fetch-Site"].ToString();

        var origin = request.Headers.Origin.ToString();

        // The shared page's no-referrer policy sends Origin: null on form submissions.
        var localDownload = operation == "download" && site == "same-origin" && origin == "null";

        if (site is "cross-site" or "same-site" || !localDownload && origin.Length > 0 &&
            !string.Equals(origin, $"{request.Scheme}://{request.Host}", StringComparison.OrdinalIgnoreCase))
            return (null, Results.StatusCode(403));

        var member = sharing.View.Members.Single(row => row.Code == memberCode);

        var destination = sharing.Destination;

        if (destination is null || !EligibleBalance(member))
            return (null, QrConflict(member.Status is "paid" or "review" or "refund_due" ? member.Status : "unavailable"));

        var memberId = long.Parse(roster.Id, CultureInfo.InvariantCulture);

        var offer = Offer(tx, draft, memberId, member, destination);

        if (offer is null)
            return (null, QrConflict("unavailable"));

        if (offer.Payment.QrKey != key[0] || (!offer.Issued && operation != "open"))
            return (null, QrConflict("changed"));

        if (!offer.Issued)
            IssueRequest(tx, draft, memberId, offer, destination);

        tx.Commit();

        return (offer.Payment, null);
    }

    private void IssueRequest(SqliteTransaction tx, Draft draft, long memberId, QrOffer offer, QrDestination destination)
    {
        tx.Execute("""
            INSERT INTO PaymentRequests (EventId,MemberId,Version,Reference,Amount,Environment,
                DestinationVersion,Bank,AccountNumber,Beneficiary,IssuedAt,BankAccountUuid,CollectionCycle)
            VALUES (@p0,@p1,@p2,@p3,@p4,@p11,@p5,'TPBank',@p6,@p7,@p8,@p9,@p10)
            """, draft.Id, memberId, offer.Version, offer.Payment.Reference, offer.Payment.Amount, destination.Version,
            destination.AccountNumber, destination.Beneficiary, Database.Timestamp(utcClock.GetUtcNow().UtcDateTime),
            destination.BankAccountUuid, draft.CollectionCycle, destination.Environment);
    }

    private Draft WithSharingState(SqliteTransaction tx, Draft draft, FriendView view) =>
        draft with
        {
            QrWarnings = QrWarnings(tx, draft, view),
            SharingBlock = SharingView(tx, draft, view).Block
        };

    private (FriendView View, QrDestination? Destination, string? Block) SharingView(
        SqliteTransaction tx, Draft draft, FriendView view, bool issue = false)
    {
        if (draft.CompletedAt is not null || view.FriendsToPay == 0)
            return (view, null, null);

        if (qrReadiness.ForEvent(tx, draft.Id) is not { } destination)
            return (view, null, "sharing_qr_setup");

        var active = draft.Bill.Members.ToDictionary(row => row.Code);

        var pending = new List<(long MemberId, QrOffer Offer)>();

        var members = view.Members.Select(member =>
        {
            if (!EligibleBalance(member) || !active.TryGetValue(member.Code, out var roster))
                return member;

            var id = long.Parse(roster.Id, CultureInfo.InvariantCulture);

            var offer = Offer(tx, draft, id, member, destination);

            if (issue && offer is { Issued: false })
                pending.Add((id, offer));

            return member with
            {
                QrKey = offer?.Payment.QrKey,
                PaymentReference = issue || offer is { Issued: true } ? offer?.Payment.Reference : null
            };
        }).ToArray();

        if (members.Any(member => member.Status == "due" && member.QrKey is null))
            return (view, destination, "sharing_qr_unavailable");

        foreach (var request in pending)
            IssueRequest(tx, draft, request.MemberId, request.Offer, destination);

        return (view with { Members = members }, destination, null);
    }

    private QrOffer? Offer(SqliteTransaction tx, Draft draft, long memberId, FriendMember member, QrDestination destination)
    {
        var latest = tx.Query("""
            SELECT Version,Reference,Amount,DestinationVersion,AccountNumber,Beneficiary,ClosedAt,BankAccountUuid,Environment
            FROM PaymentRequests WHERE EventId=@p0 AND MemberId=@p1 ORDER BY Version DESC LIMIT 1
            """, row => new IssuedQr(row.GetInt32(0), row.GetString(1), row.GetInt64(2),
                new QrDestination(row.GetInt64(3), row.GetString(4), row.GetString(5), row.GetString(7), row.GetString(8)), row.IsDBNull(6)),
            draft.Id, memberId).SingleOrDefault();

        var issued = latest is { Open: true };

        var version = issued ? latest!.Version : (latest?.Version ?? 0) + 1;

        if (version > MaxQrVersion)
            return null;

        var reference = "CPC" + draft.Code + member.Code + ShortCode(version, 2);

        if (issued && (latest!.Amount != member.DueVnd || latest.Destination != destination || latest.Reference != reference))
        {
            logger.LogWarning("An open payment request does not match the current balance or recipient.");

            return null;
        }

        var identity = FormattableString.Invariant($"{reference}:{member.DueVnd}:{destination.Version}");

        var key = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(identity)));

        return new(version, issued, new(key, member.Code, member.Name, member.DueVnd, "TPBank",
            destination.Beneficiary, destination.AccountNumber, reference, destination.Environment));
    }

    private void CloseInvalidRequests(SqliteTransaction tx, Draft draft, FriendView view)
    {
        var active = draft.Bill.Members.ToDictionary(row => long.Parse(row.Id, CultureInfo.InvariantCulture));

        var balances = view.Members.ToDictionary(row => row.Code);

        var requests = tx.Query("""
            SELECT RequestId,MemberId,Amount FROM PaymentRequests WHERE EventId=@p0 AND ClosedAt IS NULL
            """, row => (Id: row.GetInt64(0), Member: row.GetInt64(1), Amount: row.GetInt64(2)), draft.Id);

        var now = Database.Timestamp(utcClock.GetUtcNow().UtcDateTime);

        foreach (var request in requests)
        {
            var member = active.TryGetValue(request.Member, out var roster) ? balances[roster.Code] : null;

            var reason = member switch
            {
                null => "member_removed",
                { Status: "paid" } => "paid",
                { Status: "review" } => "review",
                _ when !EligibleBalance(member) || member.DueVnd != request.Amount => "balance_changed",
                _ => null
            };

            if (reason is not null)
                tx.Execute("UPDATE PaymentRequests SET ClosedAt=@p1,CloseReason=@p2 WHERE RequestId=@p0",
                    request.Id, now, reason);
        }
    }

    private static bool EligibleBalance(FriendMember member) =>
        !member.IsHost && member.Status == "due" && member.DueVnd is > 0 and <= VietQr.MaxAmount &&
        member.DueVnd == member.ShareVnd - member.NetRepaidVnd;

    private static QrWarning[] QrWarnings(SqliteTransaction tx, Draft draft, FriendView view)
    {
        var exhausted = tx.Query("""
            SELECT m.MemberNo FROM PaymentRequests q JOIN Members m USING (EventId,MemberId)
            WHERE q.EventId=@p0 AND q.Version=@p1 AND q.ClosedAt IS NOT NULL AND m.Archived=0
            """, row => ShortCode(row.GetInt32(0), 3), draft.Id, MaxQrVersion).ToHashSet();

        return view.Members.Where(member => member.Status == "due" &&
                (member.DueVnd > VietQr.MaxAmount || exhausted.Contains(member.Code)))
            .Select(member => new QrWarning(member.Code, member.Name,
                member.DueVnd > VietQr.MaxAmount ? "amount_limit" : "version_exhausted")).ToArray();
    }

    private static IResult QrConflict(string code) => Results.Conflict(new { code });


    private sealed record IssuedQr(int Version, string Reference, long Amount, QrDestination Destination, bool Open);

    private sealed record QrOffer(int Version, bool Issued, QrPayment Payment);

    private sealed record QrPayment(string QrKey, string MemberCode, string Name, long Amount, string Bank,
        string Beneficiary, string AccountNumber, string Reference, string Environment);
}
