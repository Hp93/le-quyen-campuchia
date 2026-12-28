namespace Campuchia;

internal static class ReceivingEndpoints
{
    internal static void Map(WebApplication app, RouteGroupBuilder host)
    {
        var receiving = host.MapGroup("/api/host/receiving");

        receiving.MapGet("", (HttpContext context, Receiving store) => store.Get(HostAccess.Account(context)));

        receiving.MapPost("/recipient", async (HttpContext context, Receiving store) =>
        {
            var edit = await RequestBody.Read<RecipientEdit>(context);

            return store.Save(HostAccess.Account(context), new(edit.Revision, edit.Environment), edit, null);
        });

        receiving.MapPost("/sepay", async (HttpContext context, Receiving store) =>
        {
            var edit = await RequestBody.Read<CredentialEdit>(context);

            return store.Save(HostAccess.Account(context), new(edit.Revision, edit.Environment), null, edit);
        });

        receiving.MapPost("/reveal", async (HttpContext context, Receiving store) =>
            store.Reveal(HostAccess.Account(context), await RequestBody.Read<ReceivingRequest>(context)));

        receiving.MapPost("/sample", async (HttpContext context, Receiving store) =>
            store.Sample(HostAccess.Account(context), await RequestBody.Read<ReceivingRequest>(context)));

        receiving.MapPost("/checks/recipient", async (HttpContext context, Receiving store) =>
            await store.Run(HostAccess.Account(context), await RequestBody.Read<ReceivingRequest>(context), false, context.RequestAborted));

        receiving.MapPost("/checks/recipient/confirm", async (HttpContext context, Receiving store) =>
            store.Confirm(HostAccess.Account(context), await RequestBody.Read<RecipientConfirmation>(context)));

        receiving.MapPost("/checks/sepay", async (HttpContext context, Receiving store) =>
            await store.Run(HostAccess.Account(context), await RequestBody.Read<ReceivingRequest>(context), true, context.RequestAborted));

        app.MapPost("/api/webhooks/sepay/{environment}", ReceivingWebhook.Receive);
    }
}
