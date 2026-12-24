using System.Text.Json;
using System.Text.Json.Serialization;
using Campuchia;

const int bodyLimit = 256 * 1024;
var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = bodyLimit);
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
var app = builder.Build();
var json = new JsonSerializerOptions
{
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    AllowDuplicateProperties = false
};

app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/healthz", () => Results.Ok());
app.MapPost("/api/bills/calculate", async (HttpContext context) =>
{
    context.Response.Headers.CacheControl = "no-store";
    var request = context.Request;
    if (request.ContentLength > bodyLimit) return Error("$", "body_limit", 413);
    if (!request.HasJsonContentType()) return Error("$", "invalid_content_type", 415);
    try
    {
        var bill = await JsonSerializer.DeserializeAsync<Bill>(request.Body, json, context.RequestAborted);
        return bill is null ? Error("$", "required") : Results.Ok(Calculator.Calculate(bill));
    }
    catch (BillError e)
    {
        return Error(e.Path, e.Code);
    }
    catch (JsonException e)
    {
        var path = e.Path?.StartsWith("$.") == true ? e.Path[2..] : e.Path ?? "$";
        return Error(path, path.EndsWith(".amountVnd", StringComparison.Ordinal) ? "invalid_amount" : "invalid_json");
    }
    catch (BadHttpRequestException e) when (e.StatusCode == 413)
    {
        return Error("$", "body_limit", 413);
    }
});
app.Run();

static IResult Error(string path, string code, int status = 400) =>
    Results.Json(new { errors = new[] { new { path, code } } }, statusCode: status);
