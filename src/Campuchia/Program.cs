using Campuchia;

var app = CampuchiaApp.Build(WebApplication.CreateBuilder(args));

app.Run();


public static class CampuchiaApp
{
    public static WebApplication Build(WebApplicationBuilder builder)
    {
        builder.AddInfrastructure();

        builder.Services.AddHostAccess();

        builder.Services.AddEvents();

        builder.Services.AddReceiving(builder.Configuration);

        var app = builder.Build();


        app.UseTrustedProxy();

        app.Use(RequestMiddleware.Handle);

        app.UseAuthentication();

        app.UseAuthorization();

        app.MapGet("/healthz", () => Results.Ok());

        AssetEndpoints.Map(app);

        SharingEndpoints.Map(app);

        var host = HostEndpoints.Map(app);

        ReceivingEndpoints.Map(app, host);

        EventEndpoints.Map(host);

        BillEndpoints.Map(app);

        return app;
    }
}
