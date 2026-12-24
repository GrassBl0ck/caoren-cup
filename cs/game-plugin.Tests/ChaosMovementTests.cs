using System.Numerics;
using CaorenCup.Gamemodes.Chaos;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class ChaosMovementTests
{
    private static BladeWall Corridor(Vector3 from, Vector3 to)
    {
        if (to.X < 0) return new(-from.X / (to.X - from.X), Vector3.UnitX);
        if (to.X > 200) return new((200 - from.X) / (to.X - from.X), -Vector3.UnitX);
        return new(1, default);
    }

    private static BladeTarget Box(uint pawn, float x) => new(pawn, new(x - 1, -1, -1), new(x + 1, 1, 1));

    [Fact]
    public void Ninja_draw_to_reflected_kill_has_a_single_shared_hit_and_independent_team_score()
    {
        var draft = new ChaosDraft(new(), new Random(32));
        var env = new DrawConditions(true, true, true, true, true, true, true, true, true);
        var pick = draft.Exact("F32", ["H01", "H05"], env)!;
        var rules = ChaosRules.Current;
        var draw = new RevealDraw([ChaosPlugin.Card(pick.Game),
            .. pick.Items.Select(id => ChaosPlugin.Card(rules.Modifiers.Single(m => m.Id == id)))], [], new Random(32));
        Assert.Equal(["弹力忍者", "击杀续杯", "最后一线"], draw.Results.Select(r => r.Title));
        draft.Commit(pick, 1, env);
        var charge = new NinjaCharge();
        var incoming = Vector3.UnitX * 500;
        Assert.Equal(-600f, charge.Bounce(incoming, -Vector3.UnitX, 0)!.Value.X);
        Assert.Null(charge.Bounce(incoming, -Vector3.UnitX, .1));
        Assert.Null(charge.Bounce(incoming, Vector3.UnitZ, .2));
        Assert.Null(charge.Bounce(incoming, Vector3.UnitX, .2));
        charge.Bounce(incoming, -Vector3.UnitX, .2);
        Assert.Equal(-800f, charge.Bounce(incoming * 2, -Vector3.UnitX, .4)!.Value.X);
        var shot = charge.Release(.5)!.Value;
        Assert.Equal((3, 100), shot);
        Assert.Equal(0, charge.Level);
        Assert.Null(charge.Release(1.29));

        var wave = new BladeFlight(new(100, 0, 0), Vector3.UnitX, 800, shot.Charge == 3);
        var segments = new List<BladeSegment>();
        var hits = new List<BladeHit>();
        wave.Advance(BladeFlight.Speed * .5f, Corridor, [Box(1, 140), Box(2, 50), Box(3, 220)], segments.Add, hits.Add);
        Assert.True(wave.Done);
        Assert.Equal([0, 1, 2, 3], segments.Select(s => s.Bounce));
        Assert.Equal([200f, 0f, 200f, 0f], segments.Select(s => MathF.Round(s.To.X, 3)));
        Assert.Equal([(1u, 0), (2u, 1)], hits.Select(h => (h.Pawn, h.Bounce)));
        Assert.Equal(54, hits[1].Position.X);

        var score = new ArenaScore(pick.Number);
        var honor = new RoundHonor(pick.Game.Win, pick.Number);
        var attacker = honor.Get("a", "玩家", 2);
        honor.Get("b", "敌方", 3).Kills = 8;
        // Only the second target has already spent 最后一线 and actually dies.
        var death = score.Death(hits[1].Pawn, 3, 2, false, false, true, false, false, false);
        Assert.True(death.NewDeath);
        Assert.False(death.Award);
        attacker.Kills++;
        honor.Bonus(attacker, 20, "反弹剑气击杀");
        Assert.False(score.Finish(89.99));
        Assert.True(score.Finish(90));
        Assert.Equal(1, score.Terrorists);
        Assert.Equal(2, score.Winner);
        Assert.Equal(120, honor.Score(attacker));
        Assert.Same(attacker, honor.Finish(score.Winner!.Value, new Random()));
        honor.Bonus(attacker, 20, "重复");
        Assert.Equal(120, honor.Score(attacker));
        Assert.Null(honor.Finish(2, new Random()));
        Assert.NotEqual("F32", draft.Next(env)!.Game.Id);
    }

    [Fact]
    public void Flight_speed_is_frame_independent_and_ordinary_blades_stop_at_first_contact()
    {
        var wave = new BladeFlight(new(100, 0, 0), Vector3.UnitX, 800, false);
        var parts = new List<BladeSegment>();
        var hits = new List<BladeHit>();
        BladeTarget[] targets = [Box(1, 180), Box(2, 150)];
        wave.Advance(BladeFlight.Speed * .025f, Corridor, targets, parts.Add, hits.Add);
        Assert.False(wave.Done);
        Assert.Equal(140, Assert.Single(parts).To.X);
        wave.Advance(80, Corridor, targets, parts.Add, hits.Add);
        Assert.Equal(2u, Assert.Single(hits).Pawn);
        Assert.Equal(hits[0].Position, parts[^1].To);
        Assert.True(wave.Done);
        var shortWave = new BladeFlight(new(100, 0, 0), Vector3.UnitX, 300, false);
        shortWave.Advance(300, Corridor, [Box(3, 240)], parts.Add, hits.Add);
        Assert.True(shortWave.Done);
        Assert.Single(hits);
        Assert.Equal(200, parts[^1].To.X);
    }

    [Theory]
    [InlineData(0, 25)]
    [InlineData(1, 45)]
    [InlineData(2, 70)]
    [InlineData(3, 100)]
    [InlineData(4, 100)]
    public void Charging_only_expires_after_three_continuous_seconds_on_ground(int bounces, int damage)
    {
        var charge = new NinjaCharge();
        for (int i = 0; i < bounces; i++) charge.Bounce(Vector3.UnitX * 180, -Vector3.UnitX, i);
        charge.Ground(4, true);
        charge.Ground(6, false);
        charge.Ground(7, true);
        charge.Ground(10, true);
        Assert.Equal(damage, charge.Release(10)!.Value.Damage);
        charge.Bounce(Vector3.UnitX * 180, -Vector3.UnitX, 11);
        charge.Ground(11, false);
        charge.Ground(12, true);
        charge.Ground(15.01, true);
        Assert.Equal(0, charge.Level);
    }

    [Fact]
    public void Platform_requires_a_real_ledge_or_box_and_hunt_does_not_follow_the_lava_clock()
    {
        Assert.True(MovementRound.SafePlatform(true, .9f, 12));
        Assert.True(MovementRound.SafePlatform(false, 1, 48));
        Assert.False(MovementRound.SafePlatform(false, 1, 47.99f));
        Assert.False(MovementRound.SafePlatform(false, .9f, 60));
        Assert.False(MovementRound.Erupting(5));
        Assert.True(MovementRound.Erupting(12));
        Assert.False(MovementRound.Erupting(18));
        Assert.True(MovementRound.Erupting(24));
        Assert.False(MovementRound.Hunting(5.99));
        Assert.True(MovementRound.Hunting(6));
        Assert.False(MovementRound.Hunting(12));
        Assert.Equal(60, MovementRound.ConvertHealth(15, 75, 300));
        Assert.Equal(1, MovementRound.ConvertHealth(1, 300, 75));
    }

    [Fact]
    public void Ice_assist_excludes_finisher_and_only_counts_damage_since_last_thaw()
    {
        var honor = new RoundHonor("freeze", 7);
        var a = honor.Get("a", "A", 2);
        var b = honor.Get("b", "B", 2);
        var c = honor.Get("c", "C", 2);
        honor.Hit(a, "a", 4, 15);
        honor.Hit(a, "a", 4, 20);
        honor.Hit(b, "b", 4, 30);
        honor.Hit(c, "c", 4, 60);
        honor.CreditFreezeAssist(4, c, 2);
        honor.CreditFreezeAssist(4, c, 2);
        Assert.Equal((1, 0, 0), (a.Assists, b.Assists, c.Assists));
        Assert.Equal(40, honor.Score(a));
        honor.Hit(a, "a", 4, 10);
        honor.Hit(b, "b", 4, 10);
        honor.CreditFreezeAssist(4, c, 2);
        Assert.Equal((1, 1, 0), (a.Assists, b.Assists, c.Assists));
        honor.Hit(a, "a", 4, 20);
        honor.Leave("a", 1);
        honor.Hit(b, "b", 4, 10);
        honor.Get("b", "B", 3);
        honor.CreditFreezeAssist(4, c, 2);
        Assert.Equal((1, 1, 0), (a.Assists, b.Assists, c.Assists));
    }

    [Fact]
    public void Star_caps_each_enemy_life_and_special_points_and_prefers_objectives_on_ties()
    {
        var honor = new RoundHonor("bomb", 25);
        var a = honor.Get("a", "A", 2);
        var b = honor.Get("b", "B", 3);
        honor.Hit(a, "a", 1, 150);
        honor.Hit(a, "a", 1, 150);
        honor.Hit(a, "a", 2, 50);
        Assert.Equal(250, a.Damage);
        for (int i = 0; i < 7; i++) honor.Bonus(a, 30, "排除假包");
        b.Kills = 2;
        Assert.Equal(200, honor.Score(a));
        Assert.Equal(honor.Score(a), honor.Score(b));
        Assert.Same(a, honor.Finish(0, new Random(29)));
        var empty = new RoundHonor("points", 42);
        empty.Get("a", "A", 2).Net = -1;
        Assert.Null(empty.Finish(2, new Random(29)));
    }
}
