using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex.History;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Observation;

public static class QuestionProjection
{
    public static QuestionPage Page(string id, PendingQuestion[] questions, bool truncated, bool canAnswer, string? reason, long now,
        string? pendingNativeTurnId = null, bool pendingNativeApproval = false)
    {
        var data = new { schemaVersion = 1, threadId = id, questions, truncated, canAnswer, unavailableReason = reason };
        var revision = pendingNativeApproval ? Revision(new { data, pendingNativeTurnId, pendingNativeApproval }) :
            pendingNativeTurnId is null ? Revision(data) : Revision(new { data, pendingNativeTurnId });
        var page = new QuestionPage(1, id, questions, truncated, canAnswer, reason, revision, now)
        { PendingNativeTurnId = pendingNativeTurnId, PendingNativeApproval = pendingNativeApproval };
        if (JsonSerializer.SerializeToUtf8Bytes(page, ApiJson.Wire).Length > 65536) throw new ApiFault(502, "source_budget_exceeded", "Questions exceeded their mobile response budget."); return page;
    }
    public static QuestionPage Project(string id, JsonElement[] turns, bool canAnswer, string? reason, bool scanTruncated, long now,
        string? pendingNativeTurnId = null, bool pendingNativeApproval = false)
    {
        var questions = new Dictionary<string, PendingQuestion>(StringComparer.Ordinal); var truncated = false;
        var active = turns.LastOrDefault(turn => Text(Field(turn, "status")) == "inProgress"); var items = Field(active, "items"); var rows = items.ValueKind == JsonValueKind.Array ? items.EnumerateArray().ToArray() : [];
        foreach (var item in rows)
        {
            var key = Text(Field(item, "id")); var forms = Field(item, "questions"); if (Text(Field(item, "type")) != "agentMessage" || key is null || forms.ValueKind != JsonValueKind.Array) continue; var index = 0;
            foreach (var form in forms.EnumerateArray())
            {
                var questionId = MessageProjection.QuestionId(key, index++); var title = Text(Field(form, "title")); var options = Field(form, "options");
                if (options.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) options = JsonSerializer.SerializeToElement(Array.Empty<string>());
                if (title is null || options.ValueKind != JsonValueKind.Array || options.EnumerateArray().Any(value => value.ValueKind != JsonValueKind.String)) { truncated = true; continue; }
                var choices = options.EnumerateArray().Take(12).Select(value => Text(value)!).ToArray(); truncated |= Encoding.UTF8.GetByteCount(title) > 2048 || options.GetArrayLength() > 12 || choices.Any(value => Encoding.UTF8.GetByteCount(value) > 512);
                var turnId = Text(Field(active, "id")); if (questionId.Length > 512 || turnId is null || turnId.Length > 128) { truncated = true; continue; }
                questions[questionId] = new(questionId, turnId, Clip(title, 2048), choices.Select(value => Clip(value, 512)).ToArray(), null);
            }
        }
        foreach (var item in rows)
        {
            var type = Text(Field(item, "type")); if (type != "userMessage" && !(type == "steeringUserMessage" && Text(Field(item, "status")) == "accepted")) continue;
            var content = Field(item, type == "userMessage" ? "content" : "input"); var raw = string.Join("\n", content.ValueKind == JsonValueKind.Array ? content.EnumerateArray().Where(part => Text(Field(part, "type")) == "text" && Text(Field(part, "text")) is not null).Select(part => Text(Field(part, "text"))) : []);
            foreach (var reply in MessageProjection.Replies(raw) ?? [])
            {
                if (questions.TryGetValue(reply.QuestionId, out var question))
                    questions[reply.QuestionId] = question with { Answer = reply.Answer };
            }
        }
        truncated |= questions.Count > 12;
        return Page(id, questions.Values.TakeLast(12).ToArray(), truncated || scanTruncated, canAnswer && !truncated,
            truncated ? "Some source questions exceed the mobile limits. Answer them in Codex Desktop." : reason,
            now, pendingNativeTurnId, pendingNativeApproval);
    }
    public static PendingQuestion? Confirmation(string id, string epoch, string owner, JsonElement request)
    {
        var input = Field(request, "params"); var turn = Text(Field(input, "turnId"));
        if (Text(Field(request, "method")) != "mcpServer/elicitation/request" || Text(Field(input, "threadId")) != id || turn is null || !Identifier(turn)) return null;
        var text = ConfirmationDescription(input);
        if (text is null) return null;
        string[] choices = AllowsPersistence(Field(Field(input, "_meta"), "persist"), "always") ? ["Allow once", "Allow always", "Decline"] : ["Allow once", "Decline"];
        return new("mcp-confirmation:" + Revision(new { epoch, owner, threadId = id, request }), turn, text, choices, null);
    }

    internal static (string Prompt, bool AllowsSession)? SharedConfirmation(JsonElement input)
    {
        var meta = Field(input, "_meta");
        static bool Name(string? value) => value is { Length: > 0 and <= 128 } &&
            value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.');
        static bool Inactive(JsonElement value) => value.ValueKind is JsonValueKind.Undefined or JsonValueKind.False;

        // Handle the bounded empty approval form. URL, verification and input
        // forms keep their own richer security prompts in Codex Desktop.
        if (input.ValueKind != JsonValueKind.Object || Encoding.UTF8.GetByteCount(input.GetRawText()) > 65536 ||
            input.EnumerateObject().Any(field => field.Name is not ("threadId" or "turnId" or "serverName" or "environmentId" or "mode" or "_meta" or "message" or "requestedSchema")) ||
            Text(Field(input, "serverName")) is not { } server || !Name(server) ||
            !Inactive(Field(meta, "codex_requires_user_input")) || !Inactive(Field(meta, "codex_sensitive_action"))) return null;

        var toolName = Field(meta, "tool_name");
        var tool = Text(toolName);
        // Computer Use identifies the application in the approval description, including when invoked via node_repl.
        var computerUse = Text(Field(meta, "connector_name")) == "Computer Use" &&
            (server == "cua_repl" || server == "node_repl" && Text(Field(meta, "connector_id")) == "computer-use");
        if (!Name(tool) && !(computerUse && toolName.ValueKind == JsonValueKind.Undefined)) return null;

        var description = ConfirmationDescription(input);
        if (description is null) return null;
        var source = tool is null ? server : $"{server}/{tool}";
        var prompt = $"MCP: {source}\n{description}";
        if (Encoding.UTF8.GetByteCount(prompt) > 2048) return null;
        var allowsSession = meta.ValueKind == JsonValueKind.Object &&
            input.EnumerateObject().Count(field => field.NameEquals("_meta")) == 1 &&
            meta.EnumerateObject().Count(field => field.NameEquals("persist")) == 1 &&
            AllowsPersistence(Field(meta, "persist"), "session");
        return (prompt, allowsSession);
    }

    private static string? ConfirmationDescription(JsonElement input)
    {
        var schema = Field(input, "requestedSchema"); var meta = Field(input, "_meta");
        if (Text(Field(input, "mode")) != "form" || Text(Field(meta, "codex_approval_kind")) != "mcp_tool_call") return null;
        var properties = Field(schema, "properties"); var required = Field(schema, "required"); var additional = Field(schema, "additionalProperties");
        if (Text(Field(schema, "type")) != "object" || properties.ValueKind != JsonValueKind.Object || properties.EnumerateObject().Any() || schema.EnumerateObject().Any(pair => pair.Name is not ("type" or "properties" or "required" or "additionalProperties" or "title" or "description")) || required.ValueKind != JsonValueKind.Undefined && (required.ValueKind != JsonValueKind.Array || required.GetArrayLength() != 0) || additional.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.False)) return null;
        var message = Text(Field(input, "message")); if (message is null || Trim(message).Length == 0) return null; var lines = new List<string> { message };
        foreach (var key in new[] { "connector_name", "tool_name", "tool_title" }) if (Text(Field(meta, key)) is { } value) lines.Add(value);
        var risk = Text(Field(meta, "riskLevel")); if (risk is "high" or "low") lines.Add("Risk: " + risk);
        var details = Field(meta, "tool_params_display"); if (details.ValueKind != JsonValueKind.Array || details.GetArrayLength() is 0 or > 8) return null;
        foreach (var detail in details.EnumerateArray())
        {
            var value = Text(Field(detail, "value")); var name = Field(detail, "display_name"); if (name.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) name = Field(detail, "name");
            if (value is null || value.Length > 512 || Text(name) is not { } label) return null; lines.Add(label + ": " + value);
        }
        var text = string.Join("\n", lines);
        return Encoding.UTF8.GetByteCount(text) <= 2048 ? text : null;
    }
    private static bool AllowsPersistence(JsonElement persistence, string scope)
    {
        if (persistence.ValueKind == JsonValueKind.String) return Text(persistence) == scope;
        if (persistence.ValueKind != JsonValueKind.Array || persistence.GetArrayLength() is < 1 or > 2) return false;
        var scopes = persistence.EnumerateArray().Select(Text).ToArray();
        return scopes.All(value => value is "session" or "always") && scopes.Distinct(StringComparer.Ordinal).Count() == scopes.Length &&
            scopes.Contains(scope, StringComparer.Ordinal);
    }
}
