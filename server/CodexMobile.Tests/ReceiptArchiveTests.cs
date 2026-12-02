using System.Security.Cryptography;
using System.Text.Json;
using CodexMobile.Core.Persistence;
using CodexMobile.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace CodexMobile.Tests;

public sealed class ReceiptArchiveTests
{
    [Fact]
    public async Task MissingRequiredArchiveIsNeverRecreatedByReadOrWrite()
    {
        using var directory = new TestDirectory(); var ct = TestContext.Current.CancellationToken;
        await using var archive = new SqliteReceiptArchive(directory.Root, "operations");
        await Assert.ThrowsAsync<IOException>(() => archive.VerifyAsync(ct));
        await Assert.ThrowsAsync<IOException>(() => archive.GetAsync(new string('a', 24), ct));
        await Assert.ThrowsAsync<IOException>(() => archive.PutAsync(new Dictionary<string, JsonElement>(), true, ct));
        Assert.False(File.Exists(Path.Combine(directory.Root, "operations.archive.sqlite")));
    }

    [Theory]
    [InlineData("PRAGMA user_version=2")]
    [InlineData("UPDATE metadata SET kind='branches'")]
    public async Task FutureSchemaOrWrongJournalKindIsPreservedForExplicitRecovery(string mutation)
    {
        using var directory = new TestDirectory(); var ct = TestContext.Current.CancellationToken;
        var file = Path.Combine(directory.Root, "operations.archive.sqlite");
        await using var archive = new SqliteReceiptArchive(directory.Root, "operations");
        await archive.PutAsync(new Dictionary<string, JsonElement> { [new string('a', 24)] = JsonSerializer.SerializeToElement(new { fixture = "retained" }) }, false, ct);
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString()))
        {
            await connection.OpenAsync(ct); using var command = connection.CreateCommand(); command.CommandText = mutation; await command.ExecuteNonQueryAsync(ct);
        }
        var before = SHA256.HashData(await File.ReadAllBytesAsync(file, ct));
        await Assert.ThrowsAsync<IOException>(() => archive.VerifyAsync(ct));
        Assert.Equal(before, SHA256.HashData(await File.ReadAllBytesAsync(file, ct)));
    }

    [Fact]
    public async Task CommittedArchiveHasPinnedNativeVersionAndCanBeOpenedAfterEveryCall()
    {
        using var directory = new TestDirectory(); var ct = TestContext.Current.CancellationToken; var key = new string('b', 24);
        var row = JsonSerializer.SerializeToElement(new { unicode = "Синтетика 🌍", value = 1e-7 });
        await using var archive = new SqliteReceiptArchive(directory.Root, "branches");
        await archive.PutAsync(new Dictionary<string, JsonElement> { [key] = row }, false, ct);
        await archive.VerifyAsync(ct); Assert.Equal(LegacyJson.Stringify(row), LegacyJson.Stringify((await archive.GetAsync(key, ct))!.Value));
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory.Root, "branches.archive.sqlite"), Pooling = false, Mode = SqliteOpenMode.ReadOnly }.ToString());
        await connection.OpenAsync(ct); using var command = connection.CreateCommand(); command.CommandText = "SELECT sqlite_version()";
        Assert.Equal("3.53.4", await command.ExecuteScalarAsync(ct));
        command.CommandText = "PRAGMA journal_mode"; Assert.Equal("delete", await command.ExecuteScalarAsync(ct));
        command.CommandText = "PRAGMA quick_check"; Assert.Equal("ok", await command.ExecuteScalarAsync(ct));
    }
}
