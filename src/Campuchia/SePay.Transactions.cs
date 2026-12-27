using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Campuchia;

public sealed partial class SePay
{
    internal async Task<TransactionPage> ReadTransactions(string environment, string token, string account, DateTimeOffset from,
        DateTimeOffset to, int page, CancellationToken cancellation)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);

        deadline.CancelAfter(TimeSpan.FromSeconds(10));

        var start = QueryTime(from);

        var end = QueryTime(to);

        var host = environment == "test" ? "userapi-sandbox.sepay.vn" : "userapi.sepay.vn";

        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://{host}/v2/transactions?bank_account_id={account}&transfer_type=in" +
            $"&transaction_date_from={start}&transaction_date_to={end}&transaction_date_sort=asc&per_page=100&page={page}");

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);

        if (response.StatusCode != HttpStatusCode.OK)
            return new([], false, response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "api_access_denied",
                HttpStatusCode.TooManyRequests => "rate_limited",
                _ => "provider_unavailable"
            }, response.Headers.RetryAfter?.Date ??
                (response.Headers.RetryAfter?.Delta is { } delay ? DateTimeOffset.UtcNow + delay : null));

        await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);

        using var json = JsonDocument.Parse(await ReceivingWebhook.ReadBounded(stream, 1024 * 1024, deadline.Token),
            new JsonDocumentOptions { AllowDuplicateProperties = false });

        var root = json.RootElement;

        var pages = root.GetProperty("meta").GetProperty("pagination");

        var last = pages.GetProperty("last_page").GetInt32();

        var more = pages.GetProperty("has_more").GetBoolean();

        var data = root.GetProperty("data");

        if (root.GetProperty("status").GetString() != "success" || pages.GetProperty("current_page").GetInt32() != page ||
            data.GetArrayLength() > 100 || last < page || more != (page < last) || more && data.GetArrayLength() == 0)
            throw new JsonException();

        var rows = new List<ApiObservation>();

        foreach (var item in data.EnumerateArray())
        {
            var id = Guid.Parse(item.GetProperty("id").GetString()!).ToString("D");

            var uuid = Guid.Parse(item.GetProperty("bank_account_id").GetString()!).ToString("D");

            rows.Add(new(uuid, new(null, id, Field(item, "bank_brand_name"), Field(item, "account_number"),
                Field(item, "transfer_type"), item.GetProperty("amount_in").GetInt64(), Field(item, "code"),
                Field(item, "transaction_content"), Field(item, "reference_number"), Field(item, "transaction_date"),
                !string.IsNullOrWhiteSpace(Field(item, "va_id")))));
        }

        return new(rows, more);
    }


    private static string QueryTime(DateTimeOffset time) => Uri.EscapeDataString(
        time.ToOffset(TimeSpan.FromHours(7)).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));

    private static string? Field(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) ? value.GetString() : null;
}

internal sealed record ApiObservation(string AccountUuid, BankObservation Payment);

internal sealed record TransactionPage(List<ApiObservation> Rows, bool More, string? Error = null,
    DateTimeOffset? RetryAt = null);
