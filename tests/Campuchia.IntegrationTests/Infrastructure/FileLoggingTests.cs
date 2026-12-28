using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Campuchia.IntegrationTests;

public sealed class FileLoggingTests
{
    [Theory]
    [InlineData(null, false, true)]
    [InlineData(LogLevel.Information, true, true)]
    [InlineData(LogLevel.Error, false, false)]
    public async Task WritesJsonLinesAtTheConfiguredLevel(LogLevel? minimum, bool expectInformation, bool expectWarning)
    {
        await using var host = new TestHost { FileLogMinimumLevel = minimum };

        await host.InitializeAsync();

        using var owner = await ReceivingTests.Owner(host);

        using var guest = host.CreateClient();

        var revision = await ReceivingTests.Configure(owner, "0012345678", "NGUYỄN VĂN AN", "fixture-bearer", "fixture-hmac");

        await ReceivingTests.Post(owner, "/checks/recipient", ReceivingTests.Input(revision));

        using var rejected = await guest.PostAsJsonAsync(ReceivingTests.Webhook, new { content = "private-memo-marker" });

        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);

        var files = Directory.Exists(host.LogDirectory)
            ? Directory.GetFiles(host.LogDirectory, "campuchia-*.jsonl") : [];

        var lines = files.SelectMany(File.ReadLines).ToArray();

        var entries = lines.Select(line => JsonSerializer.Deserialize<JsonElement>(line))
            .Where(entry => entry.GetProperty("category").GetString() == "Campuchia.Receiving").ToArray();

        Assert.Equal(expectInformation, entries.Any(entry => entry.GetProperty("level").GetString() == "Information"));

        Assert.Equal(expectWarning, entries.Any(entry => entry.GetProperty("level").GetString() == "Warning" &&
            entry.GetProperty("message").GetString()!.Contains("signing_headers_missing_or_duplicate")));

        Assert.All(entries, entry => Assert.Equal(TimeSpan.Zero, entry.GetProperty("timestamp").GetDateTimeOffset().Offset));

        Assert.DoesNotContain(lines, line => line.Contains("fixture-hmac") || line.Contains("fixture-bearer") ||
            line.Contains("0012345678") || line.Contains("private-memo-marker"));
    }
}
