namespace Campuchia;

internal sealed record DeliveryTarget(string Mode, string? Url)
{
    public string? Identity => Url is null ? null : $"{Mode}|{Url}";
}

public sealed class WebhookDelivery(IConfiguration configuration, IWebHostEnvironment hosting)
{
    internal DeliveryTarget Target(string mode)
    {
        var configuredOrigin = configuration["SePay:PublicOrigin"];

        var publicOrigin = Origin(configuredOrigin, loopback: false);

        if (publicOrigin is not null)
            return new("direct", $"{publicOrigin}/api/webhooks/sepay/{mode}");

        if (mode == "test" && hosting.IsDevelopment() && string.IsNullOrWhiteSpace(configuredOrigin) &&
            Origin(configuration["SePay:LoopbackOrigin"] ?? "https://localhost:56241", loopback: true) is { } local)
            return new("cli", $"{local}/api/webhooks/sepay/test");

        return new("unconfigured", null);
    }


    private static string? Origin(string? value, bool loopback) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.IsLoopback == loopback &&
        uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0 && uri.AbsolutePath == "/"
            ? uri.GetLeftPart(UriPartial.Authority) : null;
}
