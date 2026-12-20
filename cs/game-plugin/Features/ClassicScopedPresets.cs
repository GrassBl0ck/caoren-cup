using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Features;

internal sealed partial class ClassicScopedPresets
{
    private readonly ClassicPresetRules _rules = new();
    private readonly Dictionary<uint, PlayerState> _players = [];
    private readonly ClassicHealthShots _shots = new();
    private CaorenCupPlugin _plugin = null!;

    private sealed class PlayerState(CCSPlayerPawn pawn, ClassicSelection selection)
    {
        public readonly CHandle<CCSPlayerPawn> Handle = new(pawn.EntityHandle.Raw);
        public readonly ClassicSelection Selection = selection;
        public readonly float BaseGravity = pawn.GravityScale, BaseActualGravity = pawn.ActualGravityScale;
        public readonly bool BaseDisabled = pawn.GravityDisabled, BaseActualDisabled = pawn.GravityActuallyDisabled;
        public float? WrittenGravity;
        public bool WrittenDisabled;
        public float? Stamina;
        public float NextDrain;
        public bool Grounded = (pawn.Flags & 1) != 0;
        public float PreviousFallSpeed;
        public float TaserReadyAt;
        public uint FiredTaser;
        public int? PriorTaserAttackTick, WrittenTaserAttackTick;
        public bool SupplyGiven;
        public float SlideX, SlideY;
        public int LastBounceTick;
    }

    public void Init(CaorenCupPlugin plugin)
    {
        _plugin = plugin;
        _shots.Owner = plugin;
        plugin.RegisterListener<Listeners.OnTick>(Tick);
        plugin.RegisterEventHandler<EventRoundPrestart>((_, _) =>
        {
            _receivedThisRound.Clear();
            if (_roundShot != null) _shots.Reclaim();
            return HookResult.Continue;
        });
        plugin.RegisterEventHandler<EventRoundStart>((_, _) => { SupplyRoundShots(); return HookResult.Continue; });
        plugin.RegisterEventHandler<EventPlayerSpawn>((e, _) => {
            if (e.Userid is { IsValid:true } p && _roundShot != null) {
                var id=p.EntityHandle.Raw;
                Server.NextFrame(() => { if (new CHandle<CCSPlayerController>(id).Value is {} current) SupplyShot(current); });
            }
            return HookResult.Continue;
        });
        plugin.RegisterListener<Listeners.OnMapEnd>(Clear);
        plugin.RegisterEventHandler<EventPlayerDisconnect>((e, _) =>
        {
            if (e.Userid is { IsValid: true } p)
            {
                var id = p.EntityHandle.Raw;
                _rules.Disconnect(id);
                Forget(id);
            }
            return HookResult.Continue;
        });
        plugin.RegisterListener<Listeners.OnPlayerButtonsChanged>((player, pressed, released) =>
        {
            if (!_shots.Active || player is not { IsValid: true, PawnIsAlive: true } || player.PlayerPawn.Value is not { IsValid: true } pawn) return;
            if ((pressed & PlayerButtons.Attack) != 0) _shots.Use(player, pawn, Server.CurrentTime, true, true);
            else if ((released & PlayerButtons.Attack) != 0) _shots.Use(player, pawn, Server.CurrentTime, false, false);
        });
        plugin.RegisterEventHandler<EventPlayerDeath>((e, _) =>
        {
            if (e.Userid is { IsValid: true } p)
            {
                _shots.EndLife(p.PlayerPawn.Raw);
                Forget(p.EntityHandle.Raw);
            }
            return HookResult.Continue;
        });
        plugin.RegisterEventHandler<EventPlayerJump>(Jump);
        plugin.RegisterEventHandler<EventWeaponFire>(Fire);
        plugin.RegisterEventHandler<EventGrenadeThrown>(Thrown);
        plugin.RegisterListener<Listeners.OnEntitySpawned>(entity =>
        {
            if (!_rules.Active || entity.DesignerName != "hegrenade_projectile") return;
            var handle = new CHandle<CHEGrenadeProjectile>(entity.EntityHandle.Raw);
            Server.NextFrame(() =>
            {
                if (handle.Value is not { IsValid: true } grenade || grenade.Thrower.Value is not { IsValid: true } thrower ||
                    Id(thrower.Controller.Value?.As<CCSPlayerController>()) != 14) return;
                // Change this projectile, not the shared HE radius CVar or weapon data.
                grenade.DmgRadius *= 1145f;
            });
        });
        plugin.RegisterListener<Listeners.OnPlayerTakeDamagePre>(Damage);
    }

    public void ClearAuthorized(Func<ClassicRule, bool> allowed)
    {
        foreach (var rule in ClassicPresetRules.Catalog.Where(allowed)) _rules.Remove(rule);
        Tick();
    }

    public void ClearShots() => _shots.Clear();

    internal bool HasRoundShotImmunity(CCSPlayerPawn pawn, float now) =>
        _shots.Protection(pawn.EntityHandle.Raw, now, temporaryOnly: true) == 0;

    public void Clear()
    {
        ResetRules();
        _roundShot = null;
        _receivedThisRound.Clear();
        _shots.Reclaim();
        ClearShots();
    }

    public void ResetRules()
    {
        foreach (var state in _players.Values) Restore(state);
        _players.Clear();
        _rules.Clear();
    }

    public static bool TryTarget(string raw, out ClassicTarget target, out string name)
    {
        name = raw.Trim();
        if (ClassicTarget.TryGroup(name, out target))
        {
            name = target.Team switch { 2 => "T 阵营", 3 => "CT 阵营", _ => "双方玩家" };
            return true;
        }
        if (name.Length == 0 || name.Equals("vip", StringComparison.OrdinalIgnoreCase) || name == "0")
            return false;
        var players = Utilities.GetPlayers().Where(p => p.IsValid && !p.IsHLTV).ToList();
        string token = name;
        var exact = players.Where(p => string.Equals(p.PlayerName, token, StringComparison.OrdinalIgnoreCase)
            || (p.SteamID != 0 && p.SteamID.ToString() == token)).ToList();
        var matches = exact.Count != 0 ? exact : players.Where(p => p.PlayerName.Contains(token, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count != 1) return false;
        target = new(0, matches[0].EntityHandle.Raw);
        name = matches[0].PlayerName;
        return true;
    }

    public void Apply(CCSPlayerController? caller, ClassicRule rule, string raw)
    {
        if (raw == "0")
        {
            bool activeCard = _rules.Overrides(rule);
            if (activeCard) _plugin.TakeOverTemporary("classic");
            if (!_rules.Remove(rule) && !activeCard) { CaorenCupCommandHelp.ReplyLine(caller, $"{rule.Title}未开启。"); return; }
            Tick();
            CaorenCupChat.PrintToChatAll($"已关闭「{rule.Title}」的目标规则。");
            return;
        }
        if (!TryTarget(raw, out var target, out string name))
        {
            CaorenCupCommandHelp.ReplyLine(caller, "目标应为 t、ct、all 或唯一匹配的在线玩家；0 关闭该项。");
            return;
        }
        _plugin.TakeOverTemporary("classic");
        _rules.Set(rule, target, Server.TickCount);
        Tick();
        CaorenCupChat.PrintToChatAll($"「{rule.Title}」已应用于{name}；阵营规则随换队和重生生效。");
    }

    public void GiveShots(CCSPlayerController? caller, CommandInfo info)
    {
        const string usage = "/health_shot（/hs） 对象 针型；对象：t、ct、all 或指定玩家；针型：heal 治疗、reg 持续回血、imm 无敌、res 减伤。";
        if (info.ArgCount != 3 || !ClassicHealthShots.TryKind(info.GetArg(2), out var kind)
            || !TryTarget(info.GetArg(1), out var target, out var name))
        {
            CaorenCupCommandHelp.ReplyLine(caller, usage);
            return;
        }
        GiveShots(caller, kind, target, name);
    }

    public void GiveShots(CCSPlayerController? caller, ClassicShotKind kind, ClassicTarget target, string name)
    {
        var recipients = Utilities.GetPlayers().Where(p => p.IsValid && p.PawnIsAlive && target.Matches(p.TeamNum, p.EntityHandle.Raw)).ToList();
        int count = recipients.Count(p => _shots.Give(p, kind));
        if (count == 0) CaorenCupCommandHelp.ReplyLine(caller, "未发放：没有可接收的存活玩家，或玩家已携带医疗针。");
        else CaorenCupChat.PrintToChatAll($"{name}：已发放{ClassicHealthShots.Label(kind)}（{count}/{recipients.Count} 人）。");
    }

    private void Forget(uint controller)
    {
        if (_players.Remove(controller, out var state)) Restore(state);
    }

    private static void Restore(PlayerState s)
    {
        if (s.Handle.Value is not { IsValid: true } p) return;
        if (s.FiredTaser != 0 && new CHandle<CBasePlayerWeapon>(s.FiredTaser).Value is { IsValid: true } taser)
        {
            if (s.WrittenTaserAttackTick == taser.NextPrimaryAttackTick && s.PriorTaserAttackTick is int prior)
            {
                taser.NextPrimaryAttackTick = prior;
                Utilities.SetStateChanged(taser, "CBasePlayerWeapon", "m_nNextPrimaryAttackTick");
            }
        }
        if (s.WrittenGravity is not { } last) return;
        if (p.GravityScale == last) p.GravityScale = s.BaseGravity;
        if (p.ActualGravityScale == last) p.ActualGravityScale = s.BaseActualGravity;
        if (p.GravityDisabled == s.WrittenDisabled) p.GravityDisabled = s.BaseDisabled;
        if (p.GravityActuallyDisabled == s.WrittenDisabled) p.GravityActuallyDisabled = s.BaseActualDisabled;
    }

    private void Tick()
    {
        if (!_rules.Active && _players.Count == 0 && !_shots.Active) return;
        float now = Server.CurrentTime;
        _shots.Prune(now);
        if (_players.Count > 0 && Server.TickCount % 64 == 0)
            foreach (var key in _players.Where(pair => !pair.Value.Handle.IsValid || pair.Value.Handle.Value is null).Select(pair => pair.Key).ToArray())
                _players.Remove(key);
        foreach (var player in Utilities.GetPlayers())
        {
            if (!player.IsValid) continue;
            uint id = player.EntityHandle.Raw;
            var pawn = player.PlayerPawn.Value;
            if (!player.PawnIsAlive || pawn is not { IsValid: true }) { Forget(id); continue; }
            if (_shots.Active) _shots.Update(player, pawn, now);
            var selection = _rules.For(player.TeamNum, id);
            _players.TryGetValue(id, out var state);
            if (state != null && (state.Handle.Raw != pawn.EntityHandle.Raw || state.Selection != selection))
            {
                Forget(id);
                state = null;
            }
            if (selection == null) continue;
            state ??= _players[id] = new(pawn, selection);
            UpdateMovement(player, pawn, state);
            UpdateEquipment(player, pawn, state, now);
        }
    }

    private int Id(CCSPlayerController? player) => player is { IsValid: true }
        ? _rules.For(player.TeamNum, player.EntityHandle.Raw)?.Rule.Id ?? 0 : 0;

    private HookResult Damage(CCSPlayerPawn victim, CTakeDamageInfo info)
    {
        if (!_rules.Active && !_shots.Active) return HookResult.Continue;
        var attacker = info.Attacker.Value;
        var source = attacker is { IsValid: true, DesignerName: "player" } ? attacker.As<CCSPlayerPawn>().Controller.Value?.As<CCSPlayerController>() : null;
        int a = Id(source), v = Id(victim.Controller.Value?.As<CCSPlayerController>());
        const uint bullet = 1u << 1, fall = 1u << 5;
        uint bits = (uint)info.BitsDamageType;
        string inflictor = info.Inflictor.Value?.DesignerName ?? "";
        bool isBullet = (bits & bullet) != 0;
        bool direct = (bits & (bullet | 4u | 128u)) != 0; // bullet, slash or club
        int hit = (isBullet && a == 2 || direct && a == 3)
            ? ClassicPresetRules.HitGroup((int)info.GetHitGroup(), (int)info.HitGroupId) : 0;
        if (a == 3 && source?.PlayerPawn.Raw == victim.EntityHandle.Raw && (bits & fall) != 0) a = 0;
        float factor = ClassicPresetRules.DamageFactor(a, v, isBullet, hit,
            inflictor == "hegrenade_projectile", inflictor is "inferno" or "molotov_projectile" or "incgrenade_projectile", (bits & fall) != 0);
        factor *= _shots.Protection(victim.EntityHandle.Raw, Server.CurrentTime);
        info.Damage *= factor;
        return factor == 0
            ? HookResult.Handled : HookResult.Continue;
    }
}
