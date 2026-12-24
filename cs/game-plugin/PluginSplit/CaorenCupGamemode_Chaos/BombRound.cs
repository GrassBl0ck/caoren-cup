using System.Drawing;
using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Events;
using CounterStrikeSharp.API.Modules.Utils;
using Vec = System.Numerics.Vector3;

namespace CaorenCup.Gamemodes.Chaos;

internal sealed partial class BombRound(int game, ChaosContext context) : ChaosRoundModule
{

    private sealed class Life(CCSPlayerController player, CCSPlayerPawn pawn)
    {
        public readonly uint Pawn = pawn.EntityHandle.Raw;
        public readonly byte Side = player.TeamNum;
        public readonly int Max = pawn.MaxHealth, Armor = pawn.ArmorValue;
        public readonly bool Helmet = pawn.ItemServices?.As<CCSPlayer_ItemServices>().HasHelmet == true;
        public readonly bool Kit = pawn.ItemServices?.As<CCSPlayer_ItemServices>().HasDefuser == true;
        public readonly Color Original = pawn.Render;
        public readonly float Speed = pawn.VelocityModifier;
        public readonly int Money = player.InGameMoneyServices?.Account ?? 0;
        public readonly BombRules.Limit Damage = new(80), GunHealing = new(40);
        public readonly BombRules.Turret Turret = new();
        public readonly BombRules.AimScan Scan = new();
        public double Protected, Flash, NextAlert;
        public int Oxygen;
        public double FakeUntil;
        public uint Revenge;
        public bool SlowRestored = true;
        public int NewMax = pawn.MaxHealth;
        public Color? Tint;
    }

    private readonly Dictionary<uint, Life> _lives = [];
    private readonly Dictionary<uint, int> _loans = [];
    private readonly HashSet<uint> _needles = [];
    private readonly HashSet<uint> _spawned = [];
    private bool _issuing, _started, _closed;
    private double _lastTick, _nextPulse = 5;
    private int _setupAt;
    private bool _roundReady;
    private bool _warned;
    private double Now => context.Time;

    private static uint Key(CCSPlayerController player) => player.EntityHandle.Raw;
    private static CCSPlayerController? Player(uint key) =>
        key != 0 && new CHandle<CCSPlayerController>(key).Value is { IsValid: true } p ? p : null;
    private static CCSPlayerController? Owner(CBaseEntity? entity) => entity switch
    {
        { IsValid: true, DesignerName: "player" } => entity.As<CCSPlayerPawn>().Controller.Value?.As<CCSPlayerController>(),
        { IsValid: true, DesignerName: "cs_player_controller" } => entity.As<CCSPlayerController>(),
        _ => null
    };
    private static bool Alive(CCSPlayerController? p) =>
        p is { IsValid: true, TeamNum: 2 or 3, PawnIsAlive: true } &&
        p.PlayerPawn.Value is { IsValid: true, Health: > 0 };
    private static Vec Point(Vector v) => new(v.X, v.Y, v.Z);
    private static Vector Native(Vec v) => new(v.X, v.Y, v.Z);
    private static Vec Eyes(CCSPlayerPawn p) => Point(p.AbsOrigin!) + Vec.UnitZ * p.ViewOffset.Z;
    private static Vec Forward(CCSPlayerPawn p)
    {
        float pitch = p.EyeAngles.X * MathF.PI / 180;
        float yaw = p.EyeAngles.Y * MathF.PI / 180;
        return new(MathF.Cos(pitch) * MathF.Cos(yaw), MathF.Cos(pitch) * MathF.Sin(yaw), -MathF.Sin(pitch));
    }
    private static void Message(CCSPlayerController p, string message)
    {
        if (!p.IsBot) CaorenCupChat.PrintToChat(p, message);
    }

    internal override void Prepare()
    {
        if (game == 34) context.Evidence.InOxygen = InOxygen;
        if (game is 20 or 21 or 34)
        {
            context.Set("ammo_grenade_limit_total", 8);
            context.Set("ammo_grenade_limit_default", 3);
        }
        if (game == 20 && NumericCvar.Available("inferno_flame_lifetime", 10))
            context.Set("inferno_flame_lifetime", 10);
        if (game == 21)
        {
            context.Set("mp_friendlyfire", 1);
            context.Set("ff_damage_reduction_bullets", 1);
        }
        if (game == 22)
        {
            context.Set("sv_enablebunnyhopping", 1);
            context.Set("sv_autobunnyhopping", 1);
        }
        if (game == 25)
        {
            context.Set("mp_plant_c4_anywhere", 1);
            context.Set("mp_c4timer", 60);
        }
        if (game == 40) context.Set("sv_disable_radar", 1);
        // RoundPrestart still exposes the previous life on some maps. Issue only
        // after RoundStart, once the native wallet and equipment have settled.
    }

    internal override void Start()
    {
        _started = _roundReady = true;
        _lastTick = Now;
        foreach (var p in Utilities.GetPlayers().Where(Alive)) Issue(p);
    }

    private Life Issue(CCSPlayerController p)
    {
        var key = Key(p);
        var pawn = p.PlayerPawn.Value!;
        if (_lives.TryGetValue(key, out var old) && old.Pawn == p.PlayerPawn.Raw && old.Side == p.TeamNum)
            return old;
        var s = _lives[key] = new(p, pawn);
        if (game is not (25 or 29 or 38))
        {
            s.NewMax = game == 21 ? 150 : 100;
            SetHealth(pawn, s.NewMax, s.NewMax);
        }
        if (game is 21 or 24 or 34 or 35 or 37 or 40) SetArmor(pawn, 100, true);
        if (game == 25 && p.TeamNum == 3 && pawn.ItemServices?.As<CCSPlayer_ItemServices>() is { } items)
        {
            items.HasDefuser = true;
            Utilities.SetStateChanged(pawn, "CBasePlayerPawn", "m_pItemServices");
        }
        if (game is 21 or 37) Wallet(p, 16000);
        if (game == 24 && _issued.Add(Identity(p)))
        {
            _issuing = true;
            try
            {
                nint ptr = p.GiveNamedItem("weapon_healthshot");
                if (ptr != 0)
                {
                    var shot = new CBasePlayerWeapon(ptr);
                    if (shot.IsValid && shot.DesignerName == "weapon_healthshot")
                    {
                        shot.NextPrimaryAttackTick = int.MaxValue;
                        Utilities.SetStateChanged(shot, "CBasePlayerWeapon", "m_nNextPrimaryAttackTick");
                        _needles.Add(shot.EntityHandle.Raw);
                        _loans[shot.EntityHandle.Raw] = 0;
                    }
                }
            }
            finally { _issuing = false; }
        }
        if (game is 20 or 21 or 34 && _issued.Add(Identity(p))) IssueGrenades(p);
        return s;
    }

    private readonly HashSet<ulong> _issued = [];
    private static ulong Identity(CCSPlayerController p) => p.IsBot || p.SteamID == 0 ? Key(p) : p.SteamID;

    private static void Wallet(CCSPlayerController player, int money)
    {
        if (player.InGameMoneyServices is not { } wallet) return;
        wallet.Account = money;
        Utilities.SetStateChanged(player, "CCSPlayerController", "m_pInGameMoneyServices");
    }

    private static void SetHealth(CCSPlayerPawn pawn, int health, int? maximum = null)
    {
        if (maximum.HasValue && pawn.MaxHealth != maximum.Value)
        {
            pawn.MaxHealth = maximum.Value;
            Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iMaxHealth");
        }
        pawn.Health = Math.Clamp(health, 1, Math.Max(1, pawn.MaxHealth));
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
    }

    private static void SetArmor(CCSPlayerPawn pawn, int armor, bool helmet)
    {
        pawn.ArmorValue = armor;
        if (pawn.ItemServices?.As<CCSPlayer_ItemServices>() is { } items) items.HasHelmet = helmet;
        Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_ArmorValue");
        Utilities.SetStateChanged(pawn, "CBasePlayerPawn", "m_pItemServices");
    }

    internal override bool Ban(CCSPlayerController player, ushort def) =>
        !_issuing && (game switch
        {
            20 => def is 45 or 46 or 48,
            21 => def == 45,
            24 => def == 57,
            34 => def is 44 or 45,
            _ => false
        });

    internal override bool MuteMovement(CCSPlayerController player, bool landing) => game == 40 && landing;

    internal override CaorenCupPlayerEffects? Effects(CCSPlayerController player) =>
        game == 37 && !_closed && context.Playing && _lives.TryGetValue(Key(player), out var s) &&
            s.Pawn == player.PlayerPawn.Raw && s.Turret.Active
            ? new CaorenCupPlayerEffects(Identity(player).ToString(), 1, FireSpeedPercent: 180,
                MovePenaltyMultiplier: 0, RecoilMultiplier: .15f) { NoSpread = true } : null;

    internal override void Event(GameEvent ev)
    {
        if (_closed) return;
        switch (ev)
        {
            case EventRoundStart:
                _setupAt = Server.TickCount + 1;
                break;
            case EventPlayerSpawn { Userid: { IsValid: true } spawned }:
                _spawned.Add(Key(spawned));
                break;
            case EventPlayerDeath { Userid: { IsValid: true } dead } death when _started:
                Death(dead, death);
                break;
            case EventBombPlanted plant when game is 25 or 29:
                Planted(plant);
                break;
            case EventWeaponFire { Userid: { IsValid: true } shooter } fire when game == 37:
                if (CaorenCupDamageSources.IsGun(fire.Weapon) && _lives.TryGetValue(Key(shooter), out var life))
                    TurretFired(shooter, life);
                break;
            case EventBulletImpact { Userid: { IsValid: true } medic } impact when game == 21:
                if (medic.PlayerPawn.Value is { AbsOrigin: not null } pawn)
                    Beam(Eyes(pawn), new(impact.X, impact.Y, impact.Z), Color.LimeGreen, .1f);
                break;
            default:
                if (game is 20 or 21 or 34) GrenadeEvent(ev);
                break;
        }
    }

    internal override void Tick()
    {
        if (_closed) return;
        if (_setupAt > 0 && Server.TickCount >= _setupAt)
        {
            _setupAt = 0;
            _roundReady = true;
            foreach (var player in Utilities.GetPlayers().Where(Alive)) Issue(player);
        }
        if (!_roundReady) return;
        foreach (uint key in _spawned)
        {
            if (Player(key) is not { } spawned || !Alive(spawned)) continue;
            if (_dead.Remove(key)) _lives.Remove(key);
            var life = Issue(spawned);
            if (game == 35) RestoreWeapons(spawned, life);
        }
        _spawned.Clear();
        if (!_started || !context.Playing) return;
        double now = Now;
        var delta = Math.Max(0, now - _lastTick);
        _lastTick = now;

        var live = Utilities.GetPlayers().Where(Alive).ToArray();
        switch (game)
        {
            case 20 or 21 or 34: TickClouds(live); break;
            case 22 or 38: SettleMarks(); break;
            case 24: Bleed(live); break;
            case 25 or 29: TickBomb(live); break;
            case 35: TickRevenge(); break;
            case 40: TickScans(live); break;
        }

        foreach (var player in live)
        {
            if (!Alive(player)) continue;
            var s = Issue(player);
            var pawn = player.PlayerPawn.Value!;
            if (game == 37) TickTurret(player, pawn, s, delta);
            if (game == 24) UseNeedle(player, pawn);
            if (game == 22 && _marks.Get(Key(player)) is { } fuse) LockActions(player, pawn, s, fuse);
            if (game == 29) Speed(pawn, s, s.Protected > now ? 1.5f : 1);
            UpdateTint(player, pawn, s);
        }
        TickOutlines();
    }

    internal override string Hud(CCSPlayerController p)
    {
        if (_closed || !_started || !Alive(p) || !_lives.TryGetValue(Key(p), out var life)) return "";
        var pawn = p.PlayerPawn.Value!;
        var mark = _marks.Get(Key(p));
        return game switch
        {
            22 when mark != null => $"即将自爆 · {mark.Value.At + 3 - Now:F1} 秒",
            24 when pawn.Health * 4 < pawn.MaxHealth => $"生命过低 · {pawn.Health}/{pawn.MaxHealth}",
            25 when _bomb?.Value is { BombTicking: true } bomb => $"引信剩余 {Math.Max(0, bomb.C4Blow - Server.CurrentTime):F1} 秒",
            29 when _quiz.End > Now => $"{(_quiz.Final ? "终极考试" : "抢答")} · {_quiz.End - Now:F1} 秒\n{_quiz.Question}",
            35 when life.Revenge != 0 && Player(life.Revenge) is { } enemy => $"复仇目标 · {enemy.PlayerName}",
            37 when life.Turret.LockedUntil > Now => $"过热 · {life.Turret.LockedUntil - Now:F1} 秒",
            37 when life.Turret.Active => $"炮台已部署 · 热量 {life.Turret.Heat * 20:F0}%",
            38 => $"{(mark.HasValue ? "待死亡！给新目标施印自救" : "死神结算")} · {_settlement - Now:F1} 秒",
            40 when (p.Buttons & PlayerButtons.Inspect) != 0 => "扫描暂停",
            40 when life.Scan.ReadyAt > Now => $"扫描冷却 · {life.Scan.ReadyAt - Now:F1} 秒",
            _ => ""
        };
    }

    private static void Speed(CCSPlayerPawn pawn, Life life, float multiplier)
    {
        if (life.SlowRestored && multiplier == 1) return;
        CaorenCupPlayerMovement.SetMultiplier(pawn, multiplier == 1 ? life.Speed : multiplier);
        life.SlowRestored = multiplier == 1;
    }

    private void UpdateTint(CCSPlayerController p, CCSPlayerPawn pawn, Life life)
    {
        Color? current = game switch
        {
            21 when life.Flash > Now => Color.LimeGreen,
            22 when _marks.Get(Key(p)) != null => ((int)(Now * 8) & 1) == 0 ? Color.Red : Color.OrangeRed,
            24 when pawn.Health * 4 < pawn.MaxHealth => Color.IndianRed,
            37 when life.Turret.LockedUntil > Now => Color.IndianRed,
            37 when life.Turret.Active => Color.DarkOrange,
            38 when _marks.Get(Key(p)) != null => Color.Red,
            _ => null
        };
        if (life.Tint == current) return;
        if (current.HasValue || pawn.Render.ToArgb() == life.Tint?.ToArgb())
        {
            pawn.Render = current ?? life.Original;
            Utilities.SetStateChanged(pawn, "CBaseModelEntity", "m_clrRender");
        }
        life.Tint = current;
    }

    internal override void Leave(CCSPlayerController player)
    {
        uint key = Key(player);
        _marks.Release(key);
        _scanned.Remove(key);
        _exposed.Remove(key);
        _armed.Remove(key);
        foreach (var lifeState in _lives.Values)
            if (lifeState.Revenge == key) lifeState.Revenge = 0;
        _spawned.Remove(key);
        _respawns.Remove(key);
        if (_lives.Remove(key, out var life)) Restore(player, life);
    }

    private void Restore(CCSPlayerController p, Life life)
    {
        if (p.PlayerPawn.Value is not { IsValid: true } pawn || p.PlayerPawn.Raw != life.Pawn) return;
        Speed(pawn, life, 1);
        if (life.Tint != null && pawn.Render.ToArgb() == life.Tint.Value.ToArgb())
        {
            pawn.Render = life.Original;
            Utilities.SetStateChanged(pawn, "CBaseModelEntity", "m_clrRender");
        }
        if (pawn.Health > 0 && pawn.MaxHealth == life.NewMax && life.Max != life.NewMax)
            SetHealth(pawn, Math.Min(pawn.Health, life.Max), life.Max);
        if (game is 21 or 24 or 34 or 35 or 37 or 40 && pawn.ArmorValue <= 100)
            SetArmor(pawn, Math.Max(0, life.Armor - (100 - pawn.ArmorValue)), life.Helmet);
        if (game == 25 && !life.Kit && pawn.ItemServices?.As<CCSPlayer_ItemServices>() is { HasDefuser: true } items)
        {
            items.HasDefuser = false;
            Utilities.SetStateChanged(pawn, "CBasePlayerPawn", "m_pItemServices");
        }
        if (game is 21 or 37 && p.InGameMoneyServices?.Account == 16000) Wallet(p, life.Money);
    }

    public override void Dispose()
    {
        if (_closed) return;
        _closed = true;
        context.Evidence.InOxygen = null;
        foreach (var (key, life) in _lives)
            if (Player(key) is { } p) Restore(p, life);
        foreach (var (handle, units) in _loans) context.Inventory.Loans.Return(handle, units);
        ClearClouds();
        ClearIntel();
        _lives.Clear();
    }
}
