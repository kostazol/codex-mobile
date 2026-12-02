using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex.Catalog;
using CodexMobile.Infrastructure.Codex.Observation;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Chats;

public sealed partial class NativeChatLifecycle
{
    public Task<ThreadSummary> CreateThreadAsync(CreateThreadRequest request, CommandContext authority, CancellationToken ct) => actions.Run(async owned =>
    {
        authority = Guarded(authority); var scope = source.Capture(authority.Epoch); await Admit(scope, authority, owned).ConfigureAwait(false);
        if ((request.ProjectId is not null) == request.Projectless) throw ApiFault.InvalidRequest();
        var project = request.ProjectId is { } projectId ? await catalog.CreationProjectAsync(scope.Epoch, projectId, owned).ConfigureAwait(false) : null;
        if (request.FromThreadId is { } from)
        {
            var thread = await NativeThreadReads.Metadata(source, scope, from, owned).ConfigureAwait(false);
            if (project is null) await catalog.RequireProjectlessAsync(scope, from, thread, owned).ConfigureAwait(false);
            else await catalog.RequireCreationProjectAsync(scope, project, from, thread, owned).ConfigureAwait(false);
        }
        string? cwd;
        try { cwd = project is null ? null : ProjectDirectories.Real(project.Roots[0]); }
        catch { throw new ApiFault(409, "project_folder_unavailable", "The project folder is unavailable on this PC. No chat was created."); }
        var nativeProjectId = project?.NativeProjectId;
        DesktopProjectTarget? membership = null;
        if (memberships is not null && project is not null)
            membership = project.DesktopCatalogSelection
                ? await memberships.PrepareAsync(scope, project.NativeProjectId, project.Project.Id, owned).ConfigureAwait(false)
                : await memberships.PrepareAsync(scope, project.NativeProjectId, owned).ConfigureAwait(false);
        if (project is { DesktopCatalogSelection: true } &&
            (membership is null || membership.NativeProjectId != project.NativeProjectId || membership.DesktopProjectId != project.Project.Id))
            throw NativeProjectIndex.DesktopProjectMappingUnavailable();
        await Admit(scope, authority, owned).ConfigureAwait(false);
        var started = false;
        try
        {
            // A standalone chat has no inherited project or workspace roots.
            // Native defaults choose its cwd; no phone-supplied path is admitted.
            object parameters = project is null ? new { projectId = (string?)null, runtimeWorkspaceRoots = Array.Empty<string>() } : new { projectId = nativeProjectId, cwd, runtimeWorkspaceRoots = project.Roots };
            var result = await source.CommandAsync(scope, NativeCommand.CreateThread, parameters, Verify(scope, authority, owned), owned).ConfigureAwait(false);
            started = true;
            var thread = Field(result, "thread"); var id = Text(Field(thread, "id"));
            if (Bytes(result) > 1048576 || id is null || !Identifier(id)) throw new InvalidDataException("Invalid creation acknowledgement.");
            using var hold = await sessions.HoldCreatedAsync(id, scope, owned).ConfigureAwait(false);
            if (!CreationProjectMatches(thread, nativeProjectId) || string.IsNullOrEmpty(Text(Field(result, "model"))) || Text(Field(result, "cwd")) is not { } returned) throw new InvalidDataException("Invalid creation acknowledgement.");
            var resolved = ProjectDirectories.Real(returned);
            if (cwd is not null && !ProjectDirectories.Same(resolved, cwd)) throw new InvalidDataException("Invalid creation directory.");
            await Admit(scope, authority, owned).ConfigureAwait(false);
            await source.CommandAsync(scope, NativeCommand.RenameThread, new { threadId = id, name = "New chat" }, Verify(scope, authority, owned), owned).ConfigureAwait(false);
            var persisted = await NativeThreadReads.Metadata(source, scope, id, owned).ConfigureAwait(false);
            if (!CreationProjectMatches(persisted, nativeProjectId) || Text(Field(persisted, "name")) != "New chat") throw new InvalidDataException("Creation was not persisted.");
            if (membership is not null) await memberships!.RecordAsync(scope, membership, id, request.OperationId, authority, owned).ConfigureAwait(false);
            await source.RequireAsync(scope, owned).ConfigureAwait(false); sessions.Remember(id, scope, result);
            var updated = Field(thread, "updatedAt"); var summary = new ThreadSummary(id, "New chat", updated.ValueKind == System.Text.Json.JsonValueKind.Number ? updated.GetDouble() * 1000 : clock.GetUtcNow().ToUnixTimeMilliseconds(), "idle", false, project?.Project.Name) { ProjectId = request.ProjectId };
            observations.Track(summary, scope.Version); InvalidateChats(scope.Epoch); return summary;
        }
        catch (ApiFault error) when (!started && (error.Status == 401 || error.Code is "source_changed" or "server_closing")) { throw; }
        catch { throw new ApiFault(504, "command_outcome_unknown", "Chat creation could not be confirmed. Check the project list before starting another creation request."); }
    }, ct);
    private static bool CreationProjectMatches(System.Text.Json.JsonElement thread, string? projectId) => projectId is null ? Field(thread, "projectId").ValueKind == System.Text.Json.JsonValueKind.Null : Text(Field(thread, "projectId")) == projectId;
}
