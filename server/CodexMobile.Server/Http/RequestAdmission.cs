using System.Security.Claims;
using CodexMobile.Core;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Codex;

namespace CodexMobile.Server.Http;

/// <summary>Captures the authenticated PC/device scope before durable feature admission.</summary>
public static class RequestAdmission
{
    public static (string Scope, Func<Task> Verify) Capture(HttpContext http, SourceBoundary source, DeviceAuthorization authorization)
    {
        var epoch = (string)http.Items[SourceFence.EpochKey]!;
        var device = http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? throw ApiFault.InvalidRequest();
        var scope = authorization.Identity.AccountEpoch + ":" + device;
        async Task Verify()
        {
            await source.RequireAsync(epoch, http.RequestAborted);
            var header = http.Request.Headers.Authorization;
            var current = authorization.Authorize(header.Count == 1 && header.ToString().StartsWith("Bearer ", StringComparison.Ordinal) ? header.ToString()[7..] : null);
            if (current != device || authorization.Identity.AccountEpoch + ":" + current != scope) throw ApiFault.SourceChanged();
        }
        return (scope, Verify);
    }
}
