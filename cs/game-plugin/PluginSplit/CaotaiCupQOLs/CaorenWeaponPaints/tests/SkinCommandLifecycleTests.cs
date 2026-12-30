using System;
using System.Collections.Generic;
using CaotaiCup.WeaponPaints.Core;
using CaotaiCup.WeaponPaints.Menus;
using Xunit;

namespace CaotaiCup.WeaponPaints.Tests;

public sealed class SkinCommandLifecycleTests
{
    [Fact]
    public void PlayerCommands_MapAliasesToTheirExpectedTargets()
    {
        var expected = new (string Alias, SkinCommandTarget Target)[]
        {
            ("skin", SkinCommandTarget.Main), ("ws", SkinCommandTarget.Main),
            ("wp", SkinCommandTarget.Refresh), ("skins", SkinCommandTarget.Weapons),
            ("knife", SkinCommandTarget.Knife), ("gloves", SkinCommandTarget.Gloves),
            ("agents", SkinCommandTarget.Agents), ("music", SkinCommandTarget.Music),
            ("pin", SkinCommandTarget.Pins), ("pins", SkinCommandTarget.Pins),
            ("coin", SkinCommandTarget.Pins), ("coins", SkinCommandTarget.Pins),
            ("stattrak", SkinCommandTarget.StatTrak), ("st", SkinCommandTarget.StatTrak)
        };
        foreach (var (alias, target) in expected)
            Assert.Equal(target, SkinCommandCatalog.PlayerCommands[alias]);
    }

    [Fact]
    public void ChatSessions_CancellingOnePlayerLeavesTheOtherRequestConsumableOnce()
    {
        var now = DateTimeOffset.UnixEpoch;
        var sessions = new ChatInputSessionStore(TimeSpan.FromSeconds(10));
        var kept = new ChatInputRequest(ChatInputKind.Wear, default, WeaponDefIndex: 7);
        sessions.Begin(1, new ChatInputRequest(ChatInputKind.Search, default), now);
        sessions.Begin(2, kept, now.AddSeconds(1));

        Assert.True(sessions.Cancel(1));
        Assert.False(sessions.TryConsume(1, now.AddSeconds(2), out _));
        Assert.True(sessions.TryConsume(2, now.AddSeconds(2), out var consumed));
        Assert.Equal(kept, consumed);
        Assert.False(sessions.TryConsume(2, now.AddSeconds(2), out _));
    }

    [Fact]
    public void ChatSessions_ReopeningReplacesTheRequestAndRestartsOnlyItsTimeout()
    {
        var now = DateTimeOffset.UnixEpoch;
        var sessions = new ChatInputSessionStore(TimeSpan.FromSeconds(10));
        var search = new ChatInputRequest(ChatInputKind.Search, default);
        var replacement = new ChatInputRequest(ChatInputKind.StickerSearch, default, WeaponDefIndex: 7, StickerSlot: 2);
        sessions.Begin(1, search, now);
        sessions.Begin(2, search, now.AddSeconds(1));
        sessions.Begin(1, replacement, now.AddSeconds(6));

        var later = now.AddSeconds(12);
        Assert.False(sessions.TryConsume(2, later, out _));
        Assert.True(sessions.TryConsume(1, later, out var consumed));
        Assert.Equal(replacement, consumed);
        sessions.Begin(2, search, later);
        Assert.True(sessions.TryConsume(2, later.AddSeconds(1), out var reopened));
        Assert.Equal(search, reopened);
    }

    [Fact]
    public void PickupBatch_DeduplicatesEachLifeAndPawnSeparatelyWithinATick()
    {
        var batch = new PickupRefreshBatch();
        var firstLife = new WeaponRefreshIdentity(1, 101, 201, 2, 1, LifeGeneration: 1);
        var nextLife = firstLife with { LifeGeneration = 2 };
        var replacedPawn = nextLife with { Pawn = 202 };

        Assert.True(batch.TrySchedule(50, firstLife));
        Assert.True(batch.TrySchedule(50, nextLife));
        Assert.True(batch.TrySchedule(50, replacedPawn));
        Assert.False(batch.TrySchedule(50, firstLife));
        Assert.False(batch.TrySchedule(50, nextLife));
        Assert.False(batch.TrySchedule(50, replacedPawn));
        Assert.True(batch.TrySchedule(51, replacedPawn));
    }

    [Fact]
    public void RefreshGuard_RejectsQueuedWorkAfterALifeOrPawnChange()
    {
        var scheduled = new WeaponRefreshIdentity(1, 101, 201, 2, 1, LifeGeneration: 1);
        Assert.True(WeaponRefreshWorkflow.CanApply(scheduled, scheduled));
        Assert.False(WeaponRefreshWorkflow.CanApply(scheduled, scheduled with { LifeGeneration = 2 }));
        Assert.False(WeaponRefreshWorkflow.CanApply(scheduled, scheduled with { Pawn = 202 }));
    }

    [Fact]
    public void PickupRefresh_CoalescesEventsButRefreshesBothEquippedEntitiesOfTheSameType()
    {
        var batch = new PickupRefreshBatch();
        var player = new WeaponRefreshIdentity(1, 101, 201, 2, 1);
        var equipped = new (uint Handle, ushort DefIndex)[] { (301, 7), (302, 7) };
        var refreshed = new List<uint>();
        foreach (var _ in equipped)
            if (batch.TrySchedule(50, player))
                WeaponRefreshWorkflow.Apply(equipped, weapon => refreshed.Add(weapon.Handle));

        Assert.Equal(new uint[] { 301, 302 }, refreshed);
    }
}
