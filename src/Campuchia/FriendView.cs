using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace Campuchia;

public sealed record MemberSettlement(long NetRepaidVnd, bool HasPaymentHistory = true,
    bool UnderReview = false, bool Refunded = false);

public sealed record SettlementFacts(IReadOnlyDictionary<string, MemberSettlement> Members,
    bool HasUnassignedReview = false, string? UpdatedAt = null, IReadOnlyDictionary<string, long>? OpenBalances = null);

public class SettlementReader
{
    public virtual SettlementFacts Read(SqliteTransaction transaction, long eventId)
    {
        var payments = transaction.Query("""
            WITH Effective AS (
                SELECT p.MemberId, p.Amount, p.EntryId FROM PaymentEntries p
                WHERE p.EventId = @p0 AND p.ReversesEntryId IS NULL
                AND NOT EXISTS (SELECT 1 FROM PaymentEntries r WHERE r.ReversesEntryId = p.EntryId)
            )
            SELECT MemberId, SUM(Amount), (SELECT Amount FROM Effective latest
                WHERE latest.MemberId = e.MemberId ORDER BY EntryId DESC LIMIT 1) < 0
            FROM Effective e GROUP BY MemberId
            """, row => (MemberId: row.GetInt64(0).ToString(), Amount: row.GetInt64(1), Refunded: row.GetBoolean(2)), eventId);

        var open = transaction.Query("""
            SELECT MemberId, SUM(Amount) FROM MemberDues
            WHERE EventId = @p0 AND PaymentEntryId IS NULL AND SupersededAt IS NULL GROUP BY MemberId
            """, row => (Id: row.GetInt64(0).ToString(), Amount: row.GetInt64(1)), eventId);

        var facts = payments.ToDictionary(p => p.MemberId, p => new MemberSettlement(p.Amount, Refunded: p.Refunded));

        var holds = transaction.Query("""
            SELECT DISTINCT q.MemberId FROM BankReceipts b JOIN PaymentRequests q USING (RequestId)
            WHERE q.EventId = @p0 AND b.Decision IN ('underpaid','retired')
            """, row => row.GetInt64(0).ToString(), eventId);

        foreach (var member in holds)
            facts[member] = (facts.GetValueOrDefault(member) ?? new MemberSettlement(0, HasPaymentHistory: false))
                with { UnderReview = true };

        return new SettlementFacts(facts,
            OpenBalances: open.ToDictionary(row => row.Id, row => row.Amount));
    }
}

public sealed record FriendLine(string Label, long AmountVnd, string[] SelectedNames,
    long ParticipationVnd, long HostRemainderVnd);

public sealed record FriendMember(string Code, string Name, bool IsHost, long ShareVnd, long? NetRepaidVnd,
    long DueVnd, long RefundDueVnd, string Status, FriendLine[] Lines)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? QrKey { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PaymentReference { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RequiresQrOpen { get; init; }

    [JsonIgnore]
    public bool NeedsSettlementTracking { get; init; }
}

public sealed record RefundRecipient(string Name, long AmountVnd);

public sealed record FriendHostDetail(long ParticipationVnd, long HostRemainderVnd, RefundRecipient[] RefundRecipients);

public sealed record FriendView(string Title, string Date, int ActiveMemberCount, int FriendsToPay,
    string Status, string? PendingReason, string UpdatedAt, FriendMember[] Members, FriendHostDetail HostDetail)
{
    internal static FriendView Build(Draft draft, SettlementFacts facts, List<RosterMember> archived, bool includeLines)
    {
        var bill = draft.Bill;

        var result = draft.Result;

        var lines = includeLines ? Lines(bill, result) : new Dictionary<string, List<FriendLine>>();

        var costs = result.Members.ToDictionary(member => member.Id);

        var members = bill.Members.Concat(archived.Where(member => facts.Members.ContainsKey(member.Id)))
            .OrderBy(member => member.Code, StringComparer.Ordinal)
            .Select(member =>
            {
                var share = costs.GetValueOrDefault(member.Id)?.CostVnd ?? 0L;

                FriendLine[] breakdown = lines.TryGetValue(member.Id, out var items) ? [.. items] : [];

                if (member.Id == bill.HostId)
                    return new FriendMember(member.Code, member.Name, true, share, null, 0, 0, "host", breakdown);

                var fact = facts.Members.GetValueOrDefault(member.Id);

                var net = fact?.NetRepaidVnd ?? 0;

                var balance = facts.OpenBalances is null ? share - net : facts.OpenBalances.GetValueOrDefault(member.Id);

                var due = Math.Max(0, balance);

                var refund = Math.Max(0, -balance);

                var status = StatusFor(fact, due, refund);

                return new FriendMember(member.Code, member.Name, false, share, net, due, refund, status, breakdown)
                {
                    NeedsSettlementTracking = share > 0 || net != 0 || fact is { HasPaymentHistory: true } or { UnderReview: true }
                };
            }).ToArray();

        var payable = members.Count(member => member.Status == "due");

        var refunds = members.Where(member => member.RefundDueVnd > 0)
            .Select(member => new RefundRecipient(member.Name, member.RefundDueVnd)).ToArray();

        var review = facts.HasUnassignedReview || members.Any(member => member.Status == "review");

        var pendingReason = (review, refunds.Length > 0) switch
        {
            (true, true) => "review_and_refund",
            (true, false) => "review",
            (false, true) => "refund",
            _ => null
        };

        var updatedAt = string.CompareOrdinal(facts.UpdatedAt, draft.UpdatedAt) > 0 ? facts.UpdatedAt! : draft.UpdatedAt;

        return new FriendView(draft.Title, draft.Date, bill.Members.Length, draft.CompletedAt is null ? payable : 0,
            draft.CompletedAt is null ? "ongoing" : "complete", pendingReason, updatedAt, members,
            new FriendHostDetail(costs[bill.HostId].ParticipationVnd, result.HostRemainderVnd, refunds));
    }


    private static string StatusFor(MemberSettlement? fact, long due, long refund)
    {
        if (fact is { UnderReview: true }) return "review";

        if (refund > 0) return "refund_due";

        if (due > 0) return "due";

        if (fact is { Refunded: true }) return "refunded";

        return fact is { HasPaymentHistory: true } ? "paid" : "none";
    }

    private static Dictionary<string, List<FriendLine>> Lines(DraftBill bill, Breakdown result)
    {
        var names = bill.Members.ToDictionary(member => member.Id, member => member.Name);

        var lines = bill.Members.ToDictionary(member => member.Id, _ => new List<FriendLine>());

        var splits = result.Splits.ToDictionary(split => split.ExpenseId);

        foreach (var expense in bill.Expenses)
        {
            var split = splits[expense.Id];

            var selected = expense.ParticipantIds.Select(id => names[id]).ToArray();

            var line = new FriendLine(expense.Label, expense.Amount, selected, split.EachVnd, 0);

            foreach (var id in expense.ParticipantIds)
                lines[id].Add(id == bill.HostId ? line with { HostRemainderVnd = split.RemainderVnd } : line);

            if (split.RemainderVnd > 0 && !expense.ParticipantIds.Contains(bill.HostId))
                lines[bill.HostId].Add(line with { ParticipationVnd = 0, HostRemainderVnd = split.RemainderVnd });
        }

        return lines;
    }
}
