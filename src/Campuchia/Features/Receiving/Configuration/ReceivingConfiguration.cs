namespace Campuchia;

internal static class ReceivingConfiguration
{
    internal static void AddReceiving(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<WebhookDelivery>();

        services.AddSingleton<ReceivingKeyProtection>();

        services.AddSingleton<ReceivingKeys>();

        services.AddScoped<Receiving>();

        services.AddSingleton<ReceivingReadiness>();

        services.AddSingleton<ReconciliationWake>();

        services.AddSingleton(new ReconciliationOptions(configuration));

        services.AddHostedService<Reconciliation>();

        services.ConfigureHttpClientDefaults(client =>
        {
            if (client.Name == nameof(SePay))
                client.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        });

        services.AddHttpClient<SePay>()
            .RemoveAllLoggers();
    }
}
