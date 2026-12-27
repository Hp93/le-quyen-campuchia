using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Campuchia;

public sealed partial class SePay(HttpClient http, ILogger<SePay> logger)
{
    public async Task<LinkedAccount> Find(string environment, string token, string number, CancellationToken cancellation)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);

        deadline.CancelAfter(TimeSpan.FromSeconds(10));

        var started = Stopwatch.GetTimestamp();

        try
        {
            var result = await Read(environment, token, number, deadline.Token);

            if (result.Reason is not null)
                logger.LogWarning("SePay account lookup failed in {Environment}. Reason {Reason}. ElapsedMs {ElapsedMs}. TraceId {TraceId}",
                    environment, result.Reason, Stopwatch.GetElapsedTime(started).TotalMilliseconds, Activity.Current?.TraceId.ToString());

            return result;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException or IOException)
        {
            var reason = error switch
            {
                OperationCanceledException when cancellation.IsCancellationRequested => "request_cancelled",
                OperationCanceledException => "timeout",
                HttpRequestException or IOException => "transport_error",
                _ => "invalid_response_shape"
            };

            logger.LogWarning("SePay account lookup failed in {Environment}. Reason {Reason}. ExceptionType {ExceptionType}. ElapsedMs {ElapsedMs}. TraceId {TraceId}",
                environment, reason, error.GetType().Name, Stopwatch.GetElapsedTime(started).TotalMilliseconds, Activity.Current?.TraceId.ToString());

            return new("provider_unavailable");
        }
    }


    private async Task<LinkedAccount> Read(string environment, string token, string number, CancellationToken cancellation)
    {
        var host = environment == "test" ? "userapi-sandbox.sepay.vn" : "userapi.sepay.vn";

        LinkedAccount? match = null;

        for (var page = 1; page <= 100; page++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://{host}/v2/bank-accounts?per_page=100&page={page}");

            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation);

            if (response.StatusCode != HttpStatusCode.OK)
                logger.LogWarning("SePay bank account list returned HTTP {StatusCode} in {Environment} on page {Page}. TraceId {TraceId}",
                    (int)response.StatusCode, environment, page, Activity.Current?.TraceId.ToString());

            if (response.StatusCode == HttpStatusCode.Unauthorized)
                return new("invalid_token");

            if (response.StatusCode == HttpStatusCode.Forbidden)
                return new("api_forbidden");

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var retry = response.Headers.RetryAfter;

                return new("rate_limited", RetryAfter: retry?.Date ?? DateTimeOffset.UtcNow + (retry?.Delta ?? TimeSpan.FromSeconds(30)));
            }

            if (response.StatusCode != HttpStatusCode.OK)
                return new("provider_unavailable");

            await using var stream = await response.Content.ReadAsStreamAsync(cancellation);

            using var body = JsonDocument.Parse(await ReceivingWebhook.ReadBounded(stream, 1024 * 1024, cancellation),
                new JsonDocumentOptions { AllowDuplicateProperties = false });

            var root = body.RootElement;

            if (root.GetProperty("status").GetString() != "success")
                return new("provider_unavailable");

            foreach (var item in root.GetProperty("data").EnumerateArray())
            {
                if (!string.Equals(item.GetProperty("bank_short_name").GetString(), "TPBank", StringComparison.OrdinalIgnoreCase) ||
                    item.GetProperty("account_number").GetString() != number)
                    continue;

                if (match is not null)
                    return new("unusable_link");

                var reason = !IsActive(item.GetProperty("active")) ? "account_inactive"
                    : !IsPersonalAccount(item.GetProperty("account_type").GetString()) ? "account_type"
                    : !UsesBankApi(item.GetProperty("connection_type").GetString()) ? "account_connection"
                    : item.TryGetProperty("va_only", out var vaOnly) && vaOnly.ValueKind == JsonValueKind.True ? "account_va_only"
                    : null;

                match = reason is null && item.TryGetProperty("account_holder_name", out var name)
                    ? item.TryGetProperty("id", out var id) && Guid.TryParse(id.GetString(), out var uuid)
                        ? new(null, name.GetString(), BankAccountUuid: uuid.ToString("D")) : new("unusable_link")
                    : new(reason);
            }

            var pagination = root.GetProperty("meta").GetProperty("pagination");

            var last = pagination.GetProperty("last_page").GetInt32();

            var more = pagination.GetProperty("has_more").GetBoolean();

            if (pagination.GetProperty("current_page").GetInt32() != page || last < page || more != (page < last))
                return new("provider_unavailable");

            if (!more)
                return match ?? new("account_missing");
        }

        return new("provider_unavailable");
    }

    private static bool IsActive(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number => value.GetInt32() == 1,
        JsonValueKind.String when value.ValueEquals("1") => true,
        JsonValueKind.String when value.ValueEquals("0") => false,
        _ => throw new JsonException("Invalid SePay account status.")
    };

    private static bool IsPersonalAccount(string? type) => type is "personal" or "individual";

    private static bool UsesBankApi(string? type) => type is "api" or "api+sms";
}

public sealed record LinkedAccount(string? Reason, string? Holder = null, DateTimeOffset? RetryAfter = null, string? BankAccountUuid = null);
