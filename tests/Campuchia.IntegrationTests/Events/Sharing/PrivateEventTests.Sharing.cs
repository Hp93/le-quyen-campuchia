using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace Campuchia.IntegrationTests;

public sealed partial class PrivateEventTests
{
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
}
