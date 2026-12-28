using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace Campuchia.IntegrationTests;

public sealed partial class PrivateEventTests
{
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
}
