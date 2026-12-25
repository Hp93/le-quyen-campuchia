using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Campuchia.IntegrationTests;

public class PrivateEventTests(TestHost host) : IClassFixture<TestHost>
{
    private const string Events = "/api/host/events";


    #region Access control

    [Theory]
    [InlineData("missing", "fixture-a@gmail.com")]
    [InlineData("unverified", "fixture-a@gmail.com")]
    [InlineData("external", "external@example.org")]
    [InlineData("fixture-a", "")]
    [InlineData("fixture-a", "fixture-a+other@gmail.com")]
    public async Task DeniesSignInWithoutAMatchingVerifiedGoogleAddress(string credential, string allowedEmail)
    {
        var original = host.AllowedEmail;

        try
        {
            host.AllowedEmail = allowedEmail;

            using var client = host.CreateClient();

            using var response = await SignIn(client, credential);

            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

            using var session = await client.GetAsync(Events);

            Assert.Equal(HttpStatusCode.Unauthorized, session.StatusCode);
        }
        finally
        {
            host.AllowedEmail = original;
        }
    }

    [Fact]
    public async Task ChangingTheAddressBlocksOldSessionsAndKeepsDraftsWithTheirGoogleAccount()
    {
        var original = host.AllowedEmail;

        using var client = await SignedInClient("fixture-a");

        var draft = await Create(client, NewEvent("MAIL"));

        try
        {
            host.AllowedEmail = "renamed@gmail.com";

            using var rejected = await client.GetAsync(Events);

            Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);

            using var renamed = await SignedInClient("renamed");

            var reopened = await renamed.GetFromJsonAsync<Draft>($"{Events}/{draft.Id}");

            Assert.Equal(draft.Id, reopened!.Id);

            Assert.Equal("Hùng", reopened.Bill.Members[0].Name);

            var next = await Create(renamed, NewEvent("NEW1"));

            Assert.Equal("Hùng Nguyễn", next.Bill.Members[0].Name);

            using var connection = host.OpenDatabase();

            using var command = connection.CreateCommand();

            command.CommandText = """
                SELECT Email, Name, DisplayName FROM Accounts
                WHERE Provider = 'Google' AND ProviderUserId = 'fixture-a'
                """;

            using var profile = command.ExecuteReader();

            Assert.True(profile.Read());

            Assert.Equal("renamed@gmail.com", profile.GetString(0));

            Assert.Equal("Hùng Nguyễn", profile.GetString(1));

            Assert.True(profile.IsDBNull(2));
        }
        finally
        {
            host.AllowedEmail = original;
        }
    }

    [Fact]
    public async Task RequiresAnAdmittedIdentityAndMatchingSignInCookie()
    {
        using var client = host.CreateClient();

        using var page = await client.GetAsync("/index.html");

        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);

        Assert.Equal("/sign-in", page.Headers.Location?.OriginalString);

        using var unsigned = await client.GetAsync(Events);

        Assert.Equal(HttpStatusCode.Unauthorized, unsigned.StatusCode);

        using var missingCookie = await SignIn(client, "fixture-a", sendCookie: false);

        Assert.Equal(HttpStatusCode.BadRequest, missingCookie.StatusCode);

        using var denied = await SignIn(client, "stranger");

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        using var afterDenial = await client.GetAsync(Events);

        Assert.Equal(HttpStatusCode.Unauthorized, afterDenial.StatusCode);
    }

    [Fact]
    public async Task RequiresAntiforgeryAndRevokesTheSessionOnSignOut()
    {
        using var client = host.CreateClient();

        using var signedIn = await SignIn(client, "fixture-a");

        Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);

        using var missingToken = await client.PostAsJsonAsync(Events, NewEvent("CSRF"));

        Assert.Equal(HttpStatusCode.Forbidden, missingToken.StatusCode);

        await AddAntiforgeryToken(client);

        using var logout = await client.PostAsync("/api/host/sign-out", null);

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);

        using var replay = host.CreateClient();

        var cookie = signedIn.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-Campuchia="));

        replay.DefaultRequestHeaders.Add("Cookie", cookie.Split(';')[0]);

        using var response = await replay.GetAsync(Events);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task IsolatesListsDetailsAndChangesEvenWithTheSameCreationKey()
    {
        using var first = await SignedInClient("fixture-a");

        using var second = await SignedInClient("fixture-b");

        var input = NewEvent("ACC1");

        var own = await Create(first, input);

        var other = await Create(second, input with { Code = "ACC2" });

        Assert.NotEqual(own.Id, other.Id);

        var rows = await first.GetFromJsonAsync<JsonArray>(Events);

        Assert.Contains(rows!, row => (long?)row!["id"] == own.Id);

        Assert.DoesNotContain(rows!, row => (long?)row!["id"] == other.Id);

        using var details = await second.GetAsync($"{Events}/{own.Id}");

        Assert.Equal(HttpStatusCode.NotFound, details.StatusCode);

        using var editor = await second.GetAsync($"/events/{own.Id}");

        Assert.Equal(HttpStatusCode.NotFound, editor.StatusCode);

        using var foreignEdit = await second.PostAsJsonAsync($"{Events}/{own.Id}/changes",
            new { revision = 1, kind = "addMember", name = "An" });

        Assert.Equal(HttpStatusCode.NotFound, foreignEdit.StatusCode);

        using var foreignMember = await first.PostAsJsonAsync($"{Events}/{own.Id}/changes",
            new { revision = 1, kind = "addExpense", label = "Kem", amount = 80000, participantIds = new[] { other.Bill.HostId } });

        Assert.Equal(HttpStatusCode.BadRequest, foreignMember.StatusCode);

        var saved = await first.GetFromJsonAsync<Draft>($"{Events}/{own.Id}");

        Assert.Equal(1, saved!.Revision);

        Assert.Empty(saved.Bill.Expenses);
    }

    #endregion


    #region Persistence and retries

    [Fact]
    public async Task ReloadsTheSavedBillInAFreshSession()
    {
        using var client = await SignedInClient("fixture-a");

        var draft = await Create(client, NewEvent("TAP1"));

        foreach (var name in new[] { "Lan", "Minh", "An" })
            draft = await Change(client, draft, new { revision = draft.Revision, kind = "addMember", name });

        var members = draft.Bill.Members.Select(m => m.Id).ToArray();

        draft = await AddExpense(client, draft, "Lunch", 600000, members);

        draft = await AddExpense(client, draft, "Karaoke", 360000, members[..3]);

        draft = await AddExpense(client, draft, "Kem", 80000, members[1..3]);

        using var reopened = await SignedInClient("fixture-a");

        var saved = await reopened.GetFromJsonAsync<Draft>($"{Events}/{draft.Id}");

        Assert.Equal(1_040_000, saved!.Result.TotalVnd);

        Assert.Equal(770_000, saved.Result.CollectVnd);

        Assert.Equal(new long[] { 270000, 310000, 310000, 150000 }, saved.Result.Members.Select(m => m.CostVnd));

        Assert.Equal(members[1..3], saved.Bill.Expenses[2].ParticipantIds);
    }

    [Fact]
    public async Task RetriesCreationAndRejectsStaleEditsWithoutDuplicatingAnExpense()
    {
        using var client = await SignedInClient("fixture-a");

        var input = NewEvent("SAVE");

        var draft = await Create(client, input);

        var updated = await AddExpense(client, draft, "Kem", 999_999_999_999, [draft.Bill.HostId]);

        var retry = await Create(client, input);

        Assert.Equal(updated.Id, retry.Id);

        Assert.Equal(updated.Revision, retry.Revision);

        using var conflict = await client.PostAsJsonAsync($"{Events}/{draft.Id}/changes",
            new { revision = draft.Revision, kind = "addExpense", label = "Kem", amount = 999_999_999_999, participantIds = new[] { draft.Bill.HostId } });

        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);

        var current = await conflict.Content.ReadFromJsonAsync<Draft>();

        Assert.Equal(999_999_999_999, Assert.Single(current!.Bill.Expenses).Amount);

        Assert.Equal(2, current.Revision);
    }

    [Fact]
    public async Task RollsBackInvalidNamesAndRetiresRemovedMemberNumbers()
    {
        using var client = await SignedInClient("fixture-a");

        var draft = await Create(client, NewEvent("TEAM"));

        draft = await Change(client, draft, new { revision = 1, kind = "addMember", name = "Lan" });

        using var duplicate = await client.PostAsJsonAsync($"{Events}/{draft.Id}/changes",
            new { revision = 2, kind = "addMember", name = " lan " });

        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);

        draft = await Change(client, draft, new { revision = 2, kind = "addMember", name = "Minh" });

        var minh = draft.Bill.Members[2];

        Assert.Equal("002", minh.Code);

        draft = await Change(client, draft, new { revision = 3, kind = "renameMember", id = minh.Id, name = "Minh P." });

        Assert.Equal(minh with { Name = "Minh P." }, draft.Bill.Members[2]);

        draft = await Change(client, draft, new { revision = 4, kind = "removeMember", id = minh.Id });

        draft = await Change(client, draft, new { revision = 5, kind = "addMember", name = "An" });

        Assert.Equal("003", draft.Bill.Members[2].Code);
    }

    #endregion


    #region Test requests

    private static async Task<HttpResponseMessage> SignIn(HttpClient client, string subject, bool sendCookie = true)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/auth/google")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["credential"] = subject,
                ["g_csrf_token"] = "paired"
            })
        };

        if (sendCookie)
            request.Headers.Add("Cookie", "g_csrf_token=paired");

        return await client.SendAsync(request);
    }

    private async Task<HttpClient> SignedInClient(string subject)
    {
        var client = host.CreateClient();

        using var response = await SignIn(client, subject);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);

        await AddAntiforgeryToken(client);

        return client;
    }

    private static async Task AddAntiforgeryToken(HttpClient client)
    {
        var session = await client.GetFromJsonAsync<JsonObject>("/api/host/session");

        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", (string)session!["token"]!);
    }

    private static CreateDraft NewEvent(string code) => new(Guid.NewGuid(), "Đi chơi", "2026-12-24", code);

    private static Task<Draft> Create(HttpClient client, CreateDraft draft) => Save(client, Events, draft);

    private static Task<Draft> Change(HttpClient client, Draft draft, object change) =>
        Save(client, $"{Events}/{draft.Id}/changes", change);

    private static Task<Draft> AddExpense(HttpClient client, Draft draft, string label, long amount, string[] participantIds) =>
        Change(client, draft, new { revision = draft.Revision, kind = "addExpense", label, amount, participantIds });

    private static async Task<Draft> Save(HttpClient client, string path, object input)
    {
        using var response = await client.PostAsJsonAsync(path, input);

        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<Draft>())!;
    }

    #endregion
}
