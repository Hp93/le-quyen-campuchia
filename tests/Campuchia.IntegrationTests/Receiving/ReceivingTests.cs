using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace Campuchia.IntegrationTests;

public sealed class ReceivingTests
{
    internal const string Path = "/api/host/receiving";
    internal const string Webhook = "/api/webhooks/sepay/test";
    private const string Number = "0012345678";
    private const string Holder = "NGUYỄN VĂN AN";
    private const string Secret = "fixture-hmac";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("matching")]
    public async Task VerifiesOnlyTheCurrentSignedProbeWithoutCreatingPayments(string? extractedCode)
    {
        using var provider = new BankHandler();

        await using var host = new TestHost { SePayHandler = provider };

        await host.InitializeAsync();

        using var guest = host.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync(Path)).StatusCode);

        using var owner = await Owner(host);

        var revision = await Configure(owner, Number, Holder, "fixture-bearer", Secret);

        var settings = await Settings(owner);

        Assert.Equal("5678", (string?)settings["lastFour"]);

        Assert.DoesNotContain(Number, settings.ToJsonString());

        Assert.DoesNotContain(Secret, settings.ToJsonString());

        var shown = await Post(owner, "/reveal", Input(revision));

        Assert.Equal(Number, (string?)shown["accountNumber"]);

        var recipient = await Post(owner, "/checks/recipient", Input(revision));

        Assert.Equal("passed", State(recipient, "recipient"));

        Assert.Equal("unchecked", State(recipient, "api"));

        Assert.StartsWith("iVBOR", (string?)(await Post(owner, "/sample", Input(revision)))["png"]);

        var pending = await Post(owner, "/checks/sepay", Input(revision));

        Assert.Equal("passed", State(pending, "api"));

        Assert.Equal("pending", State(pending, "webhook"));

        var code = (string)pending["webhook"]!["code"]!;

        Assert.Matches("^CPC[A-Z0-9]{4}000[A-Z0-9]{2}$", code);

        Assert.Equal(HttpStatusCode.Unauthorized, await Deliver(guest, code, "incorrect"));

        Assert.Equal(HttpStatusCode.OK, await Deliver(guest, code, Secret, amount: 2000));

        Assert.Equal(HttpStatusCode.OK, await Deliver(guest, code, Secret, extractedCode: "CPCNOPE00001"));

        Assert.Equal(HttpStatusCode.OK, await Deliver(guest, code + " unrelated text", Secret));

        Assert.Equal("pending", State(await Settings(owner), "webhook"));

        var providerCode = extractedCode == "matching" ? code : extractedCode;

        var replies = await Task.WhenAll(Deliver(guest, code, Secret, extractedCode: providerCode),
            Deliver(guest, code, Secret, extractedCode: providerCode));

        Assert.All(replies, status => Assert.Equal(HttpStatusCode.OK, status));

        Assert.True((bool)(await Settings(owner))["verified"]!);

        await host.Restart();

        using var reopened = await Owner(host);

        Assert.False((bool)(await Settings(reopened))["verified"]!);

        using var db = host.OpenDatabase();

        using var query = db.CreateCommand();

        query.CommandText = "SELECT count(*) FROM WebhookProbes WHERE SePayId IS NOT NULL";

        Assert.Equal(1L, query.ExecuteScalar());

        query.CommandText = "SELECT count(*) FROM PaymentEntries";

        Assert.Equal(0L, query.ExecuteScalar());
    }

    [Fact]
    public async Task SwitchesProfilesAndRejectsStaleAndCrossAccountActions()
    {
        using var provider = new BankHandler();

        await using var host = new TestHost { SePayHandler = provider };

        await host.InitializeAsync();

        using var a = await Owner(host);

        using var b = await Owner(host, "fixture-b");

        var revision = await Configure(a, Number, Holder, "fixture-bearer", Secret);

        Assert.Null((await Settings(b))["lastFour"]);

        Assert.Equal(HttpStatusCode.Conflict,
            (await b.PostAsJsonAsync(Path + "/reveal", Input(revision))).StatusCode);

        var live = await Post(a, "/sepay", new { revision, environment = "live" });

        Assert.Null(live["lastFour"]);

        Assert.Equal(HttpStatusCode.Conflict,
            (await a.PostAsJsonAsync(Path + "/reveal", Input(revision))).StatusCode);

        var back = await Post(a, "/sepay", Input((long)live["revision"]!));

        Assert.Equal("5678", (string?)back["lastFour"]);

        Assert.Equal("unchecked", State(back, "recipient"));

        a.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");

        Assert.Equal(HttpStatusCode.Forbidden,
            (await a.PostAsJsonAsync(Path + "/reveal", Input((long)back["revision"]!))).StatusCode);
    }

    [Fact]
    public async Task SeparatesInvalidTokenWrongAccountAndLateCallback()
    {
        using var provider = new BankHandler { RejectToken = true };

        var clock = new ProbeClock();

        await using var host = new TestHost { SePayHandler = provider, ReceivingClock = clock };

        await host.InitializeAsync();

        using var owner = await Owner(host);

        using var guest = host.CreateClient();

        var revision = await Configure(owner, Number, Holder, "fixture-bearer", Secret);

        var invalid = await Post(owner, "/checks/sepay", Input(revision));

        Assert.Equal("invalid_token", (string?)invalid["api"]!["reason"]);

        Assert.Equal("pending", State(invalid, "webhook"));

        provider.RejectToken = false;

        provider.MissingAccount = true;

        var wrong = await Post(owner, "/checks/recipient", Input(revision));

        Assert.Equal("account_missing", (string?)wrong["recipient"]!["reason"]);

        provider.MissingAccount = false;

        Assert.Equal("passed", State(await Post(owner, "/checks/recipient", Input(revision)), "recipient"));

        var pending = await Post(owner, "/checks/sepay", Input(revision));

        var code = (string)pending["webhook"]!["code"]!;

        clock.Advance(TimeSpan.FromMinutes(5));

        Assert.Equal(HttpStatusCode.OK, await Deliver(guest, code, Secret, time: clock.GetUtcNow()));

        var expired = await Settings(owner);

        Assert.Equal("passed", State(expired, "recipient"));

        Assert.Equal("passed", State(expired, "api"));

        Assert.Equal("expired", State(expired, "webhook"));

        Assert.False((bool)expired["verified"]!);
    }

    [Theory]
    [InlineData(0, "personal", "api", "account_inactive")]
    [InlineData(1, "business", "api", "account_type")]
    [InlineData(1, "personal", "sms", "account_connection")]
    public async Task ExplainsWhyAnExactAccountCouldNotBeVerified(int active, string accountType,
        string connection, string reason)
    {
        using var provider = new BankHandler { Active = active, AccountType = accountType, Connection = connection };

        await using var host = new TestHost { SePayHandler = provider };

        await host.InitializeAsync();

        using var owner = await Owner(host);

        var revision = await Configure(owner, Number, Holder, "fixture-bearer", Secret);

        var result = await Post(owner, "/checks/recipient", Input(revision));

        Assert.Equal("failed", State(result, "recipient"));

        Assert.Equal(reason, (string?)result["recipient"]!["reason"]);

        Assert.False((bool)result["verified"]!);
    }

    [Theory]
    [InlineData("1", "individual", "api", false, "passed", null)]
    [InlineData("1", "individual", "api+sms", false, "passed", null)]
    [InlineData("1", "personal", "api", false, "passed", null)]
    [InlineData("0", "individual", "api", false, "failed", "account_inactive")]
    [InlineData("invalid", "individual", "api", false, "failed", "provider_unavailable")]
    [InlineData("1", "individual", null, false, "failed", "account_connection")]
    [InlineData("1", "individual", "api", true, "failed", "account_va_only")]
    public async Task ReadsSePayAccountTypeAndStringActiveFlag(string active, string accountType,
        string? connection, bool vaOnly, string expectedState, string? expectedReason)
    {
        using var provider = new BankHandler { Active = active, AccountType = accountType, Connection = connection, VaOnly = vaOnly };

        await using var host = new TestHost { SePayHandler = provider };

        await host.InitializeAsync();

        using var owner = await Owner(host);

        var revision = await Configure(owner, Number, Holder, "fixture-bearer", Secret);

        var recipient = await Post(owner, "/checks/recipient", Input(revision));

        Assert.Equal(expectedState, State(recipient, "recipient"));

        Assert.Equal(expectedReason, (string?)recipient["recipient"]!["reason"]);

        var sePay = await Post(owner, "/checks/sepay", Input(revision));

        Assert.Equal(expectedState, State(sePay, "api"));

        Assert.Equal(expectedReason, (string?)sePay["api"]!["reason"]);
    }

    [Fact]
    public async Task LogsProviderStatusAndReasonWithoutLoggingRequestOrResponseData()
    {
        using var provider = new BankHandler { RejectToken = true };

        using var http = new HttpClient(provider);

        var logger = new CaptureLogger<SePay>();

        using var activity = new System.Diagnostics.Activity("lookup-test").Start();

        var result = await new SePay(http, logger).Find("test", "fixture-bearer", Number, CancellationToken.None);

        Assert.Equal("invalid_token", result.Reason);

        var entries = string.Join("\n", logger.Entries);

        Assert.Contains("HTTP 401", entries);

        Assert.Contains("invalid_token", entries);

        Assert.Contains(activity.TraceId.ToString(), entries);

        Assert.DoesNotContain("fixture-bearer", entries);

        Assert.DoesNotContain("private-response-marker", entries);

        Assert.DoesNotContain(Number, entries);
    }

    [Fact]
    public async Task LogsSafeReasonsForRejectedWebhookAuthentication()
    {
        var logger = new CaptureLogger<Receiving>();

        await using var host = new TestHost { ReceivingLogger = logger };

        await host.InitializeAsync();

        using var owner = await Owner(host);

        using var guest = host.CreateClient();

        await Configure(owner, Number, Holder, "fixture-bearer", Secret);

        using var unsigned = await guest.PostAsJsonAsync(Webhook, new { content = "private-memo-marker" });

        Assert.Equal(HttpStatusCode.Unauthorized, unsigned.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, await Deliver(guest, "private-memo-marker", "wrong-signing-key"));

        Assert.Equal(HttpStatusCode.Unauthorized,
            await Deliver(guest, "private-memo-marker", Secret, time: DateTimeOffset.UtcNow.AddMinutes(-6)));

        var entries = string.Join("\n", logger.Entries);

        Assert.Contains("signing_headers_missing_or_duplicate", entries);

        Assert.Contains("signature_mismatch", entries);

        Assert.Contains("timestamp_outside_window", entries);

        foreach (var value in new[] { Number, Secret, "wrong-signing-key", "private-memo-marker", Webhook })
            Assert.DoesNotContain(value, entries);
    }


    internal static async Task<HttpClient> Owner(TestHost host, string subject = "fixture-a")
    {
        var client = host.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Post, "/auth/google")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["credential"] = subject, ["g_csrf_token"] = "paired" })
        };

        request.Headers.Add("Cookie", "g_csrf_token=paired");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);

        var session = await client.GetFromJsonAsync<JsonObject>("/api/host/session");

        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", (string)session!["token"]!);

        return client;
    }

    internal static async Task VerifyTestRecipient(HttpClient owner, HttpClient guest)
    {
        var settings = await Settings(owner);

        if ((bool)settings["verified"]!)
            return;

        var revision = (long)settings["revision"]!;

        if (revision == 0)
            revision = await Configure(owner, Number, Holder, "fixture-bearer", Secret);

        await Post(owner, "/checks/recipient", Input(revision));

        var pending = await Post(owner, "/checks/sepay", Input(revision));

        Assert.Equal(HttpStatusCode.OK, await Deliver(guest, (string)pending["webhook"]!["code"]!, Secret,
            transactionId: Random.Shared.NextInt64(1_000_000, 100_000_000)));

        Assert.True((bool)(await Settings(owner))["verified"]!);
    }

    internal static async Task<long> Configure(HttpClient owner, string number, string holder, string token, string secret,
        string environment = "test")
    {
        var revision = environment == "test" ? 0 : (long)(await Post(owner, "/sepay", Input(0, environment)))["revision"]!;

        var saved = await Post(owner, "/recipient", new { revision, environment, beneficiary = holder, accountNumber = number });

        saved = await Post(owner, "/sepay", new { revision = (long)saved["revision"]!, environment, apiToken = token, webhookSecret = secret });

        return (long)saved["revision"]!;
    }

    [Fact]
    public async Task LiveProbeAcceptsPositiveAmountWithTheMatchingMemo()
    {
        const string environment = "live";

        using var provider = new BankHandler { Host = "userapi.sepay.vn" };

        await using var host = new TestHost { SePayHandler = provider, SePayPublicOrigin = "https://campuchia.example" };

        await host.InitializeAsync();

        using var owner = await Owner(host);

        using var guest = host.CreateClient();

        var credentials = await Post(owner, "/sepay", new { revision = 0, environment, apiToken = "fixture-bearer", webhookSecret = Secret });

        var recipient = await Post(owner, "/recipient", new { revision = (long)credentials["revision"]!, environment, beneficiary = Holder, accountNumber = Number });

        var pending = await Post(owner, "/checks/sepay", new { revision = (long)recipient["revision"]!, environment });

        Assert.Equal("pending", State(pending, "webhook"));

        var code = (string)pending["webhook"]!["code"]!;

        Assert.Equal(HttpStatusCode.OK, await Deliver(guest, code, Secret, amount: 0, environment: environment));

        Assert.Equal(HttpStatusCode.OK, await Deliver(guest, code + " extra", Secret, amount: 5000, environment: environment));

        Assert.Equal("pending", State(await Settings(owner), "webhook"));

        Assert.Equal(HttpStatusCode.OK, await Deliver(guest, code, Secret, amount: 5000, environment: environment));

        Assert.Equal("passed", State(await Settings(owner), "webhook"));
    }


    internal static async Task<JsonObject> Settings(HttpClient owner) =>
        (await owner.GetFromJsonAsync<JsonObject>(Path))!;

    internal static async Task<JsonObject> Post(HttpClient owner, string action, object input)
    {
        using var response = await owner.PostAsJsonAsync(Path + action, input);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    internal static object Input(long revision, string environment = "test") => new { revision, environment };

    internal static string? State(JsonObject settings, string check) => (string?)settings[check]!["state"];


    internal static async Task<HttpStatusCode> Deliver(HttpClient guest, string code, string secret, int amount = 1000,
        DateTimeOffset? time = null, string? extractedCode = null, long transactionId = 12345, DateTimeOffset? booked = null,
        string environment = "test")
    {
        var body = System.Text.Json.JsonSerializer.Serialize(new
        {
            id = transactionId, gateway = "TPBank", accountNumber = Number, transferType = "in",
            transferAmount = amount, code = extractedCode, content = code,
            transactionDate = (booked ?? DateTimeOffset.UtcNow).ToOffset(TimeSpan.FromHours(7)).ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)
        });

        var timestamp = (time ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);

        var signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(timestamp + "." + body));

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/webhooks/sepay/{environment}")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };

        request.Headers.Add("X-SePay-Timestamp", timestamp);

        request.Headers.Add("X-SePay-Signature", "sha256=" + Convert.ToHexString(signature));

        using var response = await guest.SendAsync(request);

        return response.StatusCode;
    }

    internal class BankHandler : HttpMessageHandler
    {
        internal string Host { get; init; } = "userapi-sandbox.sepay.vn";

        internal bool RejectToken { get; set; }

        internal bool MissingAccount { get; set; }

        internal object Active { get; init; } = 1;

        internal string AccountType { get; init; } = "personal";

        internal string? Connection { get; init; } = "api";

        internal bool VaOnly { get; init; }


        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(Host, request.RequestUri!.Host);

            Assert.Equal("fixture-bearer", request.Headers.Authorization?.Parameter);

            if (RejectToken)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
                {
                    Content = new StringContent("private-response-marker")
                });

            var page = request.RequestUri.Query.EndsWith("page=2", StringComparison.Ordinal) ? 2 : 1;

            var accounts = page == 2 && !MissingAccount ? new object[] { new
            {
                id = "52f9cca2-deed-4504-82f0-d405703ddd6b", bank_short_name = "TPBank", account_number = Number, account_type = AccountType,
                account_holder_name = Holder, active = Active, connection_type = Connection, va_only = VaOnly
            } } : [];

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    status = "success", data = accounts,
                    meta = new { pagination = new { current_page = page, last_page = 2, has_more = page == 1 } }
                })
            });
        }
    }


    private sealed class CaptureLogger<T> : ILogger<T>
    {
        public List<string> Entries { get; } = [];


        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel level) => true;

        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? error,
            Func<TState, Exception?, string> formatter)
        {
            Assert.Null(error);

            Entries.Add(formatter(state, error));
        }
    }


    private sealed class ProbeClock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UtcNow;


        public override DateTimeOffset GetUtcNow() => now;

        public void Advance(TimeSpan duration) => now += duration;
    }
}
