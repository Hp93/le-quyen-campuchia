using System.Net.Http.Json;

namespace Campuchia.IntegrationTests;

public sealed partial class PrivateEventTests
{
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
