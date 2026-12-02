using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex.Chats;
using Xunit;

namespace CodexMobile.Tests;

public sealed class DesktopProjectIdentityTests
{
    private static string Owner(string user = "desktop-user", string account = "workspace-one") =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[] { user, account })));

    private static JsonObject Identity(string user = "desktop-user", string account = "workspace-one") =>
        new() { ["userId"] = user, ["accountId"] = account };

    private static JsonObject CurrentState(MembershipPeer peer, string user = "desktop-user", string account = "workspace-one")
    {
        var saved = JsonNode.Parse(peer.State.Saved.GetRawText())!.AsObject();
        saved["electron-renderer-content-owner"] = Owner(user, account);
        saved["electron-owner-atoms:" + Owner(user, account)] = new JsonObject { ["local-document-identity"] = Identity(user, account) };
        return saved;
    }

    private static void CurrentOwner(MembershipPeer peer, string user = "desktop-user", string account = "workspace-one") =>
        peer.State.Saved = JsonSerializer.SerializeToElement(CurrentState(peer, user, account));

    [Fact]
    public async Task CurrentRendererOwnerUsesQualifiedIdentityAndCapturesTheExactOwner()
    {
        await using var peer = new MembershipPeer(); CurrentOwner(peer);
        await peer.Record();
        var row = Assert.Single(peer.Rows());
        Assert.Equal("legacy", row.GetProperty("desktopProjectId").GetString());
        Assert.Equal(Owner(), row.GetProperty("desktopOwner").GetString());
    }

    [Theory]
    [InlineData("wrong-account")]
    [InlineData("wrong-owner-hash")]
    [InlineData("missing-identity")]
    [InlineData("missing-user")]
    [InlineData("missing-account")]
    [InlineData("null-marker")]
    [InlineData("object-marker")]
    public async Task InvalidCurrentOwnerCannotFallBackToUnownedProjectMapping(string fault)
    {
        await using var peer = new MembershipPeer();
        var saved = CurrentState(peer);
        var identity = saved["electron-owner-atoms:" + Owner()]!["local-document-identity"]!.AsObject();
        switch (fault)
        {
            case "wrong-account": saved = CurrentState(peer, account: "another-account"); break;
            case "wrong-owner-hash": identity["userId"] = "another-user"; break;
            case "missing-identity": saved.Remove("electron-owner-atoms:" + Owner()); break;
            case "missing-user": identity.Remove("userId"); break;
            case "missing-account": identity.Remove("accountId"); break;
            case "null-marker": saved["electron-renderer-content-owner"] = null; break;
            case "object-marker": saved["electron-renderer-content-owner"] = new JsonObject(); break;
        }
        peer.State.Saved = JsonSerializer.SerializeToElement(saved);
        await peer.Record(); peer.HasTurn = true;
        await peer.Memberships.SynchronizeAsync(TestContext.Current.CancellationToken);
        Assert.Equal(JsonValueKind.Null, Assert.Single(peer.Rows()).GetProperty("desktopProjectId").ValueKind);
        Assert.Equal(0, peer.Tools.Writes);
    }

    [Fact]
    public async Task LegacyOwnerStorageStillCapturesItsValidatedOwner()
    {
        await using var peer = new MembershipPeer(); peer.DesktopAccount("desktop-user", "workspace-one");
        await peer.Record();
        Assert.Equal(Owner(), Assert.Single(peer.Rows()).GetProperty("desktopOwner").GetString());
    }

    [Fact]
    public async Task MatchingCurrentAndLegacyOwnerStorageCanSynchronize()
    {
        await using var peer = new MembershipPeer(); peer.DesktopAccount("desktop-user", "workspace-one"); CurrentOwner(peer);
        await peer.Record(); peer.HasTurn = true;
        await peer.Memberships.SynchronizeAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, peer.Tools.Writes); Assert.Empty(peer.Rows());
    }

    [Fact]
    public async Task ConflictingCurrentAndLegacyOwnersCannotSynchronize()
    {
        await using var peer = new MembershipPeer(); peer.DesktopAccount("legacy-user", "workspace-one"); CurrentOwner(peer);
        await peer.Record(); peer.HasTurn = true;
        await peer.Memberships.SynchronizeAsync(TestContext.Current.CancellationToken);
        Assert.Equal(JsonValueKind.Null, Assert.Single(peer.Rows()).GetProperty("desktopProjectId").ValueKind);
        Assert.Equal(0, peer.Tools.Writes);
    }

    [Fact]
    public async Task MalformedCurrentMarkerCannotFallBackToValidLegacyOwner()
    {
        await using var peer = new MembershipPeer(); peer.DesktopAccount("desktop-user", "workspace-one");
        var saved = JsonNode.Parse(peer.State.Saved.GetRawText())!.AsObject(); saved["electron-renderer-content-owner"] = null;
        peer.State.Saved = JsonSerializer.SerializeToElement(saved);
        await peer.Record(); peer.HasTurn = true;
        await peer.Memberships.SynchronizeAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, peer.Tools.Writes); Assert.Single(peer.Rows());
    }

    [Fact]
    public async Task CurrentOwnerSwitchPreservesTheOriginalOwnersPendingIntent()
    {
        await using var peer = new MembershipPeer(); CurrentOwner(peer); await peer.Record(); peer.HasTurn = true;
        CurrentOwner(peer, "another-user");
        await peer.Memberships.SynchronizeAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, peer.Tools.Writes);
        Assert.Equal(Owner(), Assert.Single(peer.Rows()).GetProperty("desktopOwner").GetString());
        CurrentOwner(peer);
        await peer.Memberships.SynchronizeAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, peer.Tools.Writes); Assert.Empty(peer.Rows());
    }

    [Fact]
    public async Task CurrentOwnerSwitchAtTheFinalWriterRefusesBeforeDispatch()
    {
        await using var peer = new MembershipPeer(); CurrentOwner(peer); await peer.Record(); peer.HasTurn = true;
        peer.Tools.BeforeAdmission = () => CurrentOwner(peer, "another-user");
        var error = await Assert.ThrowsAsync<ApiFault>(() => peer.Memberships.SynchronizeAsync(TestContext.Current.CancellationToken));
        Assert.Equal("source_changed", error.Code); Assert.Equal(0, peer.Tools.Writes);
        Assert.False(Assert.Single(peer.Rows()).GetProperty("dispatched").GetBoolean());
    }
}
