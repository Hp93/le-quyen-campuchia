using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;

namespace Campuchia;

public sealed partial class Events
{
    private const string NewExpense = "new";

    public IResult PreviewCorrection(long account, long id, DraftChange change)
    {
        using var connection = database.Open();

        using var tx = connection.BeginTransaction(deferred: true);

        var draft = Load(tx, account, id);

        if (draft is null)
            return Results.NotFound();

        if (draft.CompletedAt is not null || draft.Revision != change.Revision)
            return Results.Conflict(OwnerState(tx, draft));

        VerifyDues(tx, draft);

        var facts = settlements.Read(tx, id);

        var archived = ArchivedMembers(tx, id);

        var before = draft with { View = FriendView.Build(draft, facts, archived, includeLines: true) };

        var after = ProposedDraft(tx, draft, CorrectedBill(draft, change), facts);

        var beforeMembers = before.View.Members.ToDictionary(member => member.Code);

        var afterMembers = after.View!.Members.ToDictionary(member => member.Code);

        var removedCodes = before.Bill.Members.Select(member => member.Code)
            .Except(after.Bill.Members.Select(member => member.Code));

        var affectedCodes = beforeMembers.Keys.Union(afterMembers.Keys).Where(code =>
            !beforeMembers.TryGetValue(code, out var old) || !afterMembers.TryGetValue(code, out var current) ||
            JsonSerializer.Serialize(old) != JsonSerializer.Serialize(current) ||
            (old.IsHost && !before.View.HostDetail.RefundRecipients.SequenceEqual(after.View.HostDetail.RefundRecipients)))
            .Union(removedCodes).Order(StringComparer.Ordinal).ToArray();

        return Results.Ok(new
        {
            draft.Revision,
            draft.ShareStatus,
            before = CorrectionSide(before),
            after = CorrectionSide(after),
            affectedCodes,
            previewToken = PreviewProtector().Protect(PreviewBinding(account, draft, change))
        });
    }


    private static bool IsCorrection(DraftChange change) =>
        change.Kind is "addExpense" or "editExpense" or "deleteExpense" or "removeMember";

    private static bool RequiresPreview(SqliteTransaction tx, Draft draft, SettlementFacts facts) =>
        draft.ShareStatus != "draft" || facts.HasUnassignedReview ||
        facts.Members.Values.Any(member => member.UnderReview || member.HasPaymentHistory) ||
        tx.Number("SELECT EntryId FROM PaymentEntries WHERE EventId = @p0 LIMIT 1", draft.Id).HasValue;

    private Draft OwnerState(SqliteTransaction tx, Draft draft)
    {
        var facts = settlements.Read(tx, draft.Id);

        var view = FriendView.Build(draft, facts, ArchivedMembers(tx, draft.Id), includeLines: true);

        var ownerDraft = draft with
        {
            View = WithReferenceHistory(tx, draft, view),
            OpenDues = OpenDueSummaries(tx, draft.Id),
            RequiresCorrectionPreview = RequiresPreview(tx, draft, facts)
        };

        return WithSharingState(tx, ownerDraft, view);
    }

    private IDataProtector PreviewProtector() => protection.CreateProtector("Campuchia.CorrectionPreview.v1");

    private static string PreviewBinding(long account, Draft draft, DraftChange change)
    {
        var normalized = change with
        {
            Label = change.Label?.Trim(),
            ParticipantIds = change.ParticipantIds?.Order(StringComparer.Ordinal).ToArray()
        };

        var digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(normalized)));

        return FormattableString.Invariant($"{account}:{draft.Id}:{draft.Revision}:{draft.ShareStatus}:{digest}");
    }

    private bool MatchesPreview(string? token, long account, Draft draft, DraftChange change)
    {
        if (string.IsNullOrEmpty(token))
            return false;

        try
        {
            return PreviewProtector().Unprotect(token) == PreviewBinding(account, draft, change);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private static Breakdown Calculate(DraftBill bill) => Calculator.Calculate(new Bill(bill.HostId,
        bill.Members.Select(member => new Member(member.Id, member.Name)).ToArray(),
        bill.Expenses.Select(expense => new Expense(expense.Id, expense.Label, expense.Amount, expense.ParticipantIds)).ToArray()));

    private static DraftBill CorrectedBill(Draft draft, DraftChange change)
    {
        var bill = draft.Bill;

        if (!IsCorrection(change))
            throw new BillError("kind", "invalid_json");

        if (change.Kind == "removeMember")
        {
            if (!bill.Members.Any(member => member.Id == change.Id))
                throw new BillError("id", "unknown_participant");

            if (bill.HostId == change.Id)
                throw new BillError("id", "host_required");

            if (bill.Expenses.Any(expense => expense.ParticipantIds is [var sole] && sole == change.Id))
                throw new BillError("id", "sole_member");

            return bill with
            {
                Members = bill.Members.Where(member => member.Id != change.Id).ToArray(),
                Expenses = bill.Expenses.Select(expense => expense with
                {
                    ParticipantIds = expense.ParticipantIds.Where(id => id != change.Id).ToArray()
                }).ToArray()
            };
        }

        if (change.Kind != "addExpense" && !bill.Expenses.Any(expense => expense.Id == change.Id))
            throw new BillError("id", "unknown_expense");

        if (change.Kind == "deleteExpense")
            return bill with { Expenses = bill.Expenses.Where(expense => expense.Id != change.Id).ToArray() };

        var replacement = new DraftExpense(change.Kind == "addExpense" ? NewExpense : change.Id!,
            change.Label?.Trim() ?? "", change.Amount, change.ParticipantIds ?? []);

        return bill with
        {
            Expenses = change.Kind == "addExpense" ? [.. bill.Expenses, replacement] :
                bill.Expenses.Select(expense => expense.Id == replacement.Id ? replacement : expense).ToArray()
        };
    }

    private static Draft ProposedDraft(SqliteTransaction tx, Draft draft, DraftBill bill, SettlementFacts facts)
    {
        var proposed = draft with { Bill = bill, Result = Calculate(bill) };

        var archived = ArchivedMembers(tx, draft.Id);

        archived.AddRange(draft.Bill.Members.Where(member => !bill.Members.Any(active => active.Id == member.Id)));

        return proposed with { View = FriendView.Build(proposed, facts with { OpenBalances = null }, archived, includeLines: true) };
    }

    private static object CorrectionSide(Draft draft) => new
    {
        draft.Bill,
        draft.Result,
        draft.View,
        net = draft.View!.Members.Sum(member => member.NetRepaidVnd ?? 0),
        collect = draft.View.Members.Sum(member => member.DueVnd),
        refund = draft.View.Members.Sum(member => member.RefundDueVnd)
    };

    private static bool SameFinancialView(FriendView proposed, FriendView saved) =>
        proposed.Status == saved.Status && proposed.PendingReason == saved.PendingReason &&
        proposed.ActiveMemberCount == saved.ActiveMemberCount &&
        proposed.Members.Select(member => (member.Code, member.ShareVnd, member.NetRepaidVnd, member.DueVnd,
            member.RefundDueVnd, member.Status)).SequenceEqual(saved.Members.Select(member =>
            (member.Code, member.ShareVnd, member.NetRepaidVnd, member.DueVnd, member.RefundDueVnd, member.Status)));
}
