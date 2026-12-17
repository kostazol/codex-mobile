using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Persistence;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.History;

public static class MessageProjection
{
    internal static string QuestionId(string id, int index) => LegacyJson.Stringify(JsonSerializer.SerializeToElement(new object[] { "request_user_input_async", id, index }, ApiJson.Wire));
    public static MessageQuestion[]? Questions(JsonElement item)
    {
        var id = Text(Field(item, "id")); var questions = Field(item, "questions");
        if (Text(Field(item, "type")) != "agentMessage" || id is null || questions.ValueKind != JsonValueKind.Array || questions.GetArrayLength() == 0) return null;
        var result = new List<MessageQuestion>(); var index = 0;
        foreach (var source in questions.EnumerateArray().Take(12))
        {
            var key = QuestionId(id, index++); var title = Text(Field(source, "title")); var options = Field(source, "options");
            if (options.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) options = JsonSerializer.SerializeToElement(Array.Empty<string>());
            if (title is null || options.ValueKind != JsonValueKind.Array || options.EnumerateArray().Any(value => value.ValueKind != JsonValueKind.String) || key.Length > 512) continue;
            var choices = options.EnumerateArray().Take(12).Select(value => Clip(Text(value)!, 512)).ToArray();
            result.Add(new(key, Clip(title, 2048), choices, Encoding.UTF8.GetByteCount(title) > 2048 || options.GetArrayLength() > 12 || options.EnumerateArray().Take(12).Any(value => Encoding.UTF8.GetByteCount(Text(value)!) > 512)));
        }
        return result.Count == 0 ? null : result.ToArray();
    }
    public static QuestionReply[]? Replies(string raw)
    {
        const string separator = "\n## My request:\n", opening = "<send_user_message_question_reply>", closing = "</send_user_message_question_reply>";
        var offset = raw.LastIndexOf(separator, StringComparison.Ordinal); var text = Trim(offset < 0 ? raw : raw[(offset + separator.Length)..]);
        if (!text.StartsWith(opening, StringComparison.Ordinal) || !text.EndsWith(closing, StringComparison.Ordinal) || Encoding.UTF8.GetByteCount(text) > 65536) return null;
        try
        {
            using var document = JsonDocument.Parse(text[opening.Length..^closing.Length]); var root = document.RootElement;
            var rows = root.ValueKind == JsonValueKind.Array ? root.EnumerateArray().ToArray() : [root]; if (rows.Length is 0 or > 12) return null;
            var replies = new List<QuestionReply>();
            foreach (var row in rows)
            {
                var id = Text(Field(row, "questionItemId")); var question = Text(Field(row, "question")); var answer = Text(Field(row, "answer"));
                if (id is null || id.Length > 512 || question is null || answer is null) return null;
                using var identity = JsonDocument.Parse(id); var parts = identity.RootElement;
                if (parts.ValueKind != JsonValueKind.Array || parts.GetArrayLength() != 3 || Text(parts[0]) != "request_user_input_async" || Text(parts[1]) is not { Length: > 0 } || parts[2].ValueKind != JsonValueKind.Number || !parts[2].TryGetDouble(out var index) || !double.IsFinite(index) || index < 0 || Math.Truncate(index) != index) return null;
                replies.Add(new(id, Clip(question, 2048), Clip(answer, 16000), Encoding.UTF8.GetByteCount(question) > 2048 || Encoding.UTF8.GetByteCount(answer) > 16000));
            }
            return replies.ToArray();
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { return null; }
    }
    public static HistoryMessage Project(JsonElement item, string fallbackId, AttachmentContext? context = null)
    {
        context ??= new(); var type = Text(Field(item, "type")); var user = type == "userMessage" || type == "steeringUserMessage" && Text(Field(item, "status")) == "accepted";
        var content = MessageMedia.Content(item); var media = MessageMedia.SourceAttachments(item, context);
        var candidates = media.Where(value => value.Source.Type == "file").Select(value => new AttachmentCandidate(value.Source.Value, value.Descriptor.Kind)).ToArray();
        var evidence = MessageMedia.Evidence(content, context);
        var text = user ? string.Join("\n", content.Where(part => Text(Field(part, "type")) == "text" && Text(Field(part, "text")) is not null && !content.Any(mention => Text(Field(mention, "type")) == "mention" && Text(Field(part, "text")) == "Attached file: " + String(Field(mention, "name")) + "\n" + String(Field(mention, "path")) && media.Any(value => value.Descriptor.Kind == "file" && value.Source.Value == Text(Field(mention, "path")))))
            .Select(part => AttachmentText.Parse(Text(Field(part, "text"))!, candidates, value => AttachmentPaths.ManagedText(value, context), evidence).Text)) : String(UsageProjection.Truthy(Field(item, "text")) ? Field(item, "text") : JsonSerializer.SerializeToElement(""));
        var replies = user ? Replies(text) : null;
        var attachmentLimit = MessageMedia.HistoryAttachmentLimit(type);
        var projectedMedia = media.Take(attachmentLimit).Select(value => value.Descriptor).ToArray();
        if (type == "agentMessage")
        {
            var allowed = projectedMedia.Where(value => value.LinkTarget is not null)
                .Select(value => value.LinkTarget!).ToHashSet(StringComparer.Ordinal);
            text = AssistantVisualizations.Render(text, allowed);
            text = AssistantFileCitations.Render(text, context.Cwd, allowed);
        }
        // Structured cards retain their existing limits. If they would lose text,
        // keep the complete source envelope as the ordinary readable message.
        if (replies?.Any(reply => reply.Truncated) == true) replies = null;
        var questions = Questions(item);
        var generated = questions is null ? null : string.Join("\n\n", questions.Select(question => string.Join("\n", new[] { question.Question }.Concat(question.Options.Select(option => "- " + option)))));
        var display = generated is { Length: > 0 } && Trim(text) == generated ? "" : text;
        var body = replies is null ? display : string.Join("\n\n", replies.Select(reply => reply.Answer));
        var attachments = projectedMedia.Take(MessageMedia.LegacyAttachmentLimit).ToArray();
        var additionalLinks = projectedMedia.Skip(attachments.Length).ToArray();
        var more = media.Length > attachments.Length; var unknown = content.Any(part => Text(Field(part, "type")) is not ("text" or "localImage" or "image" or "mention"));
        var incompleteQuestions = questions is not null && (questions.Any(question => question.Truncated) || Field(item, "questions").GetArrayLength() > questions.Length);
        var key = type == "steeringUserMessage" && UsageProjection.Truthy(Field(item, "serverUserMessageId")) ? Field(item, "serverUserMessageId") : Field(item, "id");
        return new(UsageProjection.Truthy(key) ? String(key) : fallbackId, user ? "user" : "assistant", body, unknown || incompleteQuestions)
        {
            Branchable = type == "agentMessage" && Text(Field(item, "id")) is { Length: > 0 and <= 512 } ? true : null,
            Attachments = user || media.Length > 0 ? attachments : null,
            AttachmentsTruncated = user || media.Length > 0 ? more : null,
            AdditionalWorkspaceLinks = additionalLinks.Length > 0 ? additionalLinks : null,
            AdditionalWorkspaceLinksTruncated = additionalLinks.Length > 0 ? media.Length > projectedMedia.Length : null,
            Questions = questions,
            QuestionReplies = replies
        };
    }
}
