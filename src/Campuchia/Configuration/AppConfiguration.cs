using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Campuchia;

internal static class AppConfiguration
{
    internal static string DataDirectory(IConfiguration configuration, IWebHostEnvironment environment) =>
        configuration["DataDirectory"] ?? Path.Combine(environment.ContentRootPath, "App_Data");

    internal static void AddInfrastructure(this WebApplicationBuilder builder)
    {
        builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = RequestBody.Limit);

        builder.Services.TryAddSingleton(TimeProvider.System);

        var dataDirectory = DataDirectory(builder.Configuration, builder.Environment);

        builder.Services.AddSingleton(new Database(dataDirectory));

        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);

        builder.Logging.AddFilter<JsonFileLoggerProvider>(null, LogLevel.Trace);

        builder.Logging.AddFilter<JsonFileLoggerProvider>("Microsoft.AspNetCore", LogLevel.Warning);

        builder.Services.Configure<JsonFileLogOptions>(builder.Configuration.GetSection("Logging:File"));

        builder.Services.AddSingleton<ILoggerProvider>(services => new JsonFileLoggerProvider(
            Path.Combine(dataDirectory, "logs"),
            services.GetRequiredService<IOptionsMonitor<JsonFileLogOptions>>(),
            services.GetRequiredService<TimeProvider>()));
    }

    internal static void UseTrustedProxy(this WebApplication app)
    {
        if (!IPAddress.TryParse(app.Configuration["SePay:TrustedProxy"], out var proxy))
            return;

        var forwarding = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedProto };

        forwarding.KnownIPNetworks.Clear();

        forwarding.KnownProxies.Clear();

        forwarding.KnownProxies.Add(proxy);

        app.UseForwardedHeaders(forwarding);
    }
}
