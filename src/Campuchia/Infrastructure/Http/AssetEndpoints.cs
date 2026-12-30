namespace Campuchia;

internal static class AssetEndpoints
{
    internal static void Map(WebApplication app)
    {
        var root = app.Environment.WebRootPath;

        MapScripts(app, "host", "editor.js", "payments.js", "receiving.js");

        MapScripts(app, "guest", "shared.js");

        MapScripts(app, "common", "breakdown.js", "friend-view.js", "icons.js", "payment-qr.js");

        app.MapGet("/editor.css", () => Results.File(Path.Combine(root, "common", "editor.css"), "text/css"));

        foreach (var page in new[] { "about", "privacy", "terms" })
            app.MapGet("/" + page, () => Results.File(Path.Combine(root, "pages", page + ".html"), "text/html; charset=utf-8"));

        foreach (var asset in new[] { "brand.svg", "favicon.svg", "event-art.svg" })
            app.MapGet("/" + asset, () => Results.File(Path.Combine(root, "images", asset), "image/svg+xml"));

        app.MapGet("/favicon.ico", () => Results.File(Path.Combine(root, "images", "favicon.ico"), "image/x-icon"));

        app.MapGet("/apple-touch-icon.png", () => Results.File(Path.Combine(root, "images", "apple-touch-icon.png"), "image/png"));
    }


    private static void MapScripts(WebApplication app, string folder, params string[] scripts)
    {
        foreach (var script in scripts)
        {
            var path = Path.Combine(app.Environment.WebRootPath, folder, script);

            app.MapGet($"/{folder}/{script}", () => Results.File(path, "text/javascript"));

            // Older pages can still request modules by their original root URLs.
            app.MapGet("/" + script, () => Results.File(path, "text/javascript"));
        }
    }
}
