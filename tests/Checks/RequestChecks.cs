using System.Text;
using System.Text.Json.Nodes;

internal static class RequestChecks
{
    private const string Sample = """
        {"hostId":"h","members":[{"id":"h","name":"Hùng"},{"id":"l","name":"Lan"},{"id":"m","name":"Minh"},{"id":"a","name":"An"}],
        "expenses":[{"id":"e1","label":"Ăn tối","amountVnd":100000,"participantIds":["l","m","a"]}]}
        """;

    public static async Task Run(HttpClient client)
    {
        async Task<string> Send(string body, int status)
        {
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await client.PostAsync("/api/bills/calculate", content);
            if ((int)response.StatusCode != status || response.Headers.CacheControl?.NoStore != true)
                throw new Exception($"Expected {status}, received {response.StatusCode}");
            return await response.Content.ReadAsStringAsync();
        }
        async Task Invalid(Action<JsonNode> change, string path, string code)
        {
            var bill = JsonNode.Parse(Sample)!;
            change(bill);
            var result = JsonNode.Parse(await Send(bill.ToJsonString(), 400))!;
            var error = result["errors"]![0]!;
            if ((string?)error["path"] != path || (string?)error["code"] != code || result["totalVnd"] != null)
                throw new Exception($"Unexpected response for {path}: {result}");
        }
        if (await Send(Sample, 200) != await Send(Sample, 200)) throw new Exception("Retry differs");
        await Send("{", 400);
        await Send(Sample + new string(' ', 256 * 1024), 413);
        using var chunked = new HttpRequestMessage(HttpMethod.Post, "/api/bills/calculate")
        {
            Content = new StringContent(Sample + new string(' ', 256 * 1024), Encoding.UTF8, "application/json")
        };
        chunked.Headers.TransferEncodingChunked = true;
        using var oversized = await client.SendAsync(chunked);
        if ((int)oversized.StatusCode != 413) throw new Exception("Expected a size limit on streamed requests");
        await Invalid(b => b["hostId"] = "?", "hostId", "unknown_host");
        await Invalid(b => b["secondHostId"] = "l", "secondHostId", "invalid_json");
        await Invalid(b => b["members"]![0]!["id"] = " ", "members[0].id", "required");
        await Invalid(b => b["members"]![1]!["id"] = "h", "members[1].id", "duplicate_id");
        await Invalid(b => b["members"]![2]!["name"] = " lan ", "members[2].name", "duplicate_name");
        await Invalid(b => b["members"]![2]!["name"] = "Hùng".Normalize(NormalizationForm.FormD), "members[2].name", "duplicate_name");
        await Invalid(b => b["members"]![0]!["name"] = " ", "members[0].name", "name_required");
        await Invalid(b => b["members"]![0]!["name"] = new string('a', 49), "members[0].name", "name_length");
        await Invalid(b => b["expenses"]!.AsArray().Add(b["expenses"]![0]!.DeepClone()), "expenses[1].id", "duplicate_id");
        await Invalid(b => b["expenses"]![0]!["participantIds"] = new JsonArray(), "expenses[0].participantIds", "selection_required");
        await Invalid(b => b["expenses"]![0]!["participantIds"]![1] = "l", "expenses[0].participantIds", "duplicate_participant");
        await Invalid(b => b["expenses"]![0]!["participantIds"]![1] = "?", "expenses[0].participantIds", "unknown_participant");
        await Invalid(b => b["expenses"]![0]!["label"] = " ", "expenses[0].label", "label_required");
        await Invalid(b => b["expenses"]![0]!["label"] = new string('a', 61), "expenses[0].label", "label_length");
        foreach (var value in new[] { "0", "-1", "1.5", "1e3", "1000000000000", "\"120000\"" })
            await Invalid(b => b["expenses"]![0]!["amountVnd"] = JsonNode.Parse(value), "expenses[0].amountVnd", "invalid_amount");
    }
}
