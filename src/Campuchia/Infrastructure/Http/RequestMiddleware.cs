using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Data.Sqlite;

namespace Campuchia;

internal static class RequestMiddleware
{
    internal static async Task Handle(HttpContext context, RequestDelegate next)
    {
        context.Response.Headers.CacheControl = "no-cache, no-store";

        context.Response.Headers.Pragma = "no-cache";

        if (context.Request.Path.StartsWithSegments("/s") || context.Request.Path.StartsWithSegments("/api/shared"))
        {
            context.Response.Headers.CacheControl = "private, no-store";

            context.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";

            context.Response.Headers["Referrer-Policy"] = "no-referrer";
        }

        try
        {
            await next(context);
        }
        catch (BillError error)
        {
            var path = context.Request.Path.StartsWithSegments("/api/host") && error.Code == "invalid_amount"
                ? "amount" : error.Path;

            await Error(context, path, error.Code);
        }
        catch (JsonException error)
        {
            var path = error.Path?.StartsWith("$.") == true ? error.Path[2..] : error.Path ?? "$";

            if (context.Request.Path.StartsWithSegments("/api/host/receiving") &&
                path is not ("revision" or "environment" or "beneficiary" or "accountNumber" or "apiToken" or "webhookSecret" or "attemptId"))
                path = "$";

            await Error(context, path, path is "amount" or "expectedDueVnd" || path.EndsWith("amountVnd")
                ? "invalid_amount" : "invalid_json");
        }
        catch (BadHttpRequestException error)
        {
            await Error(context, "$", error.StatusCode == 413 ? "body_limit" : "invalid_content_type", error.StatusCode);
        }
        catch (AntiforgeryValidationException)
        {
            await Error(context, "$", "invalid_csrf", 403);
        }
        catch (SqliteException error) when (error.SqliteExtendedErrorCode == 275 &&
            HttpMethods.IsPost(context.Request.Method) &&
            context.Request.Path.Value?.EndsWith("/payments/refunds", StringComparison.OrdinalIgnoreCase) == true)
        {
            var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Campuchia.Refunds");

            logger.LogError("SQLite rejected a refund with a CHECK constraint violation. Verify the database schema.");

            await Error(context, "$", "refund_storage_rejected", 500);
        }
        catch (SqliteException error)
        {
            if (string.Equals(context.Request.Path.Value, "/auth/google", StringComparison.OrdinalIgnoreCase))
            {
                var logger = context.RequestServices.GetRequiredService<ILogger<HostAccess>>();

                logger.LogWarning("Google sign-in could not access SQLite. SQLite error {ErrorCode}, extended error {ExtendedErrorCode}.",
                    error.SqliteErrorCode, error.SqliteExtendedErrorCode);
            }

            await Error(context, "$", "unavailable", 503);
        }
        catch (System.Security.Cryptography.CryptographicException) when (
            context.Request.Path.StartsWithSegments("/api/host/receiving") ||
            context.Request.Path.StartsWithSegments("/api/webhooks/sepay"))
        {
            await Error(context, "$", "key_unavailable", 503);
        }
    }


    private static Task Error(HttpContext context, string path, string code, int status = 400) =>
        Results.Json(new { errors = new[] { new { path, code } } }, statusCode: status).ExecuteAsync(context);
}
