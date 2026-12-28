using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Campuchia;

public static class ReceivingWebhook
{
    public static async Task<IResult> Receive(string environment, HttpContext context, Receiving receiving)
    {
        if (environment is not ("test" or "live") || context.Request.Path.Value != $"/api/webhooks/sepay/{environment}")
            return Results.NotFound();

        if (!context.Request.IsHttps)
            return Results.BadRequest();

        if (!context.Request.HasJsonContentType())
            return Results.StatusCode(415);

        const int limit = 64 * 1024;

        if (context.Request.ContentLength > limit)
            return Results.StatusCode(413);

        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);

            deadline.CancelAfter(TimeSpan.FromSeconds(10));

            var body = await ReadBounded(context.Request.Body, limit, deadline.Token);

            return receiving.Accept(environment, context.Request.Headers, body);
        }
        catch (OperationCanceledException)
        {
            return Results.StatusCode(408);
        }
        catch (BodyLimitException)
        {
            return Results.StatusCode(413);
        }
        catch (Exception error) when (error is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
        {
            return Results.StatusCode(503);
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }
    }

    internal static string? AuthenticationFailure(IHeaderDictionary headers, byte[] body, string secret, long now)
    {
        var stamps = headers["X-SePay-Timestamp"];

        var signatures = headers["X-SePay-Signature"];

        if (stamps.Count != 1 || signatures.Count != 1)
            return "signing_headers_missing_or_duplicate";

        if (!long.TryParse(stamps[0], NumberStyles.None, CultureInfo.InvariantCulture, out var timestamp))
            return "timestamp_invalid";

        if (timestamp < now - 300 || timestamp > now + 300)
            return "timestamp_outside_window";

        if (signatures[0] is not { Length: 71 } signature || !signature.StartsWith("sha256=", StringComparison.Ordinal))
            return "signature_invalid";

        var digest = new byte[32];

        if (Convert.FromHexString(signature.AsSpan(7), digest, out _, out _) != System.Buffers.OperationStatus.Done)
            return "signature_invalid";

        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(secret));

        hmac.AppendData(Encoding.ASCII.GetBytes(stamps[0] + "."));

        hmac.AppendData(body);

        return CryptographicOperations.FixedTimeEquals(digest, hmac.GetHashAndReset()) ? null : "signature_mismatch";
    }

    public static Notification Parse(byte[] body)
    {
        using var document = JsonDocument.Parse(body, new JsonDocumentOptions { AllowDuplicateProperties = false });

        var json = document.RootElement;

        if (json.ValueKind != JsonValueKind.Object)
            throw new JsonException();

        return new(Number("id"), String("gateway"), String("accountNumber"), String("transferType"),
            Number("transferAmount"), String("code"), String("content"), String("referenceCode"), String("transactionDate"), String("subAccount"));

        string? String(string name) => json.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String
            ? field.GetString() : !json.TryGetProperty(name, out field) || field.ValueKind == JsonValueKind.Null ? null : throw new JsonException();

        long Number(string name) => json.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.Number &&
            field.TryGetInt64(out var number) ? number : 0;
    }

    public static async Task<byte[]> ReadBounded(Stream stream, int limit, CancellationToken cancellation)
    {
        using var output = new MemoryStream();

        var buffer = new byte[8192];

        while (true)
        {
            var count = await stream.ReadAsync(buffer, cancellation);

            if (count == 0)
                return output.ToArray();

            if (output.Length + count > limit)
                throw new BodyLimitException();

            output.Write(buffer, 0, count);
        }
    }


    private sealed class BodyLimitException : IOException;


    public sealed record Notification(long Id, string? Bank, string? Number, string? Direction, long Amount,
        string? Code, string? Content, string? Reference, string? Date, string? SubAccount);
}
