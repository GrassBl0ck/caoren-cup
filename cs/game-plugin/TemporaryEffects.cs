using CaorenCup.Features;
using CaorenCup.Contracts;
using BindVisuals = System.Func<long, System.Collections.Generic.IReadOnlyDictionary<string, string>, System.Action<CaorenCup.Contracts.VisualEffect>, System.Action>;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;

namespace CaorenCup;

// Discovered through the EXISTING module registry (module.Owner as IServiceProvider).
// A successful non-probe returns an idempotent undo. No settings file is used as a scratch pad.
public sealed partial class CaorenCupPlugin
{
    internal delegate Action? TempApply(IReadOnlyDictionary<string, decimal> values, bool probe);
    private readonly Dictionary<string, Action> _temporary = [];
    private bool _changingTemporaryEffect;
    // Probe-only values are never attached to a feature. Avoid constructing the
    // entire plugin configuration for each of the hundred cards on every draw.
    private readonly CaorenCupConfig _probeSettings = new();
    private static readonly Action Available = () => { };
    internal TemporaryVisuals? Visuals { get; private set; }
    internal FriendlyFireSettings? RoundMedic { get; private set; }

    private Action Observe(long round, IReadOnlyDictionary<string, string> rules, Action<VisualEffect> send)
    {
        var session = new TemporaryVisuals(round, rules, send);
        Visuals = session;
        return () => { if (ReferenceEquals(Visuals, session)) Visuals = null; };
    }

    // A null player marks the single handoff; a non-null player has just received a fresh inventory.
    private void ResetChaosLife(CCSPlayerController? player)
    {
        if (player==null && _temporary.ContainsKey("lastlife"))
            _features.OfType<LhImmFeature>().Single().ResetChaosLife();
        if (player!=null && _temporary.ContainsKey("death"))
            _features.OfType<OneHpFeature>().Single().ResetChaosLife(player);
        if (_temporary.ContainsKey("shot")) ClassicPresets.ResetChaosShot(player);
    }

    public object? GetService(Type type) => type == typeof(Action<CCSPlayerController>) ? (Action<CCSPlayerController?>)ResetChaosLife
        : type == typeof(BindVisuals) ? (BindVisuals)Observe
        : type == typeof(Func<string,IReadOnlyDictionary<string,decimal>,bool,Action?>)
        ? (Func<string,IReadOnlyDictionary<string,decimal>,bool,Action?>)Temporary : null;

    private Action? Temporary(string kind, IReadOnlyDictionary<string,decimal> v, bool probe)
    {
        // Share the normal friendly-fire lock and /ffire guard, not the administrator's settings.
        bool roundMedic = kind == "friendly:H11";
        if (roundMedic) kind = "friendly";
        bool managedDecoy = kind == "classic:G13";
        if (managedDecoy) kind = "classic";
        if (_temporary.ContainsKey(kind)) return probe ? Available : null;
        var temp = probe ? _probeSettings : new CaorenCupConfig();
        float F(string k) => (float)v[k];
        int I(string k) => (int)v[k];
        Action? Bind<T>(bool baselineEnabled) where T : ICaorenFeature
        {
            if (_features.OfType<T>().SingleOrDefault() is not {} feature) return null;
            if (probe) return Available;
            var original = Config;
            void Restore()
            {
                try { feature.SetEnabled(false); }
                finally
                {
                    feature.OnConfigParsed(original);
                    if (baselineEnabled) feature.SetEnabled(true);
                }
            }
            feature.OnConfigParsed(temp);
            try
            {
                if (baselineEnabled) feature.SetEnabled(false);
                feature.SetEnabled(true);
                return Restore;
            }
            catch
            {
                Restore();
                throw;
            }
        }
        _changingTemporaryEffect = true;
        Action? undo;
        try {
            switch (kind) {
                case "jump":
                    temp.DoubleJump.MaxJumps=I("count"); temp.DoubleJump.Velocity=F("push"); temp.DoubleJump.AllowInstantJump=I("ascending")==1;
                    undo=Bind<DoubleJumpFeature>(Config.DoubleJump.Enabled); break;
                case "push":
                    temp.Kb.Horizontal=F("horizontal"); temp.Kb.Vertical=F("vertical"); temp.Kb.Multiplier=1; temp.Kb.Friendly=false;
                    undo=Bind<KbFeature>(Config.Kb.Enabled); break;
                case "ammo":
                    temp.Ammo.BulletChance=F("bullets"); temp.Ammo.GrenadeChance=0;
                    undo=Bind<AmmoFeature>(Config.Ammo.Enabled); break;
                case "kill":
                    temp.KillHeal.TargetMode=0; temp.KillHeal.HealAmount=I("hp");
                    undo=Bind<KillHealFeature>(Config.KillHeal.Enabled); break;
                case "pulse":
                    temp.Bleed.Interval=F("seconds"); temp.Bleed.Amount=I("hp");
                    undo=Bind<BleedFeature>(Config.Bleed.Enabled); break;
                case "damage":
                    temp.Damage.Multiplier=F("scale"); temp.Damage.Cap=I("cap"); temp.Damage.CapWindow=F("window");
                    undo=Bind<DamageFeature>(Config.Damage.Enabled);
                    if (!probe && undo != null)
                    {
                        var restore = undo;
                        var damage = _features.OfType<DamageFeature>().Single();
                        damage.ChaosWindow = true;
                        undo = () => { try { restore(); } finally { damage.ChaosWindow = false; } };
                    }
                    break;
                case "fire":
                    temp.FireHeal.Scale=F("scale"); undo=Bind<FireHealFeature>(Config.FireHeal.Enabled); break;
                case "smoke":
                    temp.Smoke.Duration=F("seconds"); temp.Smoke.HealthChangePerSecond=I("hp"); undo=Bind<SmokeFeature>(Config.Smoke.Enabled); break;
                case "ramp":
                    temp.IncDmg.Rate=F("rate"); undo=Bind<IncDmgFeature>(Config.IncDmg.Enabled); break;
                case "death":
                    temp.OneHp.Mode=2; temp.OneHp.Arg1=I("damage"); temp.OneHp.Arg2=F("radius");
                    undo=Bind<OneHpFeature>(Config.OneHp.Enabled); break;
                case "aura":
                    temp.Aura.AllowKb=false; temp.Aura.DecayRate=F("decay"); temp.Aura.MinDamage=I("minimum"); undo=Bind<BladeAuraFeature>(Config.Aura.Enabled); break;
                case "friendly":
                    temp.FriendlyFire.Multiplier = F("scale");
                    temp.FriendlyFire.AllowKill = false;
                    undo = Bind<FriendlyFireFeature>(Config.FriendlyFire.Enabled);
                    if (roundMedic && !probe && undo != null)
                        RoundMedic = temp.FriendlyFire;
                    break;
                case "esp":
                    temp.Esp.MaxRange=I("range"); temp.Esp.Mode=I("aim"); undo=Bind<EspFeature>(Config.Esp.Enabled); break;
                case "quiz":
                    temp.BombQuiz.QuizType=I("type"); temp.BombQuiz.OverrideTime=F("seconds"); temp.BombQuiz.CtDelay=0; undo=Bind<BombQuizFeature>(Config.BombQuiz.Enabled); break;
                case "cash":
                    temp.Money.Multiplier=F("scale"); temp.Money.EnableRoundBonus=false;
                    undo=Bind<MoneyFeature>(Config.Money.Enabled);
                    if(!probe && undo!=null) {
                        var clear=undo; var money=_features.OfType<MoneyFeature>().Single(); money.BeginLedger();
                        undo=()=>{try{money.EndLedger();}finally{clear();}};
                    }
                    break;
                case "revive":
                    temp.OneHp.Mode=1; temp.OneHp.Arg1=1; temp.OneHp.Arg2=F("wait"); temp.OneHp.Arg3=I("hp"); temp.OneHp.Arg4=0;
                    undo=Bind<OneHpFeature>(Config.OneHp.Enabled);
                    if(!probe && undo!=null) {
                        var clear=undo; var one=_features.OfType<OneHpFeature>().Single(); one.BeginKit();
                        undo=()=>{try{one.EndKit();}finally{clear();}};
                    }
                    break;
                case "armor": undo=_features.OfType<ArmorFeature>().Single().Temporary(v,probe); break;
                case "head": undo=_features.OfType<HeadSizeFeature>().Single().Temporary(v,probe); break;
                case "bodycycle": undo=_features.OfType<FriendsVineFeature>().Single().Temporary(v,probe); break;
                case "pulseStep":
                    if(!probe) _features.OfType<BleedFeature>().Single().ApplyOnce(I("hp"));
                    return Available;
                case "pop":
                    temp.Kb.Horizontal=F("horizontal"); temp.Kb.Vertical=F("vertical"); temp.Kb.Multiplier=1; temp.Kb.Friendly=false;
                    undo=Bind<KbFeature>(Config.Kb.Enabled);
                    if(!probe && undo!=null) {
                        var restoreKb=undo; var kb=_features.OfType<KbFeature>().Single(); kb.Cooldown(F("cooldown"));
                        undo=()=>{try{restoreKb();}finally{kb.Cooldown(0.05f);}};
                    }
                    break;
                case "speed": undo=_features.OfType<WeaponSpeedFeature>().Single().Temporary(v,probe); break;
                case "accuracy": undo=_features.OfType<AccuracyFeature>().Single().Temporary(v,probe); break;
                case "lastlife": undo=_features.OfType<LhImmFeature>().Single().Temporary(v,probe); break;
                case "classic": undo=ClassicPresets.TemporaryRule(I("id"),probe,managedDecoy); break;
                case "shot": undo=ClassicPresets.TemporaryShots(I("kind"),probe); break;
                default: return null;
            }
        } finally { _changingTemporaryEffect = false; }
        if (undo == null || probe) return undo;
        bool closed=false;
        void Release()
        {
            if (closed) return;
            _changingTemporaryEffect=true;
            try {
                undo();
                if (roundMedic) RoundMedic = null;
                closed=true;
                _temporary.Remove(kind);
            }
            finally { _changingTemporaryEffect=false; }
        }
        _temporary.Add(kind, Release);
        return Release;
    }

    // Called only at the commit point of a validated, authorized command.
    // The old group's undo closure becomes a no-op, so the edit survives cleanup.
    internal void TakeOverTemporary(string kind)
    {
        if (_temporary.TryGetValue(kind, out var release)) release();
        if (CaorenCupGameModeRegistry.Find("chaos") is IServiceProvider chaos &&
            chaos.GetService(typeof(Action<string>)) is Action<string> notify) notify(kind);
    }

    private void ReleaseTemporaryEffects()
    {
        Visuals = null;
        foreach (var release in _temporary.Values.Reverse().ToArray()) release();
    }
}

// Only a successfully applied Chaos group attaches this observer. Delayed callbacks
// capture the observer, never look up a later round at the time they fire.
internal sealed class TemporaryVisuals(long round, IReadOnlyDictionary<string, string> rules, Action<VisualEffect> send)
{
    private int _sequence;
    internal long Generation => round;
    internal string? Rule(string kind) => rules.GetValueOrDefault(kind);

    internal void SmokeContact(CCSPlayerController player, int delta)
    {
        if (Rule("smoke") is not { } key || delta == 0) return;
        try
        {
            var state = delta > 0 ? "heal" : "damage";
            send(new("chaos", round, key, state, state, VisualPhase.Pulse,
                VisualAudience.Affected, Server.CurrentTime + .65f, VisualPlayer.From(player)));
        }
        catch (Exception) { /* An invalidated handle must not interrupt smoke settlement. */ }
    }

    internal void KnockUp(CCSPlayerController player)
    {
        if (Rule("pop") != "M18") return;
        try
        {
            var now = Server.CurrentTime;
            var who = VisualPlayer.From(player);
            var effect = new VisualEffect("chaos", round, "M18", "up", "up", VisualPhase.Pulse,
                VisualAudience.Affected, now + .5f, who);
            send(effect);
            if (player.PlayerPawn.Value?.AbsOrigin is { } at)
                send(effect with { Channel = VisualChannel.World, Audience = VisualAudience.Scene,
                    ExpiresAt = now + .23f, Position = new(at.X, at.Y, at.Z) });
        }
        catch (Exception) { /* Visuals must not affect the movement result. */ }
    }

    private static VisualEffect World(VisualEffect effect) =>
        effect with { Channel = VisualChannel.World, Audience = VisualAudience.Scene,
            Entity = effect.Player!.Value.Pawn };

    internal VisualEffect? Start(string kind, CCSPlayerController player, string state, float end,
        float value = 0, bool world = false)
    {
        if (Rule(kind) is not { } key) return null;
        try
        {
            return Begin(key, VisualPlayer.From(player), state, end, value, world);
        }
        catch (Exception) { return null; }
    }

    internal VisualEffect Begin(string key, VisualPlayer who, string state, float end, float value, bool world)
    {
        if (state == "wait") who = who with { Pawn = 0 };
        var effect = new VisualEffect("chaos", round, key, state, $"{state}:{++_sequence}",
            VisualPhase.Start, VisualAudience.Self, end, who, Value: value,
            Critical: state is "shield" or "wait");
        send(effect);
        if (world) send(World(effect));
        return effect;
    }

    internal void End(VisualEffect? original, bool world = false)
    {
        if (original == null || original.Round != round) return;
        var end = original with { Phase = VisualPhase.End };
        send(end);
        if (world) send(World(end));
    }

    internal void Smoke(CSmokeGrenadeProjectile projectile, float duration)
    {
        if (Rule("smoke") is not { } key) return;
        try
        {
            var entity = projectile.EntityHandle.Raw;
            send(new("chaos", round, key, "smoke", $"smoke:{entity}", VisualPhase.Start,
                VisualAudience.Scene, Server.CurrentTime + duration, Channel: VisualChannel.World,
                Entity: entity, PublicWorld: true));
        }
        catch (Exception) { }
    }

    // Playerless HUD records are clock templates. Chaos expands them to live recipients after reveal.
    internal void Clock(string kind, string state, float end, float value, int level = 0)
    {
        if (Rule(kind) is { } key)
            send(new("chaos", round, key, state, "clock", VisualPhase.Start, VisualAudience.Self,
                end, Value: value, Level: level));
    }
}
