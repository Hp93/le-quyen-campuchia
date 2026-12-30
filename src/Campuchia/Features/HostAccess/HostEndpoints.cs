using Microsoft.AspNetCore.Antiforgery;

namespace Campuchia;

internal static class HostEndpoints
{
    internal static RouteGroupBuilder Map(WebApplication app)
    {
        app.MapGet("/sign-in", (HostAccess access) => access.LoginPage());

        app.MapPost("/auth/google", (HttpContext context, HostAccess access) => access.SignIn(context));

        var host = app.MapGroup("").RequireAuthorization();

        host.AddEndpointFilter(async (invocation, next) =>
        {
            var context = invocation.HttpContext;

            if (HttpMethods.IsPost(context.Request.Method))
                await context.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(context);

            return await next(invocation);
        });

        var shell = Path.Combine(app.Environment.WebRootPath, "host", "index.html");

        host.MapGet("/", () => Results.File(shell, "text/html"));

        host.MapGet("/index.html", () => Results.Redirect("/"));

        host.MapGet("/events/{id:long}", (long id, HttpContext context, Events events) =>
            events.Get(HostAccess.Account(context), id) is null ? Results.NotFound() : Results.File(shell, "text/html"));

        host.MapGet("/api/host/session", (HttpContext context, IAntiforgery csrf) =>
            new { token = csrf.GetAndStoreTokens(context).RequestToken });

        host.MapPost("/api/host/sign-out", (HttpContext context, HostAccess access) => access.SignOut(context));

        return host;
    }
}
