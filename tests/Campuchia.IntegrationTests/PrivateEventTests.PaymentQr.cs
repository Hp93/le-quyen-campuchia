using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Campuchia.IntegrationTests;

public sealed partial class PrivateEventTests
{
    [Theory]
    [InlineData(60000, "paid", "credited")]
    [InlineData(50000, "review", "underpaid")]
    public async Task PublishesPayableEventWithVerifiedLiveAccount(int amount, string status, string decision)
    {
        const string environment = "live";

        const string secret = "fixture-hmac";

        using var provider = new ReceivingTests.BankHandler { Host = "userapi.sepay.vn" };

        await using var host = new TestHost { SePayHandler = provider, SePayPublicOrigin = "https://campuchia.example" };

        await host.InitializeAsync();

        using var owner = await ReceivingTests.Owner(host);

        using var guest = host.CreateClient();

        var revision = await ReceivingTests.Configure(owner, "0012345678", "NGUYỄN VĂN AN", "fixture-bearer", secret, environment);

        var check = ReceivingTests.Input(revision, environment);

        var draft = await Create(owner, NewEvent("LIV1"));

        draft = await Change(owner, draft, new { revision = draft.Revision, kind = "addMember", name = "Lan" });

        draft = await AddExpense(owner, draft, "Bữa trưa", 120000, draft.Bill.Members.Select(member => member.Id).ToArray());

        var sharing = $"{Events}/{draft.Id}/sharing";

        using var unverified = await owner.PostAsJsonAsync(sharing, new SharingChange("draft", "on"));

        Assert.Equal(HttpStatusCode.BadRequest, unverified.StatusCode);

        await ReceivingTests.Post(owner, "/checks/recipient", check);

        var pending = await ReceivingTests.Post(owner, "/checks/sepay", check);

        Assert.Equal(HttpStatusCode.OK, await ReceivingTests.Deliver(guest, (string)pending["webhook"]!["code"]!,
            secret, amount: 5000, environment: environment));

        Assert.True((bool)(await ReceivingTests.Settings(owner))["verified"]!);

        using var published = await owner.PostAsJsonAsync(sharing, new SharingChange("draft", "on"));

        Assert.Equal(HttpStatusCode.OK, published.StatusCode);

        var view = await guest.GetFromJsonAsync<FriendView>("/api/shared/LIV1");

        var friend = Assert.Single(view!.Members, member => !member.IsHost);

        Assert.Equal(60000, friend.DueVnd);

        Assert.NotNull(friend.QrKey);

        using var qr = await QrRequest(guest, friend.Code, "open", friend.QrKey, shareCode: "LIV1");

        qr.EnsureSuccessStatusCode();

        var payment = (await qr.Content.ReadFromJsonAsync<JsonObject>())!;

        Assert.Equal("live", (string?)payment["environment"]);

        Assert.Equal("0012345678", (string?)payment["accountNumber"]);

        var reference = (string)payment["reference"]!;

        using var image = await QrRequest(guest, friend.Code, "image", friend.QrKey, shareCode: "LIV1");

        image.EnsureSuccessStatusCode();

        var png = await image.Content.ReadAsByteArrayAsync();

        Assert.Equal(png.AsSpan(16, 4).ToArray(), png.AsSpan(20, 4).ToArray());

        Assert.Equal(HttpStatusCode.Unauthorized, await ReceivingTests.Deliver(guest, reference, secret,
            amount: 60000, extractedCode: reference));

        Assert.Equal(HttpStatusCode.OK, await ReceivingTests.Deliver(guest, reference, secret,
            amount: 70000, extractedCode: reference, transactionId: 81000, environment: environment));

        for (var attempt = 0; attempt < 2; attempt++)
            Assert.Equal(HttpStatusCode.OK, await ReceivingTests.Deliver(guest, reference, secret,
                amount: amount, extractedCode: reference, transactionId: 81001, environment: environment));

        view = await guest.GetFromJsonAsync<FriendView>("/api/shared/LIV1");

        Assert.Equal(status, Assert.Single(view!.Members, member => !member.IsHost).Status);

        using var db = host.OpenDatabase();

        using var count = db.CreateCommand();

        count.CommandText = "SELECT Environment || ':' || Decision FROM BankReceipts";

        using var receipts = count.ExecuteReader();

        Assert.True(receipts.Read());

        Assert.Equal("live:" + decision, receipts.GetString(0));

        Assert.False(receipts.Read());
    }


    [Fact]
    public async Task IssuesOneRequestPerOfferAndRetiresItWhenTheBalanceOrDestinationChanges()
    {
        await using var host = new TestHost();

        await host.InitializeAsync();

        using var owner = await ReceivingTests.Owner(host);

        using var guest = host.CreateClient();

        using var secondGuest = host.CreateClient();

        var revision = await ReceivingTests.Configure(owner, "0012345678", "NGUYỄN VĂN AN", "fixture-bearer", "fixture-hmac");

        var draft = await Create(owner, NewEvent("TAP1"));

        draft = await Change(owner, draft, new { revision = draft.Revision, kind = "addMember", name = "Lan" });

        draft = await Change(owner, draft, new { revision = draft.Revision, kind = "addMember", name = "Minh" });

        draft = await AddExpense(owner, draft, "Bữa trưa", 930000, draft.Bill.Members.Select(member => member.Id).ToArray());

        var sharing = $"{Events}/{draft.Id}/sharing";

        using var rejected = await owner.PostAsJsonAsync(sharing, new SharingChange("draft", "on"));

        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);

        var error = await rejected.Content.ReadFromJsonAsync<JsonObject>();

        Assert.Equal("sharing_qr_setup", (string?)error!["errors"]![0]!["code"]);

        using var unavailable = await guest.GetAsync("/api/shared/TAP1");

        Assert.Equal(HttpStatusCode.NotFound, unavailable.StatusCode);

        await ReceivingTests.Post(owner, "/checks/recipient", ReceivingTests.Input(revision));

        var pending = await ReceivingTests.Post(owner, "/checks/sepay", ReceivingTests.Input(revision));

        Assert.Equal(HttpStatusCode.OK,
            await ReceivingTests.Deliver(guest, (string)pending["webhook"]!["code"]!, "fixture-hmac"));

        using var published = await owner.PostAsJsonAsync(sharing, new SharingChange("draft", "on"));

        published.EnsureSuccessStatusCode();

        var before = await SharedQr(guest);

        var lan = before.Members[1].QrKey!;

        var minh = before.Members[2].QrKey!;

        Assert.NotNull(lan);

        Assert.NotNull(minh);

        using var unissued = await QrRequest(guest, "002", "image", minh);

        Assert.Equal(HttpStatusCode.Conflict, unissued.StatusCode);

        using var overrideBody = await QrRequest(guest, "002", "open", minh, "{}");

        Assert.Equal(HttpStatusCode.BadRequest, overrideBody.StatusCode);

        Assert.Equal(0L, QrCount(host, "1=1"));

        using var emptyChunkedOpen = await QrRequest(guest, "001", "open", lan, "");

        emptyChunkedOpen.EnsureSuccessStatusCode();

        var chunkedPayment = await emptyChunkedOpen.Content.ReadFromJsonAsync<JsonObject>();

        Assert.Equal("CPCTAP100101", (string?)chunkedPayment!["reference"]);

        var concurrent = await Task.WhenAll(OpenQr(guest, "002", minh), OpenQr(secondGuest, "002", minh));

        Assert.All(concurrent, payment => Assert.Equal("CPCTAP100201", (string?)payment["reference"]));

        var lanPayment = await OpenQr(guest, "001", lan);

        Assert.Equal("CPCTAP100101", (string?)lanPayment["reference"]);

        Assert.Equal(310000L, (long)lanPayment["amount"]!);

        Assert.Equal("0012345678", (string?)lanPayment["accountNumber"]);

        Assert.Equal(2L, QrCount(host, "1=1"));

        using var image = await QrRequest(guest, "001", "image", lan);

        image.EnsureSuccessStatusCode();

        Assert.True(image.Headers.CacheControl!.NoStore);

        Assert.Equal("image/png", image.Content.Headers.ContentType!.MediaType);

        var bytes = await image.Content.ReadAsByteArrayAsync();

        Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, bytes[..8]);

        Assert.Equal(before.UpdatedAt, (await SharedQr(guest)).UpdatedAt);

        draft = await AddExpense(owner, draft, "Nước", 20000, [draft.Bill.Members[2].Id]);

        using var stale = await QrRequest(guest, "002", "image", minh);

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        var changed = await SharedQr(guest);

        Assert.Equal(lan, changed.Members[1].QrKey);

        var revisedKey = changed.Members[2].QrKey!;

        var revised = await OpenQr(guest, "002", revisedKey);

        Assert.Equal("CPCTAP100202", (string?)revised["reference"]);

        Assert.Equal(330000L, (long)revised["amount"]!);

        await Confirm(owner, $"{Events}/{draft.Id}/payments", await PaymentFor(owner, draft));

        Assert.Equal("paid", (await SharedQr(guest)).Members[1].Status);

        using var paid = await QrRequest(guest, "001", "image", lan);

        Assert.Equal(HttpStatusCode.Conflict, paid.StatusCode);

        var rotated = await ReceivingTests.Post(owner, "/sepay",
            new { revision, environment = "test", webhookSecret = "replacement-hmac" });

        revision = (long)rotated["revision"]!;

        foreach (var path in new[] { "/s/TAP1", "/api/shared/TAP1", "/api/shared/TAP1/updates" })
        {
            using var paused = await guest.GetAsync(path);

            Assert.Equal(HttpStatusCode.NotFound, paused.StatusCode);
        }

        using var pausedImage = await QrRequest(guest, "002", "image", revisedKey);

        Assert.Equal(HttpStatusCode.NotFound, pausedImage.StatusCode);

        var pausedDraft = await owner.GetFromJsonAsync<Draft>($"{Events}/{draft.Id}");

        Assert.Equal("on", pausedDraft!.ShareStatus);

        Assert.Equal("sharing_qr_setup", pausedDraft.SharingBlock);

        var recheck = await ReceivingTests.Post(owner, "/checks/sepay", ReceivingTests.Input(revision));

        Assert.Equal(HttpStatusCode.OK, await ReceivingTests.Deliver(guest, (string)recheck["webhook"]!["code"]!,
            "replacement-hmac", transactionId: 12346));

        Assert.Equal(revisedKey, (await SharedQr(guest)).Members[2].QrKey);

        using var hidden = await owner.PostAsJsonAsync(sharing, new SharingChange("on", "off"));

        hidden.EnsureSuccessStatusCode();

        using var revoked = await QrRequest(guest, "002", "image", revisedKey);

        Assert.Equal(HttpStatusCode.NotFound, revoked.StatusCode);

        Assert.Equal(1L, QrCount(host, "ClosedAt IS NULL"));

        await ReceivingTests.Post(owner, "/recipient",
            new { revision, environment = "test", beneficiary = "NGUYỄN VĂN AN", accountNumber = "0099945678" });

        Assert.Equal(0L, QrCount(host, "ClosedAt IS NULL"));

        Assert.Equal(1L, QrCount(host, "CloseReason='destination_changed'"));
    }


    private static async Task<FriendView> SharedQr(HttpClient guest) =>
        (await guest.GetFromJsonAsync<FriendView>("/api/shared/TAP1"))!;

    private static async Task<JsonObject> OpenQr(HttpClient guest, string member, string key)
    {
        using var response = await QrRequest(guest, member, "open", key);

        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    private static async Task<HttpResponseMessage> QrRequest(HttpClient guest, string member, string action, string key,
        string? chunkedBody = null, string shareCode = "TAP1")
    {
        using var request = new HttpRequestMessage(action == "open" ? HttpMethod.Post : HttpMethod.Get,
            $"/api/shared/{shareCode}/members/{member}/qr/{action}");

        request.Headers.Add("X-QR-Key", key);

        if (chunkedBody is not null)
        {
            request.Content = new StringContent(chunkedBody);

            request.Headers.TransferEncodingChunked = true;
        }

        return await guest.SendAsync(request);
    }

    private static long QrCount(TestHost host, string predicate)
    {
        using var database = host.OpenDatabase();

        using var query = database.CreateCommand();

        query.CommandText = "SELECT COUNT(*) FROM PaymentRequests WHERE " + predicate;

        return (long)query.ExecuteScalar()!;
    }
}
