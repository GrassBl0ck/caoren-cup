using CaorenCup.Contracts;

namespace CaorenCup.Gamemodes.Random;

// One instance per real object (including handle serial), card and channel.
// The source round is independent of the scoreboard: a restart can reuse round 1.
internal sealed class RandomVisualSession(Func<VisualEffect, bool> emit)
{
    internal const string Mode = "random";
    private readonly Dictionary<(uint Raw, string Key, VisualChannel Channel, int Part), VisualEffect> _active = [];
    private long _sequence;
    public long Round { get; private set; }

    public void Reset(long round)
    {
        _active.Clear();
        Round = round;
    }

    public void End(uint raw, string key)
    {
        End(raw, key, VisualChannel.Hud);
        End(raw, key, VisualChannel.World);
    }

    public void End(uint raw, string key, VisualChannel channel)
    {
        EndPart(raw, key, channel, 0);
        if (channel == VisualChannel.World && key == ReferenceBuffs.EarthWall)
        {
            EndPart(raw, key, channel, 1);
            EndPart(raw, key, channel, 2);
        }
    }

    private void EndPart(uint raw, string key, VisualChannel channel, int part)
    {
        if (_active.Remove((raw, key, channel, part), out var previous))
            emit(previous with { Phase = VisualPhase.End });
    }

    public void Forget(uint raw)
    {
        foreach (var id in _active.Keys)
            if (id.Raw == raw) End(raw, id.Key, id.Channel);
    }

    public void ClearPlayer(uint controller)
    {
        foreach (var (id, item) in _active)
            if (item.Player?.Controller == controller) End(id.Raw, id.Key, id.Channel);
    }

    public void Expire(float now)
    {
        foreach (var (id, item) in _active)
            if (item.ExpiresAt <= now) End(id.Raw, id.Key, id.Channel);
    }

    public void Track(uint raw, string key, string state, float until, VisualPlayer? player,
        VisualChannel channel = VisualChannel.Hud, int level = 1, float value = 0, bool critical = false,
        VisualPoint? position = null, VisualPoint? direction = null, int part = 0)
    {
        if (Round == 0 || raw == 0) return;
        var id = (raw, key, channel, part);
        _active.TryGetValue(id, out var previous);
        if (previous != null && previous.Player != player)
        {
            EndPart(raw, key, channel, part);
            previous = null;
        }
        if (previous != null && previous.State == state && previous.ExpiresAt == until &&
            previous.Level == level && previous.Value == value && previous.Position == position &&
            previous.Direction == direction && previous.Critical == critical) return;

        var world = channel == VisualChannel.World;
        var item = new VisualEffect(Mode, Round, key, state, previous?.Instance ?? $"r:{raw}:{++_sequence}",
            previous == null ? VisualPhase.Start : VisualPhase.Refresh,
            world ? VisualAudience.Scene : VisualAudience.Self, until, player, channel,
            world && position == null ? raw : 0, position, direction, value, level,
            PublicWorld: world && player == null, Critical: critical);
        _active[id] = item;
        emit(item);
    }

    public void Pulse(string key, string state, float until, VisualPlayer? player, VisualAudience audience,
        int level = 1, float value = 0, uint entity = 0, VisualPoint? position = null,
        VisualPoint? direction = null, bool critical = false, bool visibilityConfirmed = false)
    {
        if (Round == 0 || (audience == VisualAudience.Attacker && !visibilityConfirmed)) return;
        var scene = audience == VisualAudience.Scene;
        emit(new(Mode, Round, key, state, $"p:{++_sequence}", VisualPhase.Pulse, audience, until,
            player, scene ? VisualChannel.World : VisualChannel.Hud, entity, position, direction, value, level,
            PublicWorld: scene && player == null, VisibilityConfirmed: visibilityConfirmed,
            Critical: critical));
    }
}
