using System.Net.Http.Json;

namespace Campuchia.IntegrationTests;

public sealed partial class PrivateEventTests
{
    [Theory]
    [InlineData("/host/index.html")]
    [InlineData("/guest/shared.html")]
    [InlineData("/shared.html")]
    public async Task PageFilesCannotBypassHostOrSharingChecks(string path)
    {
        using var guest = host.CreateClient();

        using var response = await guest.GetAsync(path);

        Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("/host/editor.js")]
    [InlineData("/host/payments.js")]
    [InlineData("/host/receiving.js")]
    [InlineData("/guest/shared.js")]
    [InlineData("/common/breakdown.js")]
    [InlineData("/common/friend-view.js")]
    [InlineData("/common/icons.js")]
    [InlineData("/common/payment-qr.js")]
    public async Task BrowserModulesRemainAvailableAtTheirOriginalUrls(string path)
    {
        using var guest = host.CreateClient();

        using var response = await guest.GetAsync(path);

        response.EnsureSuccessStatusCode();

        Assert.Equal("text/javascript", response.Content.Headers.ContentType?.MediaType);

        var module = await response.Content.ReadAsStringAsync();

        Assert.NotEmpty(module);

        Assert.Equal(module, await guest.GetStringAsync("/" + Path.GetFileName(path)));
    }

    [Fact]
    public async Task GoogleAppPagesArePublicAndLinkToThePolicies()
    {
        using var guest = host.CreateClient();

        foreach (var path in new[] { "/about", "/privacy", "/terms" })
        {
            using var response = await guest.GetAsync(path);

            Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);

            Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);

            var page = await response.Content.ReadAsStringAsync();

            Assert.Contains("href=\"/privacy\"", page);

            Assert.Contains("href=\"/terms\"", page);

            Assert.Contains("mailto:contact@phamhung.vn", page);
        }
    }

    [Fact]
    public async Task BrandAssetsArePublicOnSignInHostAndSharedPages()
    {
        using var guest = host.CreateClient();

        using var owner = await SignedInClient("fixture-a");

        var draft = await Create(owner, NewEvent("LOGO"));

        draft = await Change(owner, draft, new { revision = draft.Revision, kind = "addMember", name = "Lan" });

        draft = await AddExpense(owner, draft, "Bữa trưa", 120000, draft.Bill.Members.Select(member => member.Id).ToArray());

        await ReceivingTests.VerifyTestRecipient(owner, guest);

        using var published = await owner.PostAsJsonAsync($"{Events}/{draft.Id}/sharing", new SharingChange("draft", "on"));

        published.EnsureSuccessStatusCode();

        var login = await guest.GetStringAsync("/sign-in");

        var editor = await owner.GetStringAsync("/");

        var shared = await guest.GetStringAsync("/s/LOGO");

        foreach (var page in new[] { login, editor, shared })
        {
            Assert.Contains("href=\"/about\"", page);

            Assert.Contains("href=\"/privacy\"", page);

            Assert.Contains("href=\"/terms\"", page);
        }

        foreach (var (path, type) in new[]
        {
            ("/brand.svg", "image/svg+xml"),
            ("/favicon.svg", "image/svg+xml"),
            ("/favicon.ico", "image/x-icon"),
            ("/apple-touch-icon.png", "image/png")
        })
        {
            Assert.Contains(path, login);

            Assert.Contains(path, editor);

            Assert.Contains(path, shared);

            using var response = await guest.GetAsync(path);

            response.EnsureSuccessStatusCode();

            Assert.Equal(type, response.Content.Headers.ContentType?.MediaType);

            Assert.NotEmpty(await response.Content.ReadAsByteArrayAsync());
        }
    }
}
