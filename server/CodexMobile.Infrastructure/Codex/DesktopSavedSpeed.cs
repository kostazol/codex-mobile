using System.Security.Cryptography;
using System.Text.Json;
using CodexMobile.Contracts;
using Microsoft.Data.Sqlite;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex;

/// <summary>Desktop's saved preference for a local model. It cannot confirm a live chat or turn tier.</summary>
public sealed class DesktopSavedSpeed(string codexHome)
{
    private static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false, MaxDepth = 8 };

    public async Task<string?> ReadAsync(string threadId, string model, CancellationToken ct, string? expectedAccountId = null)
    {
        ct.ThrowIfCancellationRequested();
        if (!Identifier(threadId) || !Token(model)) return null;
        try
        {
            var creator = await ProfileSqliteReader.ReadAsync(codexHome, Path.Combine(codexHome, "state_5.sqlite"),
                command => Creator(command, threadId), ct, budgetMs: 100, instructionLimit: 50000).ConfigureAwait(false);
            if (creator is not { } exact || expectedAccountId is not null && expectedAccountId != exact.Account) return null;
            return await ProfileSqliteReader.ReadAsync(codexHome, Path.Combine(codexHome, ".codex-global-state.sqlite"),
                command => Preference(command, exact.Account, exact.User, model), ct, budgetMs: 100, instructionLimit: 50000)
                .ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SqliteException or
            InvalidDataException or JsonException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static bool Token(string value) => value.Length is > 0 and <= 200 &&
        value.All(c => !char.IsControl(c) && !char.IsWhiteSpace(c) && !char.IsSurrogate(c) && c != '\uFFFD');

    private static (string Account, string User)? Creator(SqliteCommand command, string threadId)
    {
        command.CommandText = "SELECT 1 FROM pragma_table_list() WHERE schema='main' AND type='table' AND name='threads'";
        if (command.ExecuteScalar() is not 1L) return null;
        command.CommandText = """
            SELECT creator_account_id, creator_user_id
            FROM main.threads WHERE id=$thread COLLATE BINARY LIMIT 2
            """;
        command.Parameters.AddWithValue("$thread", threadId);
        using var rows = command.ExecuteReader();
        if (!rows.Read() || rows.GetValue(0) is not string account || rows.GetValue(1) is not string user ||
            !Token(account) || !Token(user) || rows.Read()) return null;
        return (account, user);
    }

    private static string? Preference(SqliteCommand command, string account, string user, string model)
    {
        command.CommandText = "SELECT 1 FROM pragma_table_list() WHERE schema='main' AND type='table' AND name='settings'";
        if (command.ExecuteScalar() is not 1L) return null;
        command.CommandText = """
            SELECT CASE WHEN typeof(value)='text' AND length(CAST(value AS BLOB)) <= $limit THEN value END
            FROM main.settings WHERE scope=$scope COLLATE BINARY AND key=$key COLLATE BINARY LIMIT 2
            """;
        var scope = command.Parameters.Add("$scope", SqliteType.Text);
        var key = command.Parameters.Add("$key", SqliteType.Text);
        var limit = command.Parameters.Add("$limit", SqliteType.Integer);
        JsonElement Setting(string section, string name, int maximumBytes)
        {
            scope.Value = section;
            key.Value = name;
            limit.Value = maximumBytes;
            using var rows = command.ExecuteReader();
            if (!rows.Read() || rows.GetValue(0) is not string raw || rows.Read()) return default;
            using var document = JsonDocument.Parse(raw, Strict);
            return document.RootElement.Clone();
        }

        // The renderer owner and document identity must agree in the same Desktop transaction.
        var owner = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[] { user, account }, ApiJson.Wire)));
        if (Text(Setting("global", "electron-renderer-content-owner", 256)) != owner) return null;
        var section = "electron-owner-atoms:" + owner;
        var identity = Setting(section, "local-document-identity", 4096);
        if (Text(Field(identity, "accountId")) != account || Text(Field(identity, "userId")) != user) return null;
        var speeds = Setting(section, "composer-speed-by-model-v1", 128 * 1024);
        var slot = JsonSerializer.Serialize(new string?[] { account, user, user, "chatgpt", "local", null, model }, ApiJson.Wire);
        return Text(Field(speeds, slot)) switch
        {
            "default" => "default",
            "priority" or "fast" => "priority",
            "ultrafast" => "ultrafast",
            "flex" => "flex",
            _ => null
        };
    }
}
