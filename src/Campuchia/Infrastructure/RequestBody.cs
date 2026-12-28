using System.Text.Json;
using System.Text.Json.Serialization;

namespace Campuchia;

internal static class RequestBody
{
    internal const int Limit = 256 * 1024;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };


    internal static async Task<T> Read<T>(HttpContext context) where T : class
    {
        if (context.Request.ContentLength > Limit)
            throw new BadHttpRequestException("body_limit", 413);

        if (!context.Request.HasJsonContentType())
            throw new BadHttpRequestException("invalid_content_type", 415);

        return await JsonSerializer.DeserializeAsync<T>(context.Request.Body, Json, context.RequestAborted)
            ?? throw new BillError("$", "required");
    }
}
