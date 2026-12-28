using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Campuchia.IntegrationTests;

public partial class PrivateEventTests
{
    [Fact]
    public async Task ConfirmsAndReversesExactlyOnceWithoutPublishingOrExposingEvidence()
    {
        using var owner = await SignedInClient("fixture-a");

        using var stranger = await SignedInClient("fixture-b");

        using var guest = host.CreateClient();

        var draft = await PaymentEvent(owner, "PAY1");

        var path = $"{Events}/{draft.Id}/payments";

        var command = await PaymentFor(owner, draft);

        using var invalid = await owner.PostAsJsonAsync(path, command with { Reason = "   " });

        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        using var guestWrite = await guest.PostAsJsonAsync(path, command);

        Assert.Equal(HttpStatusCode.Unauthorized, guestWrite.StatusCode);

        using var foreignHistory = await stranger.GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, foreignHistory.StatusCode);

        var first = Confirm(owner, path, command);

        var second = Confirm(owner, path, command);

        var receipts = await Task.WhenAll(first, second);

        Assert.Equal(receipts[0].EntryId, receipts[1].EntryId);

        var paid = receipts[0].Draft;

        Assert.Equal(draft.Revision + 1, paid.Revision);

        Assert.Equal("draft", paid.ShareStatus);

        Assert.Equal("complete", paid.View!.Status);

        Assert.NotNull(paid.CompletedAt);

        using var privateLink = await guest.GetAsync("/api/shared/PAY1");

        Assert.Equal(HttpStatusCode.NotFound, privateLink.StatusCode);

        await ReceivingTests.VerifyTestRecipient(owner, guest);

        using var published = await owner.PostAsJsonAsync($"{Events}/{draft.Id}/sharing", new SharingChange("draft", "on"));

        published.EnsureSuccessStatusCode();

        var publicJson = await guest.GetStringAsync("/api/shared/PAY1");

        Assert.DoesNotContain("001845", publicJson);

        Assert.DoesNotContain("verified_bank", publicJson);

        Assert.DoesNotContain("12:30:00", publicJson);

        Assert.DoesNotContain("PrivateReceiptReason", publicJson);

        var history = await owner.GetFromJsonAsync<JsonObject>(path);

        var receipt = Assert.Single(history!["entries"]!.AsArray());

        Assert.Equal("001845", (string?)receipt!["reference"]);

        Assert.Equal("2026-12-24T12:30:00.000Z", (string?)receipt["paidAt"]);

        using var wrongKey = await owner.PostAsJsonAsync(path, command with { Reason = "Changed reason" });

        Assert.Equal(HttpStatusCode.Conflict, wrongKey.StatusCode);

        var reopened = await ReopenEvent(owner, paid);

        var reverse = new ReversePayment(receipts[0].EntryId, "Mistaken receipt");

        var reversed = await Confirm(owner, path + "/reverse", reverse);

        var repeated = await Confirm(owner, path + "/reverse", reverse);

        Assert.Equal(reversed.EntryId, repeated.EntryId);

        Assert.Equal(reopened.Revision + 1, repeated.Draft.Revision);

        using var doubleReversal = await owner.PostAsJsonAsync(path + "/reverse",
            reverse with { Reason = "Different reason" });

        Assert.Equal(HttpStatusCode.Conflict, doubleReversal.StatusCode);

        var replay = await Confirm(owner, path, command);

        Assert.Equal(receipts[0].EntryId, replay.EntryId);

        Assert.Equal(310000, replay.Draft.View!.Members[1].DueVnd);

        var shared = await guest.GetFromJsonAsync<FriendView>("/api/shared/PAY1");

        Assert.Equal(1, shared!.FriendsToPay);

        history = await owner.GetFromJsonAsync<JsonObject>(path);

        Assert.Equal(2, history!["entries"]!.AsArray().Count);
    }

    [Fact]
    public async Task RechecksTheBillAndKeepsRefundsAndReceiptsOnArchivedMembers()
    {
        using var owner = await SignedInClient("fixture-a");

        var draft = await PaymentEvent(owner, "PAY2");

        var path = $"{Events}/{draft.Id}/payments";

        var original = await PaymentFor(owner, draft);

        var expense = Assert.Single(draft.Bill.Expenses);

        var changed = await Change(owner, draft, new
        {
            revision = draft.Revision, kind = "editExpense", expense.Id, expense.Label, amount = 350000,
            expense.ParticipantIds
        });

        using var stale = await owner.PostAsJsonAsync(path, original);

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        using var smaller = await owner.PostAsJsonAsync(path, (await PaymentFor(owner, changed)) with { Amount = 310000 });

        Assert.Equal(HttpStatusCode.Conflict, smaller.StatusCode);

        var receipt = await Confirm(owner, path, await PaymentFor(owner, changed, 350000));

        using var staleExpense = await owner.PostAsJsonAsync($"{Events}/{draft.Id}/changes",
            new { revision = changed.Revision, kind = "deleteExpense", expense.Id });

        Assert.Equal(HttpStatusCode.Conflict, staleExpense.StatusCode);

        var reopened = await ReopenEvent(owner, receipt.Draft);

        var withoutExpense = await Change(owner, reopened,
            new { revision = reopened.Revision, kind = "deleteExpense", expense.Id });

        var removed = await Change(owner, withoutExpense,
            new { revision = withoutExpense.Revision, kind = "removeMember", id = original.MemberId });

        Assert.Equal(1, removed.View!.ActiveMemberCount);

        Assert.Equal("ongoing", removed.View.Status);

        Assert.Equal(0, removed.View.FriendsToPay);

        Assert.Equal(350000, removed.View.Members[1].RefundDueVnd);

        var replacement = await Change(owner, removed,
            new { revision = removed.Revision, kind = "addMember", name = "Lan" });

        var reversed = await Confirm(owner, path + "/reverse",
            new ReversePayment(receipt.EntryId, "Mistaken receipt"));

        Assert.Equal("ongoing", reversed.Draft.View!.Status);

        Assert.Equal("002", reversed.Draft.View.Members[1].Code);

        Assert.Equal("none", reversed.Draft.View.Members[1].Status);
    }

    [Fact]
    public async Task SettlesSignedCorrectionsAndReconstructsTheOriginalExpenseAndRoster()
    {
        using var owner = await SignedInClient("fixture-a");

        var draft = await PaymentEvent(owner, "PAY4");

        var path = $"{Events}/{draft.Id}/payments";

        var first = await Confirm(owner, path, await PaymentFor(owner, draft));

        var saved = await ReopenEvent(owner, first.Draft);

        var expense = saved.Bill.Expenses.Single();

        var clock = DateTimeOffset.Parse("2026-12-24T12:00:00.101Z");

        host.SetJournalTimes(clock, clock.AddMilliseconds(1));

        var corrected = await Change(owner, saved, new
        {
            revision = saved.Revision, kind = "editExpense", expense.Id, expense.Label, amount = 280000,
            expense.ParticipantIds
        });

        Assert.Equal(30000, corrected.View!.Members[1].RefundDueVnd);

        using var connection = host.OpenDatabase();

        using var journal = connection.CreateCommand();

        journal.CommandText = """
            SELECT e.JournalDateTime || '/' || d.JournalDateTime
            FROM ExpenseJournal e JOIN MemberDuesJournal d ON d.ActionId = e.ActionId
            WHERE e.ExpenseId = $expense AND e.JournalActionType = 'Update' AND d.Amount = -30000
              AND e.Label IS NULL AND d.JournalId > e.JournalId
            """;

        journal.Parameters.AddWithValue("$expense", expense.Id);

        Assert.Equal("2026-12-24T12:00:00.101Z/2026-12-24T12:00:00.102Z", journal.ExecuteScalar());

        host.SetJournalTimes(clock, clock, clock);

        var taxi = await AddExpense(owner, corrected, "Taxi", 40000, expense.ParticipantIds);

        var command = await PaymentFor(owner, taxi, 10000);

        Assert.Equal(2, command.DueIds!.Length);

        using var omittedCredit = await owner.PostAsJsonAsync(path, command with { DueIds = [command.DueIds[1]] });

        Assert.Equal(HttpStatusCode.Conflict, omittedCredit.StatusCode);

        var second = await Confirm(owner, path, command);

        Assert.Equal(0, second.Draft.View!.Members[1].DueVnd);

        var reopened = await ReopenEvent(owner, second.Draft);

        var renamed = await Change(owner, reopened,
            new { revision = reopened.Revision, kind = "renameMember", id = command.MemberId, name = "Lan Nguyen" });

        await Change(owner, renamed, new { revision = renamed.Revision, kind = "deleteExpense", expense.Id });

        var history = await owner.GetFromJsonAsync<JsonObject>(path);

        var entries = history!["entries"]!.AsArray();

        var original = Assert.Single(entries[1]!["breakdown"]!.AsArray());

        Assert.Equal(310000, (long)original!["after"]!["amount"]!);

        Assert.Equal("Lan", (string?)original["after"]!["participants"]![0]!["name"]);

        var adjustment = entries[0]!["breakdown"]![0]!;

        Assert.Equal(-30000, (long)adjustment["amount"]!);

        Assert.Equal(280000, (long)adjustment["after"]!["amount"]!);

        Assert.True((bool)adjustment["complete"]!);

        var reversal = await Confirm(owner, path + "/reverse", new ReversePayment(second.EntryId, "Mistaken receipt"));

        Assert.Equal(270000, reversal.Draft.View!.Members[1].RefundDueVnd);

        var retry = await Confirm(owner, path, command with { DueIds = command.DueIds.Reverse().ToArray() });

        Assert.Equal(second.EntryId, retry.EntryId);

        Assert.Equal(reversal.Draft.Revision, retry.Draft.Revision);
    }

    [Fact]
    public async Task RollsBackFailedPaymentWritesAndKeepsReviewedDuesAcrossRestart()
    {
        using var owner = await SignedInClient("fixture-a");

        var draft = await PaymentEvent(owner, "PAY3");

        var path = $"{Events}/{draft.Id}/payments";

        var command = await PaymentFor(owner, draft);

        using var connection = host.OpenDatabase();

        using var trigger = connection.CreateCommand();

        trigger.CommandText = $"""
            CREATE TRIGGER RejectPaymentUpdate BEFORE UPDATE OF Revision ON Events
            WHEN NEW.EventId = {draft.Id}
            BEGIN
                SELECT RAISE(ABORT, 'Test transaction failure');
            END;
            """;

        trigger.ExecuteNonQuery();

        try
        {
            using var failed = await owner.PostAsJsonAsync(path, command);

            Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);

            var history = await owner.GetFromJsonAsync<JsonObject>(path);

            Assert.Empty(history!["entries"]!.AsArray());

            Assert.Equal(draft.Revision, (long)history["revision"]!);
        }
        finally
        {
            trigger.CommandText = "DROP TRIGGER RejectPaymentUpdate";

            trigger.ExecuteNonQuery();
        }

        var receipt = await Confirm(owner, path, command);

        await host.Restart();

        using var newSession = await SignedInClient("fixture-a");

        var replay = await Confirm(newSession, path, command);

        Assert.Equal(receipt.EntryId, replay.EntryId);

        Assert.Equal(receipt.Draft.Revision, replay.Draft.Revision);

        Assert.Equal(0, replay.Draft.View!.FriendsToPay);
    }


    [Fact]
    public async Task KeepsTheEventOpenWhenTheLastDueIsPaidWithARefundPending()
    {
        using var owner = await SignedInClient("fixture-a");

        var draft = await PaymentEvent(owner, "PAY6");

        var path = $"{Events}/{draft.Id}/payments";

        var payment = await PaymentFor(owner, draft);

        var paid = await Confirm(owner, path, payment);

        var reopened = await ReopenEvent(owner, paid.Draft);

        var expense = Assert.Single(reopened.Bill.Expenses);

        var corrected = await Change(owner, reopened, new DraftChange(reopened.Revision, "editExpense",
            expense.Id, Label: expense.Label, Amount: 280000, ParticipantIds: expense.ParticipantIds));

        var roster = await Change(owner, corrected, new DraftChange(corrected.Revision, "addMember", Name: "Minh"));

        var friend = roster.Bill.Members[^1];

        var bill = await AddExpense(owner, roster, "Taxi", 10000, [friend.Id]);

        var due = await PaymentFor(owner, bill, 10000, memberIndex: 2);

        var settled = await Confirm(owner, path, due);

        Assert.Equal(0, settled.Draft.View!.FriendsToPay);

        Assert.Equal("refund", settled.Draft.View.PendingReason);

        Assert.Null(settled.Draft.CompletedAt);
    }


    private static async Task<Draft> PaymentEvent(HttpClient owner, string code)
    {
        var draft = await Create(owner, NewEvent(code));

        draft = await Change(owner, draft, new { revision = draft.Revision, kind = "addMember", name = "Lan" });

        return await AddExpense(owner, draft, "Ăn trưa", 310000, [draft.Bill.Members[1].Id]);
    }


    private static async Task<Draft> ReopenEvent(HttpClient owner, Draft draft)
    {
        using var response = await owner.PostAsJsonAsync($"{Events}/{draft.Id}/reopen", new EventLifecycleChange(draft.Revision));

        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<Draft>())!;
    }


    private static async Task<ConfirmPayment> PaymentFor(HttpClient owner, Draft draft, long amount = 310000, int memberIndex = 1)
    {
        var state = await owner.GetFromJsonAsync<JsonObject>($"{Events}/{draft.Id}/payments");

        var memberId = draft.Bill.Members[memberIndex].Id;

        var dueIds = state!["openDues"]!.AsArray().Where(row => (string?)row!["memberId"] == memberId)
            .Select(row => (string)row!["dueId"]!).ToArray();

        return new ConfirmPayment(memberId, dueIds, amount,
            "verified_bank", "2026-12-24T19:30:00+07:00", "PrivateReceiptReason", "001845");
    }

    private static async Task<PaymentResponse> Confirm(HttpClient owner, string path, object command)
    {
        using var reply = await owner.PostAsJsonAsync(path, command);

        reply.EnsureSuccessStatusCode();

        return (await reply.Content.ReadFromJsonAsync<PaymentResponse>())!;
    }

    private sealed record PaymentResponse(string EntryId, Draft Draft);
}
