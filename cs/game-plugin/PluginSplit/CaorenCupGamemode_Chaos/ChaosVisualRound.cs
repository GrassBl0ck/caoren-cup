using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using BindVisuals = System.Func<long, System.Collections.Generic.IReadOnlyDictionary<string, string>, System.Action<CaorenCup.Contracts.VisualEffect>, System.Action>;

namespace CaorenCup.Gamemodes.Chaos;

// One session per actual round, including rounds that keep the same draw.
// Never replay a transient hit or movement that happened while the reel was rolling.
internal sealed class ChaosVisualRound(long round, Func<float> now, Func<IEnumerable<VisualPlayer>> viewers,
    Action<VisualEffect> emit)
{
    private readonly Dictionary<string, VisualEffect> _clocks = [];
    private readonly Dictionary<(string, string, VisualPlayer?, VisualChannel), VisualEffect> _pending = [];
    private readonly Dictionary<(string Key, int Slot), VisualEffect> _shown = [];
    private int _sequence;
    private Action? _detach;
    private bool _revealed;
    private bool _closed;

    internal static ChaosVisualRound? Begin(IReadOnlyList<ChaosRule> group, bool revealed)
    {
        if (group.Count == 0) return null;
        var generation = CaorenCupVisualEffects.BeginRound("chaos");
        if (generation == 0) return null;
        var session = new ChaosVisualRound(generation, () => Server.CurrentTime,
            () => Utilities.GetPlayers().Where(Playing).Select(VisualPlayer.From),
            effect => CaorenCupVisualEffects.Emit(effect));
        try
        {
            session.Configure(group);
            var owner = CaorenCupModuleRegistry.Snapshot().FirstOrDefault(m => m.Key == "DoubleJumpFeature")?.Owner;
            if (owner is IServiceProvider provider && provider.GetService(typeof(BindVisuals)) is BindVisuals bind)
                session._detach = bind(generation, Sources(group), session.Accept);
        }
        catch (Exception ex) { Log(ex); }
        if (revealed) session.Reveal();
        return session;
    }

    private static bool Playing(CCSPlayerController p) =>
        p is { IsValid: true, IsHLTV: false, PawnIsAlive: true, TeamNum: 2 or 3 };

    private static void Log(Exception ex) => Console.Error.WriteLine("[草台杯] 轮盘特效：" + ex.Message);

    internal static Dictionary<string, string> Sources(IReadOnlyList<ChaosRule> group)
    {
        var rules = new Dictionary<string, string>();
        foreach (var rule in group)
        {
            var source = rule.Id switch
            {
                "M18" => "pop",
                "M20" => "classic",
                "H05" or "H14" => "lastlife",
                "H07" => "revive",
                "H08" => "ramp",
                "H13" or "H16" => "pulse",
                "E06" or "E07" or "E08" => "shot",
                "G03" or "G04" or "G10" => "smoke",
                _ => null
            };
            if (source != null && rule.Effects.Concat(rule.Cycle.SelectMany(c => c.OnElapsed)).Any(e => e.Kind == source))
                rules[source] = rule.Id;
        }
        return rules;
    }

    internal void Configure(IReadOnlyList<ChaosRule> group)
    {
        foreach (var rule in group)
        {
            if (rule.Id == "W05") Clock(rule.Id, "head_only", float.MaxValue);
            if (rule.Id == "W06") Clock(rule.Id, "legs_only", float.MaxValue);
            if (rule.Id == "W16" && rule.Effects.FirstOrDefault(e => e.Kind == "cvar") is { } scale &&
                scale.Values.TryGetValue("mp_damage_scale_ct_body", out var multiplier))
            {
                Clock(rule.Id, "body", float.MaxValue, (float)multiplier);
            }
        }
    }

    internal static string Warning(ChaosRule rule, int stage)
    {
        // A pulse settles when the current phase expires, before the next phase starts.
        if (rule.Id == "H18" && rule.Cycle[stage].OnElapsed.FirstOrDefault(e => e.Kind == "pulseStep")
                is { } pulse && pulse.Values.TryGetValue("hp", out var hp) && hp != 0)
            return (hp < 0 ? "扣 " : "回 ") + Math.Abs(hp) + " HP";
        return rule.Cycle[(stage + 1) % rule.Cycle.Length].Label;
    }

    internal void Stage(ChaosRule rule, int stage, float end)
    {
        try
        {
            var current = rule.Cycle[stage];
            switch (rule.Id)
            {
                case "M24": Clock(rule.Id, "phase", end, (float)current.Effects[0].Values["sv_gravity"], stage + 1); break;
                case "W18": Clock(rule.Id, "phase", end, (float)current.Effects[0].Values["fire"], stage + 1); break;
                case "T08": Clock(rule.Id, "phase", end, 1 - (float)current.Effects[0].Values["sv_disable_radar"], stage + 1); break;
                case "H18":
                    var hp = (float)current.OnElapsed[0].Values["hp"];
                    Clock(rule.Id, hp > 0 ? "next_heal" : "next_damage", end, hp, stage + 1);
                    break;
            }
        }
        catch (Exception ex) { Log(ex); }
    }

    private void Clock(string key, string state, float end, float value = 0, int level = 0) =>
        Accept(new("chaos", round, key, state, "clock", VisualPhase.Start, VisualAudience.Self, end,
            Value: value, Level: level));

    internal void Accept(VisualEffect effect)
    {
        if (_closed || effect.Round != round || effect.Mode != "chaos") return;
        try
        {
            if (effect.Player == null && effect.Channel == VisualChannel.Hud)
            {
                _clocks[effect.Key] = effect;
                if (_revealed)
                    foreach (var viewer in viewers()) ShowClock(effect, viewer);
                return;
            }
            if (_revealed) { emit(effect); return; }
            var id = (effect.Key, effect.Instance, effect.Player, effect.Channel);
            if (effect.Phase == VisualPhase.End) _pending.Remove(id);
            else if (effect.Phase != VisualPhase.Pulse) _pending[id] = effect;
        }
        catch (Exception ex) { Log(ex); }
    }

    internal void Reveal()
    {
        if (_closed || _revealed) return;
        _revealed = true;
        try
        {
            foreach (var viewer in viewers()) ShowClocks(viewer);
            foreach (var effect in _pending.Values)
                if (effect.ExpiresAt > now()) emit(effect);
        }
        catch (Exception ex) { Log(ex); }
        finally { _pending.Clear(); }
    }

    internal void ShowClocks(VisualPlayer viewer)
    {
        if (!_revealed || _closed) return;
        foreach (var effect in _clocks.Values)
            if (effect.ExpiresAt > now()) ShowClock(effect, viewer);
    }

    private void ShowClock(VisualEffect template, VisualPlayer viewer)
    {
        // The dispatcher may already have expired the old beat this tick. Once
        // retired its instance cannot be refreshed, even on the same pawn.
        var id = (template.Key, viewer.Slot);
        if (_shown.TryGetValue(id, out var previous) && previous.ExpiresAt > now())
            emit(previous with { Phase = VisualPhase.End });
        var current = template with { Instance = $"clock:{++_sequence}", Player = viewer };
        _shown[id] = current;
        emit(current);
    }

    internal void Spawn(CCSPlayerController? player)
    {
        if (!_revealed || _closed || _clocks.Count == 0) return;
        try
        {
            if (player != null && Playing(player)) ShowClocks(VisualPlayer.From(player));
        }
        catch (Exception ex) { Log(ex); }
    }

    internal void Close()
    {
        if (_closed) return;
        _closed = true;
        _pending.Clear();
        _clocks.Clear();
        _shown.Clear();
        try { _detach?.Invoke(); }
        catch (Exception ex) { Log(ex); }
        CaorenCupVisualEffects.EndRound("chaos", round);
    }
}
