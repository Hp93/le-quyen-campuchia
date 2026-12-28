using System.Text.Json;
using System.Text.Json.Serialization;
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
    private const int BodyLimit = 256 * 1024;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };


    public static WebApplication Build(WebApplicationBuilder builder)
    {
        builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = BodyLimit);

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

        builder.Services.AddSingleton(new ReconciliationLimit(builder.Configuration));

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

        app.MapGet("/sign-in", (HostAccess access) => access.LoginPage());

        app.MapPost("/auth/google", (HttpContext context, HostAccess access) => access.SignIn(context));

        foreach (var asset in new[] { "editor.css", "editor.js", "breakdown.js", "friend-view.js", "shared.js", "icons.js", "payments.js", "receiving.js", "payment-qr.js" })
            app.MapGet("/" + asset, () => Results.File(Path.Combine(app.Environment.WebRootPath, asset),
                asset.EndsWith(".css") ? "text/css" : "text/javascript"));

        foreach (var asset in new[] { "brand.svg", "event-art.svg" })
            app.MapGet("/" + asset, () => Results.File(Path.Combine(app.Environment.WebRootPath, asset), "image/svg+xml"));

        app.MapGet("/s/{code}", (string code, Events store) => store.SharedId(code).HasValue
            ? Results.File(Path.Combine(app.Environment.WebRootPath, "shared.html"), "text/html; charset=utf-8")
            : Results.Content("""
                <!doctype html>
                <html lang="vi"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
                <title>Không tìm thấy sự kiện · Campuchia</title><link rel="stylesheet" href="/editor.css">
                <main><section class="panel share-panel"><h1>Không tìm thấy sự kiện</h1>
                <p>Kiểm tra liên kết hoặc liên hệ chủ nhóm.</p></section></main></html>
                """, "text/html; charset=utf-8", statusCode: 404));

        var shared = app.MapGroup("/api/shared/{code}");

        shared.MapGet("", (string code, Events store) =>
            store.Shared(code) is FriendView view ? Results.Ok(view) : Results.NotFound());

        shared.MapGet("/updates", (HttpContext context, string code, Events store, ShareUpdates updates) =>
            updates.Stream(context, store, code));

        var qr = shared.MapGroup("/members/{memberCode}/qr");

        qr.MapPost("/open", (HttpContext context, string code, string memberCode, Events store) =>
            store.PaymentQr(context, code, memberCode, "open"));

        qr.MapGet("/status", (HttpContext context, string code, string memberCode, Events store) =>
            store.PaymentQr(context, code, memberCode, "status"));

        qr.MapGet("/image", (HttpContext context, string code, string memberCode, Events store) =>
            store.PaymentQr(context, code, memberCode, "image"));

        qr.MapPost("/download", (HttpContext context, string code, string memberCode, Events store) =>
            store.PaymentQr(context, code, memberCode, "download"));

        var host = app.MapGroup("").RequireAuthorization();

        host.AddEndpointFilter(async (invocation, next) =>
        {
            var context = invocation.HttpContext;

            if (HttpMethods.IsPost(context.Request.Method))
                await context.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(context);

            return await next(invocation);
        });

        var shell = Path.Combine(app.Environment.WebRootPath, "index.html");

        host.MapGet("/", () => Results.File(shell, "text/html"));

        host.MapGet("/index.html", () => Results.Redirect("/"));

        host.MapGet("/events/{id:long}", (long id, HttpContext context, Events events) =>
            events.Get(HostAccess.Account(context), id) is null ? Results.NotFound() : Results.File(shell, "text/html"));

        host.MapGet("/api/host/session", (HttpContext context, IAntiforgery csrf) =>
            new { token = csrf.GetAndStoreTokens(context).RequestToken });

        host.MapPost("/api/host/sign-out", (HttpContext context, HostAccess access) => access.SignOut(context));

        var receiving = host.MapGroup("/api/host/receiving");

        receiving.MapGet("", (HttpContext context, Receiving store) => store.Get(HostAccess.Account(context)));

        receiving.MapPost("/recipient", async (HttpContext context, Receiving store) =>
        {
            var edit = await Body<RecipientEdit>(context);

            return store.Save(HostAccess.Account(context), new(edit.Revision, edit.Environment), edit, null);
        });

        receiving.MapPost("/sepay", async (HttpContext context, Receiving store) =>
        {
            var edit = await Body<CredentialEdit>(context);

            return store.Save(HostAccess.Account(context), new(edit.Revision, edit.Environment), null, edit);
        });

        receiving.MapPost("/reveal", async (HttpContext context, Receiving store) =>
            store.Reveal(HostAccess.Account(context), await Body<ReceivingRequest>(context)));

        receiving.MapPost("/sample", async (HttpContext context, Receiving store) =>
            store.Sample(HostAccess.Account(context), await Body<ReceivingRequest>(context)));

        receiving.MapPost("/checks/recipient", async (HttpContext context, Receiving store) =>
            await store.Run(HostAccess.Account(context), await Body<ReceivingRequest>(context), false, context.RequestAborted));

        receiving.MapPost("/checks/recipient/confirm", async (HttpContext context, Receiving store) =>
            store.Confirm(HostAccess.Account(context), await Body<RecipientConfirmation>(context)));

        receiving.MapPost("/checks/sepay", async (HttpContext context, Receiving store) =>
            await store.Run(HostAccess.Account(context), await Body<ReceivingRequest>(context), true, context.RequestAborted));

        app.MapPost("/api/webhooks/sepay/{environment}", ReceivingWebhook.Receive);

        var events = host.MapGroup("/api/host/events");

        events.MapGet("/", (HttpContext context, Events store) => store.List(HostAccess.Account(context)));

        events.MapGet("/new-defaults", (HttpContext context, Events store) => store.Defaults(HostAccess.Account(context)));

        events.MapGet("/{id:long}", (long id, HttpContext context, Events store) =>
            store.Get(HostAccess.Account(context), id) is Draft draft ? Results.Ok(draft) : Results.NotFound());

        events.MapGet("/{id:long}/preview", (long id, HttpContext context, Events store) =>
            store.Preview(HostAccess.Account(context), id) is FriendView view ? Results.Ok(view) : Results.NotFound());

        events.MapPost("/", async (HttpContext context, Events store) =>
            store.Create(HostAccess.Account(context), await Body<CreateDraft>(context)));

        events.MapPost("/{id:long}/changes", async (long id, HttpContext context, Events store) =>
            store.Change(HostAccess.Account(context), id, await Body<DraftChange>(context),
                context.Request.Headers["X-Correction-Preview"].FirstOrDefault()));

        events.MapPost("/{id:long}/changes/preview", async (long id, HttpContext context, Events store) =>
            store.PreviewCorrection(HostAccess.Account(context), id, await Body<DraftChange>(context)));

        events.MapPost("/{id:long}/complete", async (long id, HttpContext context, Events store) =>
            store.SetCompletion(HostAccess.Account(context), id, await Body<EventLifecycleChange>(context), true));

        events.MapPost("/{id:long}/reopen", async (long id, HttpContext context, Events store) =>
            store.SetCompletion(HostAccess.Account(context), id, await Body<EventLifecycleChange>(context), false));

        events.MapPost("/{id:long}/sharing", async (long id, HttpContext context, Events store) =>
            store.Share(HostAccess.Account(context), id, await Body<SharingChange>(context)));

        events.MapGet("/{id:long}/payments", (long id, HttpContext context, Events store) =>
            store.PaymentHistory(HostAccess.Account(context), id));

        events.MapPost("/{id:long}/payments", async (long id, HttpContext context, Events store) =>
            store.ConfirmPayment(HostAccess.Account(context), id, await Body<ConfirmPayment>(context)));

        events.MapPost("/{id:long}/payments/refunds", async (long id, HttpContext context, Events store) =>
            store.RecordRefund(HostAccess.Account(context), id, await Body<ConfirmPayment>(context)));

        events.MapPost("/{id:long}/payments/reverse", async (long id, HttpContext context, Events store) =>
            store.ReversePayment(HostAccess.Account(context), id, await Body<ReversePayment>(context)));

        // The original pure calculation API accepts only the caller's input and cannot access drafts.
        app.MapPost("/api/bills/calculate", async (HttpRequest request) =>
            Calculator.Calculate(await Body<Bill>(request.HttpContext)));

        return app;
    }


    private static async Task<T> Body<T>(HttpContext context) where T : class
    {
        if (context.Request.ContentLength > BodyLimit)
            throw new BadHttpRequestException("body_limit", 413);

        if (!context.Request.HasJsonContentType())
            throw new BadHttpRequestException("invalid_content_type", 415);

        return await JsonSerializer.DeserializeAsync<T>(context.Request.Body, Json, context.RequestAborted)
            ?? throw new BillError("$", "required");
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
