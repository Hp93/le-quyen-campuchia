using System.Globalization;
using System.Net;
using System.Net.Http.Json;

namespace Campuchia.IntegrationTests;

public sealed partial class PrivateEventTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreditsOnlyTheUnambiguousIssuedReferenceContainedInTheMemo(bool otherPaymentUnderReview)
    {
        await using var host = new TestHost();

        await host.InitializeAsync();

        using var owner = await ReceivingTests.Owner(host);

        using var guest = host.CreateClient();

        await PublishBankEvent(owner, guest, includeSecondFriend: true);

        var view = await SharedQr(guest);

        var first = view.Members[1].PaymentReference;

        var second = view.Members[2].PaymentReference;

        Assert.Equal("CPCTAP100101", first);

        Assert.Equal("CPCTAP100201", second);

        var amount = (int)view.Members[1].DueVnd;

        Assert.Equal(HttpStatusCode.OK, await ReceivingTests.Deliver(guest, "unrelated memo", "fixture-hmac",
            amount: amount, extractedCode: first, transactionId: 81001));

        Assert.Equal(HttpStatusCode.OK, await ReceivingTests.Deliver(guest, $"A{first}{second}Z", "fixture-hmac",
            amount: amount, extractedCode: first, transactionId: 81002));

        view = await SharedQr(guest);

        Assert.Equal("due", view.Members[1].Status);

        Assert.Equal("due", view.Members[2].Status);

        if (otherPaymentUnderReview)
            Assert.Equal(HttpStatusCode.OK, await ReceivingTests.Deliver(guest, second!, "fixture-hmac",
                amount: (int)view.Members[2].DueVnd - 1, extractedCode: second, transactionId: 81004));

        Assert.Equal(HttpStatusCode.OK, await ReceivingTests.Deliver(guest, $"A{first}{first}Z", "fixture-hmac",
            amount: amount, extractedCode: second, transactionId: 81003));

        view = await SharedQr(guest);

        Assert.Equal("paid", view.Members[1].Status);

        Assert.Equal(otherPaymentUnderReview ? "review" : "due", view.Members[2].Status);

        Assert.Equal("ongoing", view.Status);
    }

    [Theory]
    [InlineData(0, true, "test")]
    [InlineData(-1, false, "test")]
    [InlineData(0, true, "live")]
    public async Task BoundsStartupRecoveryAndIgnoresTheSameRequestAcrossSources(int cutoffOffset, bool expectedPaid, string environment)
    {
        using var bank = new TransactionBank { Host = environment == "test" ? "userapi-sandbox.sepay.vn" : "userapi.sepay.vn" };

        var clock = new ReconciliationClock();

        await using var host = new TestHost
        {
            SePayHandler = bank, ReceivingClock = clock, SePayPublicOrigin = environment == "live" ? "https://campuchia.example" : null
        };

        await host.InitializeAsync();

        using var owner = await ReceivingTests.Owner(host);

        using var guest = host.CreateClient();

        var draft = await PublishBankEvent(owner, guest, environment);

        await OpenQr(guest, "001", (await SharedQr(guest)).Members[1].QrKey!);

        var cutoff = clock.Now.AddSeconds(5);

        bank.BookedAt = cutoff.AddSeconds(cutoffOffset);

        clock.Now = cutoff.AddHours(48);

        await host.Restart();

        using var reopened = host.CreateClient();

        using var returningOwner = await ReceivingTests.Owner(host);

        FriendView? view = null;

        for (var attempt = 0; attempt < 60; attempt++)
        {
            view = (await returningOwner.GetFromJsonAsync<Draft>($"{Events}/{draft.Id}"))!.View;

            if (bank.Query is not null && HasSuccessfulScan(host) &&
                view?.Members[1].Status == (expectedPaid ? "paid" : "due"))
                break;

            await Task.Delay(100);
        }

        Assert.Equal(expectedPaid ? "paid" : "due", view!.Members[1].Status);

        Assert.Contains(Uri.EscapeDataString(cutoff.ToOffset(TimeSpan.FromHours(7))
            .ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)), bank.Query);

        Assert.DoesNotContain("since_id", bank.Query);

        Assert.Equal(expectedPaid ? "complete" : "ongoing", view.Status);

        if (expectedPaid)
            Assert.Equal(HttpStatusCode.OK, await ReceivingTests.Deliver(reopened, "CPCTAP100101", "fixture-hmac",
                amount: 310000, extractedCode: "CPCTAP100101", transactionId: 81001, booked: bank.BookedAt,
                time: clock.Now, environment: environment));

        using var db = host.OpenDatabase();

        using var count = db.CreateCommand();

        count.CommandText = "SELECT COUNT(*) FROM BankReceipts WHERE ApiTransactionId IS NOT NULL AND WebhookTransactionId IS NULL";

        Assert.Equal(expectedPaid ? 1L : 0L, count.ExecuteScalar());

        count.CommandText = "SELECT COUNT(*) FROM PaymentEntries WHERE EventId=" + draft.Id;

        Assert.Equal(expectedPaid ? 1L : 0L, count.ExecuteScalar());

        count.CommandText = "SELECT COUNT(*) FROM ReconciliationRuns WHERE Status='succeeded' AND PaymentsConfirmed=1";

        Assert.Equal(expectedPaid ? 1L : 0L, count.ExecuteScalar());
    }

    [Theory]
    [InlineData(null, 480)]
    [InlineData("120", 120)]
    public async Task ScheduledReconciliationRecoversAPaymentWhileTheHostStaysOnline(string? configuredMinutes, int expectedMinutes)
    {
        using var bank = new TransactionBank();

        var interval = TimeSpan.FromMinutes(expectedMinutes);

        var clock = new ReconciliationClock { ScheduledInterval = interval };

        await using var host = new TestHost
        {
            SePayHandler = bank, ReceivingClock = clock, ReconciliationIntervalMinutes = configuredMinutes
        };

        await host.InitializeAsync();

        using var owner = await ReceivingTests.Owner(host);

        using var guest = host.CreateClient();

        var draft = await PublishBankEvent(owner, guest);

        await OpenQr(guest, "001", (await SharedQr(guest)).Members[1].QrKey!);

        Assert.Equal("due", (await SharedQr(guest)).Members[1].Status);

        clock.Now += interval;

        await WaitForScheduledScan(host, clock, confirmed: 0);

        bank.BookedAt = clock.Now.AddMinutes(1);

        clock.Now += interval;

        await WaitForScheduledScan(host, clock, confirmed: 1);

        var view = await SharedQr(guest);

        Assert.Equal("paid", view.Members[1].Status);

        Assert.Null(view.Members[1].QrKey);

        using var db = host.OpenDatabase();

        using var command = db.CreateCommand();

        command.CommandText = "SELECT COUNT(*) FROM PaymentEntries WHERE EventId=@event AND Amount=310000 AND Method='sepay'";

        command.Parameters.AddWithValue("@event", draft.Id);

        Assert.Equal(1L, command.ExecuteScalar());
    }

    [Fact]
    public async Task PausesBankMatchingAndReusesTheRequestWhenTheHostReopensAnEvent()
    {
        await using var host = new TestHost();

        await host.InitializeAsync();

        using var owner = await ReceivingTests.Owner(host);

        using var guest = host.CreateClient();

        var draft = await PublishBankEvent(owner, guest);

        var key = (await SharedQr(guest)).Members[1].QrKey!;

        await OpenQr(guest, "001", key);

        Assert.Equal(HttpStatusCode.OK, await ReceivingTests.Deliver(guest, "CPCTAP100101", "fixture-hmac",
            amount: 320000, extractedCode: "CPCTAP100101", transactionId: 81001));

        Assert.Equal(key, (await SharedQr(guest)).Members[1].QrKey);

        using var completed = await owner.PostAsJsonAsync($"{Events}/{draft.Id}/complete", new EventLifecycleChange(draft.Revision));

        completed.EnsureSuccessStatusCode();

        var finished = (await completed.Content.ReadFromJsonAsync<Draft>())!;

        Assert.NotNull(finished.CompletedAt);

        var manualPayment = await PaymentFor(owner, finished);

        using var pausedPayment = await owner.PostAsJsonAsync($"{Events}/{draft.Id}/payments", manualPayment);

        Assert.Equal(HttpStatusCode.Conflict, pausedPayment.StatusCode);

        var frozen = await SharedQr(guest);

        Assert.Equal("complete", frozen.Status);

        Assert.Equal(310000, frozen.Members[1].DueVnd);

        Assert.Null(frozen.Members[1].QrKey);

        Assert.False(frozen.Members[1].HasOpenRequest);

        Assert.Equal("CPCTAP100101", frozen.Members[1].PaymentReference);

        Assert.Equal("CPCTAP100101", finished.View!.Members[1].PaymentReference);

        Assert.Equal(HttpStatusCode.OK, await ReceivingTests.Deliver(guest, "CPCTAP100101", "fixture-hmac",
            amount: 310000, extractedCode: "CPCTAP100101", transactionId: 81002));

        Assert.Equal("due", (await SharedQr(guest)).Members[1].Status);

        using var opened = await owner.PostAsJsonAsync($"{Events}/{draft.Id}/reopen", new EventLifecycleChange(finished.Revision));

        opened.EnsureSuccessStatusCode();

        var reopenedMember = (await SharedQr(guest)).Members[1];

        Assert.Equal("due", reopenedMember.Status);

        Assert.Equal(key, reopenedMember.QrKey);

        Assert.Equal(new[] { "CPCTAP100101" }, reopenedMember.PaymentReferences);

        Assert.True(reopenedMember.HasOpenRequest);

        var next = await OpenQr(guest, "001", key);

        Assert.Equal("CPCTAP100101", (string?)next["reference"]);

        var retries = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            ReceivingTests.Deliver(guest, "CPCTAP100101", "fixture-hmac", amount: 310000,
                extractedCode: "CPCTAP100101", transactionId: 81002)));

        Assert.All(retries, status => Assert.Equal(HttpStatusCode.OK, status));

        var paidView = await SharedQr(guest);

        Assert.Equal("complete", paidView.Status);

        var paidMember = paidView.Members[1];

        Assert.Equal("paid", paidMember.Status);

        Assert.Equal(reopenedMember.PaymentReferences, paidMember.PaymentReferences);

        Assert.False(paidMember.HasOpenRequest);

        using var db = host.OpenDatabase();

        using var count = db.CreateCommand();

        count.CommandText = "SELECT COUNT(*) FROM BankReceipts";

        Assert.Equal(1L, count.ExecuteScalar());
    }


    private static async Task<Draft> PublishBankEvent(HttpClient owner, HttpClient guest, string environment = "test",
        bool includeSecondFriend = false)
    {
        var revision = await ReceivingTests.Configure(owner, "0012345678", "NGUYỄN VĂN AN", "fixture-bearer", "fixture-hmac", environment);

        await ReceivingTests.Post(owner, "/checks/recipient", ReceivingTests.Input(revision, environment));

        var pending = await ReceivingTests.Post(owner, "/checks/sepay", ReceivingTests.Input(revision, environment));

        Assert.Equal(HttpStatusCode.OK,
            await ReceivingTests.Deliver(guest, (string)pending["webhook"]!["code"]!, "fixture-hmac", environment: environment));

        var draft = await Create(owner, NewEvent("TAP1"));

        draft = await Change(owner, draft, new { revision = draft.Revision, kind = "addMember", name = "Lan" });

        if (includeSecondFriend)
            draft = await Change(owner, draft, new { revision = draft.Revision, kind = "addMember", name = "Minh" });

        draft = await AddExpense(owner, draft, "Bữa trưa", 620000, draft.Bill.Members.Select(member => member.Id).ToArray());

        using var published = await owner.PostAsJsonAsync($"{Events}/{draft.Id}/sharing", new SharingChange("draft", "on"));

        published.EnsureSuccessStatusCode();

        return draft;
    }


    private static bool HasSuccessfulScan(TestHost host)
    {
        using var db = host.OpenDatabase();

        using var command = db.CreateCommand();

        command.CommandText = "SELECT COUNT(*) FROM ReconciliationRuns WHERE Status='succeeded' AND Truncated=1";

        return (long)command.ExecuteScalar()! > 0;
    }


    private static async Task WaitForScheduledScan(TestHost host, ReconciliationClock clock, int confirmed)
    {
        using var db = host.OpenDatabase();

        using var command = db.CreateCommand();

        command.CommandText = """
            SELECT COUNT(*) FROM ReconciliationRuns
            WHERE Trigger='scheduled' AND Status='succeeded' AND PaymentsConfirmed=@confirmed
            """;

        command.Parameters.AddWithValue("@confirmed", confirmed);

        for (var attempt = 0; attempt < 60; attempt++)
        {
            if ((long)command.ExecuteScalar()! > 0)
                return;

            clock.Tick();

            await Task.Delay(100);
        }

        Assert.Fail($"Scheduled reconciliation did not finish with {confirmed} confirmed payments.");
    }


    private sealed class ReconciliationClock : TimeProvider
    {
        private ITimer? scheduled;

        public TimeSpan? ScheduledInterval { get; init; }
        public DateTimeOffset Now { get; set; } = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());


        public override DateTimeOffset GetUtcNow() => Now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime != ScheduledInterval)
                return base.CreateTimer(callback, state, dueTime, period);

            var timer = base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, period);

            Volatile.Write(ref scheduled, timer);

            return timer;
        }

        public void Tick() => Interlocked.Exchange(ref scheduled, null)?.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }


    private sealed class TransactionBank : ReceivingTests.BankHandler
    {
        public DateTimeOffset? BookedAt { get; set; }
        public string? Query { get; private set; }


        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath != "/v2/transactions")
                return base.SendAsync(request, cancellationToken);

            Assert.Equal(Host, request.RequestUri.Host);

            Query = request.RequestUri.Query;

            var observations = BookedAt is { } time ? new object[] { new
            {
                id = "dbaff5ab-9e90-4166-80f7-bdf95ed28ca9", bank_account_id = "52f9cca2-deed-4504-82f0-d405703ddd6b",
                account_number = "0012345678", bank_brand_name = "TPBank", transfer_type = "in", amount_in = 310000,
                transaction_date = time.ToOffset(TimeSpan.FromHours(7)).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                transaction_content = "BANK1CPCTAP100101X"
            } } : [];

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    status = "success", data = observations,
                    meta = new { pagination = new { current_page = 1, last_page = 1, has_more = false } }
                })
            });
        }
    }
}
