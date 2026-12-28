namespace Campuchia;

internal static class EventEndpoints
{
    internal static void Map(RouteGroupBuilder host)
    {
        var events = host.MapGroup("/api/host/events");

        events.MapGet("/", (HttpContext context, Events store) => store.List(HostAccess.Account(context)));

        events.MapGet("/new-defaults", (HttpContext context, Events store) => store.Defaults(HostAccess.Account(context)));

        events.MapGet("/{id:long}", (long id, HttpContext context, Events store) =>
            store.Get(HostAccess.Account(context), id) is Draft draft ? Results.Ok(draft) : Results.NotFound());

        events.MapGet("/{id:long}/preview", (long id, HttpContext context, Events store) =>
            store.Preview(HostAccess.Account(context), id) is FriendView view ? Results.Ok(view) : Results.NotFound());

        events.MapPost("/", async (HttpContext context, Events store) =>
            store.Create(HostAccess.Account(context), await RequestBody.Read<CreateDraft>(context)));

        events.MapPost("/{id:long}/changes", async (long id, HttpContext context, Events store) =>
            store.Change(HostAccess.Account(context), id, await RequestBody.Read<DraftChange>(context),
                context.Request.Headers["X-Correction-Preview"].FirstOrDefault()));

        events.MapPost("/{id:long}/changes/preview", async (long id, HttpContext context, Events store) =>
            store.PreviewCorrection(HostAccess.Account(context), id, await RequestBody.Read<DraftChange>(context)));

        events.MapPost("/{id:long}/complete", async (long id, HttpContext context, Events store) =>
            store.SetCompletion(HostAccess.Account(context), id, await RequestBody.Read<EventLifecycleChange>(context), true));

        events.MapPost("/{id:long}/reopen", async (long id, HttpContext context, Events store) =>
            store.SetCompletion(HostAccess.Account(context), id, await RequestBody.Read<EventLifecycleChange>(context), false));

        events.MapPost("/{id:long}/sharing", async (long id, HttpContext context, Events store) =>
            store.Share(HostAccess.Account(context), id, await RequestBody.Read<SharingChange>(context)));

        events.MapGet("/{id:long}/payments", (long id, HttpContext context, Events store) =>
            store.PaymentHistory(HostAccess.Account(context), id));

        events.MapPost("/{id:long}/payments", async (long id, HttpContext context, Events store) =>
            store.ConfirmPayment(HostAccess.Account(context), id, await RequestBody.Read<ConfirmPayment>(context)));

        events.MapPost("/{id:long}/payments/refunds", async (long id, HttpContext context, Events store) =>
            store.RecordRefund(HostAccess.Account(context), id, await RequestBody.Read<ConfirmPayment>(context)));

        events.MapPost("/{id:long}/payments/reverse", async (long id, HttpContext context, Events store) =>
            store.ReversePayment(HostAccess.Account(context), id, await RequestBody.Read<ReversePayment>(context)));
    }
}
