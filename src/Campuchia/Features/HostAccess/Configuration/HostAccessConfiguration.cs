using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Campuchia;

internal static class HostAccessConfiguration
{
    internal static void AddHostAccess(this IServiceCollection services)
    {
        services.AddSingleton<GoogleSettings>();

        services.TryAddSingleton<GoogleLogin>();

        services.AddSingleton<HostAccess>();

        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(ConfigureCookie);

        services.AddAuthorization();

        services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-CSRF-TOKEN";

            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        });
    }


    private static void ConfigureCookie(CookieAuthenticationOptions options)
    {
        options.Cookie.Name = "__Host-Campuchia";

        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;

        options.Cookie.HttpOnly = true;

        options.Cookie.SameSite = SameSiteMode.Lax;

        options.SlidingExpiration = false;

        options.Events.OnValidatePrincipal = context =>
        {
            var access = context.HttpContext.RequestServices.GetRequiredService<HostAccess>();

            if (!access.Active(context.Principal!))
                context.RejectPrincipal();

            return Task.CompletedTask;
        };

        options.Events.OnRedirectToLogin = context =>
        {
            if (context.Request.Path.StartsWithSegments("/api"))
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            else
                context.Response.Redirect("/sign-in");

            return Task.CompletedTask;
        };
    }
}
