using System.Text.Json;
using Campuchia;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection.Extensions;

var app = CampuchiaApp.Build(WebApplication.CreateBuilder(args));

app.Run();


public static class CampuchiaApp
{
    public static WebApplication Build(WebApplicationBuilder builder)
    {
        builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = RequestBody.Limit);

        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);

        var dataDirectory = builder.Configuration["DataDirectory"] ?? Path.Combine(builder.Environment.ContentRootPath, "App_Data");

        builder.Logging.AddFilter<JsonFileLoggerProvider>(null, LogLevel.Trace);

        builder.Logging.AddFilter<JsonFileLoggerProvider>("Microsoft.AspNetCore", LogLevel.Warning);

        builder.Services.Configure<JsonFileLogOptions>(builder.Configuration.GetSection("Logging:File"));

        builder.Services.AddSingleton<ILoggerProvider>(services => new JsonFileLoggerProvider(
            Path.Combine(dataDirectory, "logs"),
            services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<JsonFileLogOptions>>(),
            services.GetRequiredService<TimeProvider>()));

        builder.Services.AddSingleton(new Database(dataDirectory));

        builder.Services.TryAddSingleton<GoogleLogin>();

        builder.Services.AddSingleton<HostAccess>();

        builder.Services.TryAddSingleton(new JournalTime(TimeProvider.System));

        builder.Services.AddSingleton<Events>();

        builder.Services.AddSingleton<ShareUpdates>();

        builder.Services.TryAddSingleton<SettlementReader>();

        builder.Services.TryAddSingleton(TimeProvider.System);

        builder.Services.AddSingleton<ReceivingKeys>();

        builder.Services.AddScoped<Receiving>();

        builder.Services.AddSingleton<ReceivingReadiness>();

        builder.Services.AddSingleton<ReconciliationWake>();

        builder.Services.AddSingleton(new ReconciliationOptions(builder.Configuration));

        builder.Services.AddHostedService<Reconciliation>();

        builder.Services.ConfigureHttpClientDefaults(client =>
        {
            if (client.Name == nameof(SePay))
                client.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        });

        builder.Services.AddHttpClient<SePay>()
            .RemoveAllLoggers();

        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(HostAccess.Configure);

        builder.Services.AddAuthorization();

        builder.Services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-CSRF-TOKEN";

            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        });

        var app = builder.Build();

        if (System.Net.IPAddress.TryParse(builder.Configuration["SePay:TrustedProxy"], out var proxy))
        {
            var forwarding = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedProto };

            forwarding.KnownIPNetworks.Clear();

            forwarding.KnownProxies.Clear();

            forwarding.KnownProxies.Add(proxy);

            app.UseForwardedHeaders(forwarding);
        }

        app.Use(HandleRequest);

        app.UseAuthentication();

        app.UseAuthorization();

        app.MapGet("/healthz", () => Results.Ok());

        AssetEndpoints.Map(app);

        SharingEndpoints.Map(app);

        var host = HostEndpoints.Map(app);

        ReceivingEndpoints.Map(app, host);

        EventEndpoints.Map(host);

        BillEndpoints.Map(app);

        return app;
    }


    private static async Task HandleRequest(HttpContext context, RequestDelegate next)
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
