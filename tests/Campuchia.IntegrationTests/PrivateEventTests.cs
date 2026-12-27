using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace Campuchia.IntegrationTests;

public partial class PrivateEventTests(TestHost host) : IClassFixture<TestHost>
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


    #region Shared events

    [Fact]
    public void RepeatsStartupOnCurrentSchemaWithoutResettingSharing()
    {
        var directory = Directory.CreateTempSubdirectory("CampuchiaSchema-");

        Database? reopened = null;

        try
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(directory.FullName, "campuchia.db"),
                Pooling = false
            }.ToString());

            connection.Open();

            using var command = connection.CreateCommand();

            using var schema = typeof(Database).Assembly.GetManifestResourceStream("Campuchia.Schema.sql")!;

            using var reader = new StreamReader(schema);

            command.CommandText = reader.ReadToEnd();

            command.ExecuteNonQuery();

            command.CommandText = """
                INSERT INTO Accounts (AccountId, Provider, ProviderUserId, CreatedAt) VALUES (1, 'Google', 'fixture-a', 'now');
                INSERT INTO Events (EventId, AccountId, EventCode, Title, EventDate, CreateKey, UpdatedAt)
                VALUES (42, 1, 'EX42', 'Existing draft', '2026-12-24', 'fixture-event', 'now');
                INSERT INTO Members (EventId, MemberNo, DisplayName) VALUES (42, 0, 'Host');
                """;

            command.ExecuteNonQuery();

            reopened = new Database(directory.FullName);

            command.CommandText = "SELECT Title || ':' || ShareStatus FROM Events WHERE EventId = 42";

            Assert.Equal("Existing draft:draft", command.ExecuteScalar());

            command.CommandText = "SELECT DisplayName FROM Members WHERE EventId = 42 AND MemberNo = 0";

            Assert.Equal("Host", command.ExecuteScalar());

            command.CommandText = "UPDATE Events SET ShareStatus = 'off' WHERE EventId = 42";

            command.ExecuteNonQuery();

            _ = new Database(directory.FullName);

            command.CommandText = "SELECT ShareStatus FROM Events WHERE EventId = 42";

            Assert.Equal("off", command.ExecuteScalar());
        }
        finally
        {
            if (reopened is not null)
            {
                using var connection = reopened.Open();

                SqliteConnection.ClearPool(connection);
            }

            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ServesTheLiveBillAtTheSameUrlAfterSharingIsRestored()
    {
        using var owner = await SignedInClient("fixture-a");

        using var other = await SignedInClient("fixture-b");

        using var guest = host.CreateClient();

        var draft = await Create(owner, NewEvent("LIVE"));

        await ReceivingTests.VerifyTestRecipient(owner, guest);

        var sharing = $"{Events}/{draft.Id}/sharing";

        var publish = new SharingChange("draft", "on");

        using var rejected = await owner.PostAsJsonAsync(sharing, publish);

        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);

        using var privatePage = await guest.GetAsync("/s/LIVE");

        Assert.Equal(HttpStatusCode.NotFound, privatePage.StatusCode);

        using var foreignPublish = await other.PostAsJsonAsync(sharing, publish);

        Assert.Equal(HttpStatusCode.NotFound, foreignPublish.StatusCode);

        using var guestPublish = await guest.PostAsJsonAsync(sharing, publish);

        Assert.Equal(HttpStatusCode.Unauthorized, guestPublish.StatusCode);

        foreach (var name in new[] { "Lan", "Minh", "An" })
            draft = await Change(owner, draft, new { revision = draft.Revision, kind = "addMember", name });

        var members = draft.Bill.Members.Select(m => m.Id).ToArray();

        draft = await AddExpense(owner, draft, "Ăn trưa", 600000, members);

        draft = await AddExpense(owner, draft, "Karaoke", 360000, members[..3]);

        draft = await AddExpense(owner, draft, "Kem", 80000, members[1..3]);

        host.SetSettlement(draft.Id, new SettlementFacts(new Dictionary<string, MemberSettlement>
        {
            [members[1]] = new(310000)
        }));

        using var opened = await owner.PostAsJsonAsync(sharing, publish);

        var state = await opened.Content.ReadFromJsonAsync<JsonObject>();

        opened.EnsureSuccessStatusCode();

        Assert.Equal("/s/LIVE", (string?)state!["path"]);

        using var html = await guest.GetAsync("/s/LIVE");

        html.EnsureSuccessStatusCode();

        Assert.True(html.Headers.CacheControl!.NoStore);

        Assert.Equal("noindex, nofollow", Assert.Single(html.Headers.GetValues("X-Robots-Tag")));

        var paid = await guest.GetFromJsonAsync<FriendView>("/api/shared/LIVE");

        Assert.Equal(4, paid!.ActiveMemberCount);

        Assert.Equal(2, paid.FriendsToPay);

        Assert.Equal("paid", paid.Members[1].Status);

        Assert.Equal(new long[] { 150000, 120000, 40000 }, paid.Members[1].Lines.Select(line => line.ParticipationVnd));

        Assert.Equal("due", paid.Members[2].Status);

        var json = await guest.GetFromJsonAsync<JsonObject>("/api/shared/LIVE");

        Assert.Equal(new[] { "title", "date", "activeMemberCount", "friendsToPay", "status", "pendingReason", "updatedAt", "members", "hostDetail" },
            json!.Select(field => field.Key));

        using var cancel = await owner.PostAsJsonAsync(sharing, new SharingChange("on", "off"));

        cancel.EnsureSuccessStatusCode();

        using var retry = await owner.PostAsJsonAsync(sharing, new SharingChange("on", "off"));

        retry.EnsureSuccessStatusCode();

        foreach (var path in new[] { "/s/LIVE", "/api/shared/LIVE", "/api/shared/LIVE/updates" })
        {
            using var disabled = await guest.GetAsync(path);

            Assert.Equal(HttpStatusCode.NotFound, disabled.StatusCode);
        }

        using var codeEdit = await owner.PostAsJsonAsync($"{Events}/{draft.Id}/changes",
            new { revision = draft.Revision, kind = "details", title = draft.Title, date = draft.Date, code = "EDIT" });

        Assert.Equal(HttpStatusCode.BadRequest, codeEdit.StatusCode);

        await AddExpense(owner, draft, "Taxi", 120000, members[..3]);

        using var restored = await owner.PostAsJsonAsync(sharing, new SharingChange("off", "on"));

        restored.EnsureSuccessStatusCode();

        var live = await guest.GetFromJsonAsync<FriendView>("/api/shared/LIVE");

        Assert.Equal(310000, live!.Members[1].NetRepaidVnd);

        Assert.Equal(40000, live.Members[1].DueVnd);

        Assert.Equal(350000, live.Members[2].DueVnd);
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

    private static async Task<Draft> Change(HttpClient client, Draft draft, object change)
    {
        var path = $"{Events}/{draft.Id}/changes";

        var command = JsonSerializer.SerializeToNode(change, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

        if (command["kind"]!.GetValue<string>() is not ("addExpense" or "editExpense" or "deleteExpense" or "removeMember"))
            return await Save(client, path, change);

        var preview = await PreviewChange(client, path, change);

        using var response = await SaveReviewedChange(client, path, change, preview["previewToken"]!.GetValue<string>());

        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<Draft>())!;
    }

    private static async Task<JsonObject> PreviewChange(HttpClient client, string path, object change)
    {
        using var response = await client.PostAsJsonAsync(path + "/preview", change);

        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    private static async Task<HttpResponseMessage> SaveReviewedChange(HttpClient client, string path, object change, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(change) };

        request.Headers.Add("X-Correction-Preview", token);

        return await client.SendAsync(request);
    }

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
