using CaorenCup.Contracts;
using CaorenCup.Effects;
using CaorenCup.Features.InGameMenu;
using CaorenCup.Gamemodes.Chaos;
using CaorenCup.Gamemodes.Random;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

[Collection("Effects capability")]
public sealed class EffectsIntegrationTests
{
    [Fact]
    public void Mode_switch_reclaims_world_objects_and_invalidates_old_personal_notices()
    {
        var owner = new VisualPlayer(1, 101, 201);
        var opponent = new VisualPlayer(2, 102, 202);
        var world = new EffectsRecorder();
        float now = 10;
        var fx = new EffectsDispatcher(() => now,
            slot => slot == owner.Slot ? new(owner, 2, true) : new(opponent, 3, true),
            world, CaorenCupVisualEffects.NotifyHudChanged);
        var shown = new Dictionary<int, string[]>();
        void Paint(int slot)
        {
            var viewer = slot == owner.Slot ? owner : opponent;
            shown[slot] = HudEffectsPresentation.Build(CaorenCupVisualEffects.Snapshot(viewer),
                viewer, now, fx.CurrentRound("random"), fx.CurrentRound("chaos")).Select(i => i.Text).ToArray();
        }

        CaorenCupVisualEffects.Publish(fx);
        CaorenCupVisualEffects.HudChanged += Paint;
        try
        {
            var random = new RandomVisualSession(CaorenCupVisualEffects.Emit);
            random.Reset(CaorenCupVisualEffects.BeginRound("random"));
            random.Track(owner.Pawn, "black_hole", "vortex", 50, owner, critical: true);
            random.Track(owner.Pawn, "black_hole", "vortex", 50, owner, VisualChannel.World, critical: true);
            Assert.Equal("黑洞", Assert.Single(shown[owner.Slot]));
            Assert.False(shown.ContainsKey(opponent.Slot));
            Assert.Equal("vortex", Assert.Single(world.Live.Values).Asset);

            var round = CaorenCupVisualEffects.BeginRound("chaos");
            Assert.Empty(world.Live);
            Assert.Empty(shown[owner.Slot]);
            random.Pulse("quick_scrape", "up", now + .5f, owner, VisualAudience.Affected);
            Assert.Empty(shown[owner.Slot]);

            var chaos = new ChaosVisualRound(round, () => now, () => [owner, opponent],
                e => CaorenCupVisualEffects.Emit(e));
            var clock = new VisualEffect("chaos", round, "H18", "next_damage", "clock",
                VisualPhase.Start, VisualAudience.Self, 18, Value: -15);
            chaos.Accept(clock);
            Assert.Empty(shown[owner.Slot]);
            chaos.Reveal();
            Assert.Equal("下次扣血", Assert.Single(shown[opponent.Slot]));
            now = 18;
            fx.Tick();
            chaos.Accept(clock with { State = "next_heal", Value = 15, ExpiresAt = 26 });
            Assert.Equal("下次回血", Assert.Single(shown[owner.Slot]));
            chaos.Close();
            Assert.Empty(shown[owner.Slot]);
            Assert.Empty(shown[opponent.Slot]);
        }
        finally
        {
            CaorenCupVisualEffects.HudChanged -= Paint;
            CaorenCupVisualEffects.Withdraw(fx);
            fx.Reset();
        }
    }
}
