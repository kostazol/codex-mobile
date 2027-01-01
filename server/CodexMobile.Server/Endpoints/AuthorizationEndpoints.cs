using System.Security.Claims;
using CodexMobile.Contracts;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Codex;
using CodexMobile.Core;
using System.Text.Json;
using CodexMobile.Core.Commands;
using CodexMobile.Server.Hosting;
using CodexMobile.Server.Http;

namespace CodexMobile.Server.Endpoints;

public static class AuthorizationEndpoints
{
    public static void MapAuthorization(this WebApplication app)
    {
        var login = app.MapGroup("/v1/auth");
        login.MapPost("/pair", async (HttpContext http, DeviceAuthorization auth, SourceBoundary source) =>
        {
            var fields = await Fields(http.Request, http.RequestAborted, "secret", "deviceName", "operationId");
            var input = new PairRequest(Coerce(fields["secret"]), Coerce(fields["deviceName"]), Coerce(fields["operationId"]));
            RequestFields.Text(input.Secret, 20, 256); RequestFields.Text(input.DeviceName, 1, 80); OperationIdentifier.Validate(input.OperationId);
            auth.AdmitPair(http.Connection.RemoteIpAddress?.ToString() ?? "unknown", input);
            var epoch = await source.EnsureAsync(http.RequestAborted);
            var result = await auth.PairAsync(input, source.Identity, http.RequestAborted);
            await source.RequireAsync(epoch, http.RequestAborted);
            return result;
        }).AllowAnonymous();
        login.MapPost("/refresh", async (HttpContext http, DeviceAuthorization auth, SourceBoundary source, CodexMobile.Core.Hosting.DesktopApplication desktop) =>
        {
            var fields = await Fields(http.Request, http.RequestAborted, "refreshToken", "operationId");
            var input = new RefreshRequest(Coerce(fields["refreshToken"]), Coerce(fields["operationId"]));
            RequestFields.Text(input.RefreshToken, 20, 256); OperationIdentifier.Validate(input.OperationId);
            auth.AdmitRefresh(http.Connection.RemoteIpAddress?.ToString() ?? "unknown", input);
            // An enrolled phone must be able to start Codex while the source is down.
            // Refresh still verifies the permanent PC credential and keeps its scope.
            if (desktop.Configured) return await auth.RefreshAsync(input, source.Identity, http.RequestAborted);
            var epoch = await source.EnsureAsync(http.RequestAborted);
            var result = await auth.RefreshAsync(input, source.Identity, http.RequestAborted);
            await source.RequireAsync(epoch, http.RequestAborted);
            return result;
        }).AllowAnonymous();
        login.MapPost("/address-proof", async (HttpContext http, DeviceAuthorization auth, ServerSettings settings) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            auth.Rate("address-proof:" + (http.Connection.RemoteIpAddress?.ToString() ?? "unknown"), maximum: 60);
            var body = await RequestFields.LimitedJsonAsync(http.Request, 1024, http.RequestAborted);
            var input = body.Deserialize<AddressProofRequest>(ApiJson.Requests) ?? throw ApiFault.InvalidRequest();
            if (input.DeviceId.Length is < 1 or > 128 || input.DeviceId.Any(char.IsControl) ||
                input.Challenge.Length != 36 || !Guid.TryParseExact(input.Challenge, "D", out var challenge) ||
                input.Challenge != challenge.ToString("D") || input.Challenge[14] != '4' ||
                input.Challenge[19] is not ('8' or '9' or 'a' or 'b')) throw ApiFault.InvalidRequest();
            var origin = AddressProofOrigin.Read(settings) ?? throw new ApiFault(409, "address_origin_unconfigured",
                "Set the phone HTTPS address on the PC before changing it on the phone.");
            return auth.ProveAddress(input, origin);
        }).AllowAnonymous();
        login.MapPost("/logout", async (HttpContext http, DeviceAuthorization auth) =>
        {
            http.RequestServices.GetService<CodexMobile.Core.Dictation.DictationCache>()?.Clear(auth.Identity.AccountEpoch + ":" + http.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
            await auth.RevokeAsync(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!, http.RequestAborted);
            return Results.NoContent();
        });
        app.MapGet("/v1/session", (SourceBoundary source) => source.Identity).WithSourceFence();
    }
    private static async Task<Dictionary<string, JsonElement>> Fields(HttpRequest request, CancellationToken ct, params string[] expected)
    {
        // Match the old JSON Schema's unambiguous scalar/single-value coercion
        // without accepting extra/missing/duplicate fields or changing the DTOs.
        var body = await RequestFields.LimitedJsonAsync(request, 8192, ct);
        var fields = body.Deserialize<Dictionary<string, JsonElement>>(ApiJson.Requests) ?? throw ApiFault.InvalidRequest();
        if (fields.Count != expected.Length || expected.Any(name => !fields.ContainsKey(name))) throw ApiFault.InvalidRequest();
        return fields;
    }
    private static string Coerce(JsonElement input)
    {
        var value = input.ValueKind == JsonValueKind.Array && input.GetArrayLength() == 1 ? input[0] : input;
        // AJV converts numeric overflow to bounded literal strings in string
        // fields. No non-finite JSON number is emitted or used as a credential.
        if (value.ValueKind == JsonValueKind.Number && double.IsInfinity(value.GetDouble()))
            return value.GetDouble() < 0 ? "-Infinity" : "Infinity";
        return RequestFields.CoercedString(input);
    }
}
