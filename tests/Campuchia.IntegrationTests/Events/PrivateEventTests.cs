using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace Campuchia.IntegrationTests;

public partial class PrivateEventTests(TestHost host) : IClassFixture<TestHost>
{
    private const string Events = "/api/host/events";


    #region Persistence and retries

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
