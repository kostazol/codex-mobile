using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Persistence;
using CodexMobile.Contracts;
using CodexMobile.Infrastructure.Persistence;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Queues;
using CodexMobile.Core.Goals;

namespace CodexMobile.Server.Hosting;

public static class CommandComposition
{
    public static void AddCommands(this IServiceCollection services)
    {
        services.AddSingleton(provider => new CommandJournal(provider.GetRequiredService<IPrivateDocuments>(), new SqliteReceiptArchive(provider.GetRequiredService<ServerSettings>().StateDirectory, "operations")));
        services.AddSingleton(provider => new BranchJournal(provider.GetRequiredService<IPrivateDocuments>(), new SqliteReceiptArchive(provider.GetRequiredService<ServerSettings>().StateDirectory, "branches")));
        services.AddSingleton<ChatLifecycle>();
        services.AddSingleton<ChatArchive>();
        services.AddSingleton<CommandAdmission>();
        services.AddSingleton<LegacyMobileQueue>(); services.AddSingleton<QueueClaims>(); services.AddSingleton<SharedQueue>();
        services.AddSingleton<AttachmentDispatch>(); services.AddSingleton<ChatMessages>(); services.AddSingleton<ChatQueues>(); services.AddSingleton<ChatStop>();
        services.AddSingleton<GoalQuery>(); services.AddSingleton<GoalCommands>();
        services.AddSingleton<ITurnRetrySource>(provider => provider.GetRequiredService<ICodexSource>() as ITurnRetrySource ?? new UnsupportedRetry());
        services.AddSingleton<TurnRetry>();
        services.AddSingleton<IEditMessageSource>(provider => provider.GetRequiredService<ICodexSource>() as IEditMessageSource ?? new UnsupportedEdit());
        services.AddSingleton<EditMessage>();
        services.AddSingleton<IQuestionAnswerSource>(provider => provider.GetRequiredService<ICodexSource>() as IQuestionAnswerSource ?? new UnsupportedAnswer());
        services.AddSingleton<QuestionAnswer>();
    }
    private sealed class UnsupportedRetry : ITurnRetrySource
    {
        public Task<Func<Action, Task>> PrepareTurnRetryAsync(string id, string turnId, string epoch, CancellationToken ct) => Task.FromException<Func<Action, Task>>(new ApiFault(501, "not_supported", "Retry is unavailable for this session."));
    }
    private sealed class UnsupportedAnswer : IQuestionAnswerSource
    {
        public Task AnswerAsync(string id, AnswerRequest request, CommandContext context, CancellationToken ct) => Task.FromException(new ApiFault(501, "not_supported", "Update the PC backend to answer questions."));
    }
    private sealed class UnsupportedEdit : IEditMessageSource
    {
        private static ApiFault Fault() => new(501, "not_supported", "Editing a sent message is unavailable for this session.");
        public Task<EditMessagePreview> PreviewEditMessageAsync(string id, string turnId, string messageId, string epoch, CancellationToken ct) =>
            Task.FromException<EditMessagePreview>(Fault());
        public Task<Func<Action, Task>> PrepareEditMessageAsync(string id, EditMessageRequest request, string epoch, CancellationToken ct) =>
            Task.FromException<Func<Action, Task>>(Fault());
    }
}
