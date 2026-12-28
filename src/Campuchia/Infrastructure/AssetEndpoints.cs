namespace Campuchia;

internal static class AssetEndpoints
{
    internal static void Map(WebApplication app)
    {
        foreach (var asset in new[] { "editor.css", "editor.js", "breakdown.js", "friend-view.js", "shared.js", "icons.js", "payments.js", "receiving.js", "payment-qr.js" })
            app.MapGet("/" + asset, () => Results.File(Path.Combine(app.Environment.WebRootPath, asset),
                asset.EndsWith(".css") ? "text/css" : "text/javascript"));

        foreach (var asset in new[] { "brand.svg", "event-art.svg" })
            app.MapGet("/" + asset, () => Results.File(Path.Combine(app.Environment.WebRootPath, asset), "image/svg+xml"));
    }
}
