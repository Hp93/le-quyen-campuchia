using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Campuchia.Tests;

namespace Campuchia.IntegrationTests;

public class CalculationApiTests(TestHost host) : IClassFixture<TestHost>
{
    private const string Endpoint = "/api/bills/calculate";
    private const string Sample = """
        {"hostId":"h","members":[{"id":"h","name":"Hùng"},{"id":"l","name":"Lan"},{"id":"m","name":"Minh"},{"id":"a","name":"An"}],
        "expenses":[{"id":"e1","label":"Ăn tối","amountVnd":100000,"participantIds":["l","m","a"]}]}
        """;


    [Theory]
    [MemberData(nameof(BillCases.Names), MemberType = typeof(BillCases))]
    public async Task ReturnsTheFullCalculatedBreakdown(string name)
    {
        var bill = BillCases.Get(name).Bill;

        using var client = host.CreateClient();

        using var response = await client.PostAsJsonAsync(Endpoint, bill);

        response.EnsureSuccessStatusCode();

        Assert.True(response.Headers.CacheControl?.NoStore);

        var actual = await response.Content.ReadFromJsonAsync<Breakdown>();

        Assert.Equal(JsonSerializer.Serialize(Calculator.Calculate(bill)), JsonSerializer.Serialize(actual));
    }

    [Fact]
    public async Task RepeatingACalculationReturnsIdenticalResults()
    {
        using var client = host.CreateClient();

        var first = await Send(client, Sample, HttpStatusCode.OK);

        Assert.Equal(first, await Send(client, Sample, HttpStatusCode.OK));
    }

    [Fact]
    public async Task RejectsMalformedJson()
    {
        using var client = host.CreateClient();

        await Send(client, "{", HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectsBodiesOver256KiB(bool chunked)
    {
        using var client = host.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = new StringContent(Sample + new string(' ', 256 * 1024), Encoding.UTF8, "application/json")
        };

        request.Headers.TransferEncodingChunked = chunked;

        // Let the server reject a known Content-Length before it closes the connection mid-upload.
        request.Headers.ExpectContinue = !chunked;

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);

        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("1e3")]
    [InlineData("1000000000000")]
    [InlineData("\"120000\"")]
    public async Task RejectsInvalidAmountTokens(string json)
    {
        await Invalid(b => b["expenses"]![0]!["amountVnd"] = JsonNode.Parse(json),
            "expenses[0].amountVnd", "invalid_amount");
    }

    [Fact]
    public async Task RejectsAnUnknownHostAndUnexpectedFields()
    {
        await Invalid(b => b["hostId"] = "?", "hostId", "unknown_host");

        await Invalid(b => b["secondHostId"] = "l", "secondHostId", "invalid_json");
    }

    [Fact]
    public async Task RejectsMissingOrDuplicateIdentifiers()
    {
        await Invalid(b => b["members"]![0]!["id"] = " ", "members[0].id", "required");

        await Invalid(b => b["members"]![1]!["id"] = "h", "members[1].id", "duplicate_id");

        await Invalid(b => b["expenses"]!.AsArray().Add(b["expenses"]![0]!.DeepClone()), "expenses[1].id", "duplicate_id");
    }

    [Fact]
    public async Task RejectsBlankLongAndDuplicateNames()
    {
        await Invalid(b => b["members"]![2]!["name"] = " lan ", "members[2].name", "duplicate_name");

        await Invalid(b => b["members"]![2]!["name"] = "Hùng".Normalize(NormalizationForm.FormD),
            "members[2].name", "duplicate_name");

        await Invalid(b => b["members"]![0]!["name"] = " ", "members[0].name", "name_required");

        await Invalid(b => b["members"]![0]!["name"] = new string('a', 49), "members[0].name", "name_length");
    }

    [Fact]
    public async Task RejectsBlankAndLongLabels()
    {
        await Invalid(b => b["expenses"]![0]!["label"] = " ", "expenses[0].label", "label_required");

        await Invalid(b => b["expenses"]![0]!["label"] = new string('a', 61), "expenses[0].label", "label_length");
    }

    [Fact]
    public async Task RejectsEmptyRepeatedAndUnknownParticipants()
    {
        const string path = "expenses[0].participantIds";

        await Invalid(b => b["expenses"]![0]!["participantIds"] = new JsonArray(), path, "selection_required");

        await Invalid(b => b["expenses"]![0]!["participantIds"]![1] = "l", path, "duplicate_participant");

        await Invalid(b => b["expenses"]![0]!["participantIds"]![1] = "?", path, "unknown_participant");
    }


    private async Task Invalid(Action<JsonNode> change, string path, string code)
    {
        using var client = host.CreateClient();

        var bill = JsonNode.Parse(Sample)!;

        change(bill);

        var result = JsonNode.Parse(await Send(client, bill.ToJsonString(), HttpStatusCode.BadRequest))!;

        var error = Assert.Single(result["errors"]!.AsArray())!;

        Assert.Equal(path, (string?)error["path"]);

        Assert.Equal(code, (string?)error["code"]);

        Assert.Null(result["totalVnd"]);
    }

    private static async Task<string> Send(HttpClient client, string body, HttpStatusCode status)
    {
        using var content = new StringContent(body, Encoding.UTF8, "application/json");

        using var response = await client.PostAsync(Endpoint, content);

        Assert.Equal(status, response.StatusCode);

        Assert.True(response.Headers.CacheControl?.NoStore);

        return await response.Content.ReadAsStringAsync();
    }
}
