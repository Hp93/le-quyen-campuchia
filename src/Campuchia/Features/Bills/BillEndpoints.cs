namespace Campuchia;

internal static class BillEndpoints
{
    internal static void Map(WebApplication app)
    {
        app.MapPost("/api/bills/calculate", async (HttpRequest request) =>
            Calculator.Calculate(await RequestBody.Read<Bill>(request.HttpContext)));
    }
}
