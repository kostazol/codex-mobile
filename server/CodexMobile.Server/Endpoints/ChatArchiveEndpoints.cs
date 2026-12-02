using System.Security.Claims;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Server.Http;

namespace CodexMobile.Server.Endpoints;

public static class ChatArchiveEndpoints
{
    public static void MapChatArchive(this WebApplication app)
    {
        app.MapPost("/v1/threads/{id}/archive", async (string id, HttpContext http, ChatArchive archive, CommandAdmission admission, CancellationToken ct) =>
        {
            var input = Normalize(await RequestFields.LimitedJsonAsync(http.Request, 8192, ct));
            var authority = admission.Capture((string)http.Items[SourceFence.EpochKey]!, http.User.FindFirstValue(ClaimTypes.NameIdentifier)!, http.Request.Headers.Authorization.ToString()[7..]);
            return TypedResults.Ok(await archive.ArchiveAsync(id, input, authority, ct));
        }).WithSourceFence();
    }
    private static ArchiveThreadRequest Normalize(JsonElement raw)
    {
        if (raw.ValueKind != JsonValueKind.Object) throw ApiFault.InvalidRequest();
        var fields = raw.EnumerateObject().ToArray();
        if (fields.Length != 1 || fields[0].Name != "operationId" || fields[0].Value.ValueKind != JsonValueKind.String)
            throw ApiFault.InvalidRequest();
        var operation = fields[0].Value.GetString()!; OperationIdentifier.Validate(operation);
        return new(operation);
    }
}
