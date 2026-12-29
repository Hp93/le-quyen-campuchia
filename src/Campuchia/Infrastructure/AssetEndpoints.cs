namespace Campuchia;

internal static class AssetEndpoints
{
    internal static void Map(WebApplication app)
    {
        foreach (var asset in new[] { "editor.css", "editor.js", "breakdown.js", "friend-view.js", "shared.js", "icons.js", "payments.js", "receiving.js", "payment-qr.js" })
            app.MapGet("/" + asset, () => Results.File(Path.Combine(app.Environment.WebRootPath, asset),
                asset.EndsWith(".css") ? "text/css" : "text/javascript"));

        foreach (var page in new[] { "about", "privacy", "terms" })
            app.MapGet("/" + page, () => Results.File(Path.Combine(app.Environment.WebRootPath, page + ".html"), "text/html; charset=utf-8"));

        foreach (var asset in new[] { "brand.svg", "favicon.svg", "event-art.svg" })
            app.MapGet("/" + asset, () => Results.File(Path.Combine(app.Environment.WebRootPath, asset), "image/svg+xml"));

        app.MapGet("/favicon.ico", () => Results.File(Path.Combine(app.Environment.WebRootPath, "favicon.ico"), "image/x-icon"));

        app.MapGet("/apple-touch-icon.png", () => Results.File(Path.Combine(app.Environment.WebRootPath, "apple-touch-icon.png"), "image/png"));
    }
}
