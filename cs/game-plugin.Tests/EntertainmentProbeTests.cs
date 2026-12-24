using System.Numerics;
using CaorenCup.Contracts;
using CaorenCup.Features.InGameMenu;
using CaorenCup.Gamemodes.Chaos;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

// Engine-independent probes. These callbacks stand in for the native win panel,
// the map trace and per-client entity transmission; none is a client screenshot.
public sealed class EntertainmentProbeTests
{
    private sealed class ResultScreen
    {
        private readonly HudInspection _input = new();
        private bool _finished, _native, _stopped;
        public bool Visible => _finished && !_native && !_stopped;
        public int Captures { get; private set; }
        public int Releases { get; private set; }
        public void Finish() => _finished = true;
        public void Inspect()
        {
            if (Visible) _input.Begin(() => Captures++);
        }
        public void NativeChanged(bool visible)
        {
            _native = visible;
            if (visible) Release();
        }
        public void Release() => _input.Release(() => Releases++);
        public void Stop()
        {
            _stopped = true;
            Release();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Native_panel_wins_both_event_orders_and_cannot_reclaim_input_after_stop(bool nativeFirst)
    {
        var screen = new ResultScreen();
        if (nativeFirst) screen.NativeChanged(true);
        screen.Finish();
        screen.Inspect();
        screen.NativeChanged(true);
        Assert.False(screen.Visible);
        Assert.Equal(screen.Captures, screen.Releases);
        screen.NativeChanged(false);
        Assert.True(screen.Visible);
        int before = screen.Captures;
        screen.Inspect();
        screen.Inspect();
        Assert.Equal(before + 1, screen.Captures);
        screen.Stop();
        screen.Release();
        screen.NativeChanged(false);
        screen.Inspect();
        Assert.False(screen.Visible);
        Assert.Equal(screen.Captures, screen.Releases);
    }

    private readonly record struct Segment(Vector3 From, Vector3 To, int Bounce);

    // Two parallel walls, a finite travel budget and no per-frame position integration.
    private static IEnumerable<Segment> Corridor(float width, Vector3 origin, Vector3 direction)
    {
        float remaining = 800;
        direction = Vector3.Normalize(direction);
        for (int bounce = 0; bounce <= 3 && remaining > 0; bounce++)
        {
            float wall = direction.X > 0 ? width : 0;
            float travel = direction.X == 0 ? remaining : Math.Min(remaining, (wall - origin.X) / direction.X);
            var end = origin + direction * travel;
            yield return new(origin, end, bounce);
            remaining -= travel;
            origin = end;
            direction = Vector3.Reflect(direction, Vector3.UnitX);
        }
    }

    [Fact]
    public void F32_one_path_supplies_visible_segments_hits_and_rebound_credit()
    {
        var visuals = new List<VisualEffect>();
        var round = new ChaosVisualRound(7, () => 0, () => [], visuals.Add);
        round.Reveal();
        var hits = new Dictionary<int, int>();
        // Player 1 sits on a reflection point. Player 2 is crossed repeatedly.
        Vector3[] enemies = [new(200, 0, 0), new(150, 0, 0), new(20, 0, 0), new(20, 50, 0)];
        foreach (var part in Corridor(200, new(100, 0, 0), Vector3.UnitX))
        {
            var delta = part.To - part.From;
            round.Accept(new("chaos", 7, "F32", "gold", $"wave:{part.Bounce}", VisualPhase.Pulse,
                VisualAudience.Scene, 1, Channel: VisualChannel.World, Position: Point(part.From),
                Direction: Point(delta), Value: 100, Level: part.Bounce));
            for (int i = 0; i < enemies.Length; i++)
            {
                var t = Math.Clamp(Vector3.Dot(enemies[i] - part.From, delta) / delta.LengthSquared(), 0, 1);
                if (Vector3.DistanceSquared(enemies[i], part.From + delta * t) < .01f)
                    hits.TryAdd(i, part.Bounce);
            }
        }
        Assert.Equal(new[] { 100f, 200f, 0f, 200f }, visuals.Select(v => v.Position!.Value.X));
        Assert.Equal(new[] { 100f, -200f, 200f, -200f }, visuals.Select(v => v.Direction!.Value.X));
        Assert.Equal(new[] { 0, 0, 1 }, hits.Values);
        Assert.Equal(20, hits.Values.Count(bounce => bounce > 0) * 20);
        Assert.Equal(800, Corridor(900, Vector3.Zero, Vector3.UnitX).Single().To.X);
        round.Close();
        round.Accept(visuals[0]);
        Assert.Equal(4, visuals.Count);

        static VisualPoint Point(Vector3 v) => new(v.X, v.Y, v.Z);
    }

    private sealed record Part(uint Handle, uint Parent, string Kind);

    private static IEnumerable<Part> Snapshot(IEnumerable<Part> parts, uint pawn, int team, bool hunting)
    {
        if (!CarnivalRules.HideFrom(hunting, 2, team)) return parts;
        // Body and carried equipment use the existing world-render path.
        // Outline, radar and independently spawned effects also need a recipient filter.
        var hidden = new HashSet<uint> { pawn };
        bool changed;
        do
        {
            changed = false;
            foreach (var part in parts)
                if (hidden.Contains(part.Parent)) changed |= hidden.Add(part.Handle);
        } while (changed);
        return parts.Where(part => !hidden.Contains(part.Handle));
    }

    [Fact]
    public void F31_rendering_the_body_alone_leaves_tracking_and_nested_effects()
    {
        const uint pawn = 11;
        Part[] parts = [new(13, 12, "muzzle"), new(12, pawn, "weapon_ak47"), new(pawn, 0, "player"),
            new(14, pawn, "outline"), new(15, pawn, "shadow"), new(16, pawn, "radar"),
            new(17, pawn, "backpack"), new(18, pawn, "hit"), new(19, 0, "frozen_echo")];
        Assert.Equal(RenderMode_t.kRenderNone, ChaosPlugin.CloakMode("weapon_ak47", world: true));
        Assert.Equal(new[] { "frozen_echo" }, Snapshot(parts, pawn, 3, true).Select(p => p.Kind));
        Assert.Equal(parts, Snapshot(parts, pawn, 2, true));
        Assert.Equal(parts, Snapshot(parts, pawn, 3, false));
        // The old weapon has been picked up by another player; its replacement stays hidden.
        parts[1] = parts[1] with { Parent = 99 };
        var changed = parts.Append(new(20, pawn, "weapon_deagle"));
        Assert.Equal(new[] { "muzzle", "weapon_ak47", "frozen_echo" },
            Snapshot(changed, pawn, 3, true).Select(p => p.Kind));
    }
}
