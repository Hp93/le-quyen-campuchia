namespace Campuchia;

internal static class SharingEndpoints
{
    internal static void Map(WebApplication app)
    {
        app.MapGet("/s/{code}", (string code, Events store) => store.SharedId(code).HasValue
            ? Results.File(Path.Combine(app.Environment.WebRootPath, "guest", "shared.html"), "text/html; charset=utf-8")
            : Results.Content("""
                <!doctype html>
                <html lang="vi"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
                <title>KhÃ´ng tÃ¬m tháº¥y sá»± kiá»‡n Â· Campuchia</title><link rel="stylesheet" href="/editor.css">
                <main><section class="panel share-panel"><h1>KhÃ´ng tÃ¬m tháº¥y sá»± kiá»‡n</h1>
                <p>Kiá»ƒm tra liÃªn káº¿t hoáº·c liÃªn há»‡ chá»§ nhÃ³m.</p></section></main></html>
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
    }
}
