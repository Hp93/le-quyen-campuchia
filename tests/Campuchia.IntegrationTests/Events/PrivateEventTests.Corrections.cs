using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Campuchia.IntegrationTests;

public partial class PrivateEventTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RequiresTheReviewedCommandAndSerializesItWithARefund(bool refundFirst)
    {
        using var owner = await SignedInClient("fixture-a");

        var draft = await PaymentEvent(owner, refundFirst ? "COR1" : "COR2");

        var changes = $"{Events}/{draft.Id}/changes";

        var payments = $"{Events}/{draft.Id}/payments";

        var receipt = await Confirm(owner, payments, await PaymentFor(owner, draft));

        var running = await ReopenEvent(owner, receipt.Draft);

        var expense = Assert.Single(draft.Bill.Expenses);

        DraftChange Edit(Draft saved, long amount) =>
            new(saved.Revision, "editExpense", expense.Id, Label: expense.Label, Amount: amount,
                ParticipantIds: expense.ParticipantIds);

        var command = Edit(running, 280000);

        var preview = await PreviewChange(owner, changes, command);

        Assert.Equal(0L, (long)preview["before"]!["refund"]!);

        Assert.Equal(30000L, (long)preview["after"]!["refund"]!);

        Assert.Equal(running.Revision, (await owner.GetFromJsonAsync<Draft>($"{Events}/{draft.Id}"))!.Revision);

        var token = (string)preview["previewToken"]!;

        using var bypass = await owner.PostAsJsonAsync(changes, command);

        Assert.Equal(HttpStatusCode.Conflict, bypass.StatusCode);

        using var changed = await SaveReviewedChange(owner, changes, command with { Amount = 270000 }, token);

        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);

        using var save = await SaveReviewedChange(owner, changes, command, token);

        save.EnsureSuccessStatusCode();

        var credited = (await save.Content.ReadFromJsonAsync<Draft>())!;

        var refund = await PaymentFor(owner, credited, 30000);

        var next = Edit(credited, 300000);

        var nextPreview = await PreviewChange(owner, changes, next);

        var nextToken = (string)nextPreview["previewToken"]!;

        if (!refundFirst)
        {
            using var edit = await SaveReviewedChange(owner, changes, next, nextToken);

            edit.EnsureSuccessStatusCode();

            var saved = (await edit.Content.ReadFromJsonAsync<Draft>())!;

            Assert.Equal(10000, saved.View!.Members[1].RefundDueVnd);

            using var stale = await owner.PostAsJsonAsync(payments + "/refunds", refund);

            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

            return;
        }

        var results = await Task.WhenAll(Confirm(owner, payments + "/refunds", refund),
            Confirm(owner, payments + "/refunds", refund));

        var recorded = results[0];

        Assert.Equal(recorded.EntryId, results[1].EntryId);

        Assert.Equal(credited.Revision + 1, recorded.Draft.Revision);

        Assert.Equal("refunded", recorded.Draft.View!.Members[1].Status);

        using var staleEdit = await SaveReviewedChange(owner, changes, next, nextToken);

        Assert.Equal(HttpStatusCode.Conflict, staleEdit.StatusCode);

        var reopened = await Change(owner, recorded.Draft, Edit(recorded.Draft, 300000));

        Assert.Equal(20000, reopened.View!.Members[1].DueVnd);

        Assert.Equal(280000, reopened.View.Members[1].NetRepaidVnd);

        var history = await owner.GetFromJsonAsync<JsonObject>(payments);

        var entries = history!["entries"]!.AsArray();

        Assert.Equal(2, entries.Count);

        Assert.Equal(-30000L, (long)entries[0]!["amountVnd"]!);

        Assert.Equal("refund", (string)entries[0]!["kind"]!);

        Assert.True((bool)entries[0]!["breakdown"]![0]!["complete"]!);

        Assert.False((bool)entries[1]!["canReverse"]!);

        using var invalidReversal = await owner.PostAsJsonAsync(payments + "/reverse",
            new ReversePayment(receipt.EntryId, "Recorded by mistake"));

        Assert.Equal(HttpStatusCode.Conflict, invalidReversal.StatusCode);

        var reversed = await Confirm(owner, payments + "/reverse",
            new ReversePayment(recorded.EntryId, "Recorded by mistake"));

        Assert.Equal(10000, reversed.Draft.View!.Members[1].RefundDueVnd);

        var replay = await Confirm(owner, payments + "/refunds", refund);

        Assert.Equal(recorded.EntryId, replay.EntryId);

        Assert.Equal(reversed.Draft.Revision, replay.Draft.Revision);
    }

    [Fact]
    public async Task RefundsSignedOffsetsAndKeepsArchivedRefundsOnTheOriginalIdentity()
    {
        using var owner = await SignedInClient("fixture-a");

        var draft = await PaymentEvent(owner, "COR3");

        var payments = $"{Events}/{draft.Id}/payments";

        var receipt = await Confirm(owner, payments, await PaymentFor(owner, draft));

        var reopened = await ReopenEvent(owner, receipt.Draft);

        var expense = Assert.Single(draft.Bill.Expenses);

        var member = draft.Bill.Members[1];

        var corrected = await Change(owner, reopened,
            new DraftChange(reopened.Revision, "editExpense", expense.Id, Label: expense.Label, Amount: 280000,
                ParticipantIds: [draft.Bill.HostId, member.Id]));

        var withTaxi = await AddExpense(owner, corrected, "Taxi", 150000, [member.Id]);

        Assert.Equal(new long[] { -170000, 150000 }, withTaxi.OpenDues.Select(due => due.Amount));

        var refund = await PaymentFor(owner, withTaxi, 20000);

        var offset = await Confirm(owner, payments + "/refunds", refund);

        Assert.Equal("refunded", offset.Draft.View!.Members[1].Status);

        var taxi = offset.Draft.Bill.Expenses.Single(row => row.Label == "Taxi");

        var withoutTaxi = await Change(owner, offset.Draft, new DraftChange(offset.Draft.Revision, "deleteExpense", taxi.Id));

        var removed = await Change(owner, withoutTaxi, new DraftChange(withoutTaxi.Revision, "removeMember", member.Id));

        var replacement = await Change(owner, removed, new DraftChange(removed.Revision, "addMember", Name: member.Name));

        var archivedDues = replacement.OpenDues.Where(due => due.MemberId == member.Id).Select(due => due.DueId).ToArray();

        var archivedRefund = await Confirm(owner, payments + "/refunds", refund with { DueIds = archivedDues, Amount = 290000 });

        Assert.Equal("draft", archivedRefund.Draft.ShareStatus);

        Assert.Equal(2, archivedRefund.Draft.View!.ActiveMemberCount);

        Assert.Equal(("001", "refunded", 0L), (archivedRefund.Draft.View.Members[1].Code,
            archivedRefund.Draft.View.Members[1].Status, archivedRefund.Draft.View.Members[1].NetRepaidVnd!.Value));

        Assert.Equal(("002", "none"), (archivedRefund.Draft.View.Members[2].Code, archivedRefund.Draft.View.Members[2].Status));

        var history = await owner.GetFromJsonAsync<JsonObject>(payments);

        Assert.All(history!["entries"]![0]!["breakdown"]!.AsArray(), line => Assert.True((bool)line!["complete"]!));
    }

    [Fact]
    public async Task ReportsARefundCheckConstraintFailureAndLeavesTheRefundPending()
    {
        using var owner = await SignedInClient("fixture-a");

        var draft = await PaymentEvent(owner, "COR4");

        var payments = $"{Events}/{draft.Id}/payments";

        var receipt = await Confirm(owner, payments, await PaymentFor(owner, draft));

        var reopened = await ReopenEvent(owner, receipt.Draft);

        var expense = Assert.Single(draft.Bill.Expenses);

        var corrected = await Change(owner, reopened, new DraftChange(reopened.Revision, "editExpense",
            expense.Id, Label: expense.Label, Amount: 280000, ParticipantIds: expense.ParticipantIds));

        var refund = await PaymentFor(owner, corrected, 30000);

        using var connection = host.OpenDatabase();

        using var sql = connection.CreateCommand();

        sql.CommandText = $"""
            CREATE TABLE TestRefundAmountCheck (Amount INTEGER CHECK (Amount > 0));
            CREATE TRIGGER RejectRefundAmount BEFORE INSERT ON PaymentEntries
            WHEN NEW.EventId = {draft.Id}
            BEGIN
                INSERT INTO TestRefundAmountCheck VALUES (NEW.Amount);
            END;
            """;

        sql.ExecuteNonQuery();

        try
        {
            using var failed = await owner.PostAsJsonAsync(payments + "/refunds", refund);

            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);

            var error = await failed.Content.ReadFromJsonAsync<JsonObject>();

            Assert.Equal("refund_storage_rejected", (string?)error!["errors"]![0]!["code"]);

            var current = (await owner.GetFromJsonAsync<Draft>($"{Events}/{draft.Id}"))!;

            Assert.Equal(corrected.Revision, current.Revision);

            Assert.Equal(corrected.OpenDues, current.OpenDues);

            Assert.Equal(30000, current.View!.Members[1].RefundDueVnd);

            var history = await owner.GetFromJsonAsync<JsonObject>(payments);

            Assert.Single(history!["entries"]!.AsArray());
        }
        finally
        {
            sql.CommandText = "DROP TRIGGER RejectRefundAmount; DROP TABLE TestRefundAmountCheck;";

            sql.ExecuteNonQuery();
        }

        var saved = await Confirm(owner, payments + "/refunds", refund);

        Assert.Equal("refunded", saved.Draft.View!.Members[1].Status);
    }
}
