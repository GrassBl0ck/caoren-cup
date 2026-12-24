using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Events;
using CounterStrikeSharp.API.Modules.Utils;
using Vec = System.Numerics.Vector3;

namespace CaorenCup.Gamemodes.Chaos;

internal sealed partial class ModifierRound(int game, ChaosContext context, IReadOnlySet<string> enabled)
    : ChaosRoundModule
{
    private sealed partial class Life(CCSPlayerController player)
    {
        internal readonly CHandle<CCSPlayerController> Controller = new(player.EntityHandle.Raw);
        internal readonly CHandle<CCSPlayerPawn> Pawn = new(player.PlayerPawn.Raw);
        internal readonly byte Side = player.TeamNum;
        internal bool Equipped;
        internal bool Dead;
        internal bool Unique => Controller.Value is { IsValid: true } p &&
            p.PlayerPawn.Raw == Pawn.Raw && p.TeamNum == Side;
        internal bool Active => Unique && Controller.Value is { PawnIsAlive: true } &&
            Pawn.Value is { IsValid: true, Health: > 0 };
    }

    private readonly Dictionary<uint, Life> _lives = [];
    private readonly List<Action> _release = [];
    private readonly List<(double Due, Action Run)> _later = [];
    private readonly HashSet<(string Id, string Card)> _spent = [];
    private readonly Dictionary<uint, int> _loans = [];
    private bool _started, _closed, _trackJump;
    private float _worldGravity;
    private double _readGravity;
    private double _warnSpeed = 3, _warnGravity = 4, _nextKit, _nextSmoke;
    private double _pulse = 6, _group = 12, _snapshot = 12;
    private bool _pulseWarned, _groupWarned, _snapshotWarned, _finishWarned, _drain = true;
    private double Now => context.Time;
    private bool Has(string key) => enabled.Contains(key);

    private static string Key(CCSPlayerController p) =>
        p.IsBot || p.SteamID == 0 ? $"bot:{p.EntityHandle.Raw}" : p.SteamID.ToString();
    private static bool Alive(CCSPlayerController? p) => p is
        { IsValid: true, TeamNum: 2 or 3, PawnIsAlive: true, IsHLTV: false } &&
        p.PlayerPawn.Value is { IsValid: true, Health: > 0, AbsOrigin: not null };
    private static Vec VectorOf(Vector v) => new(v.X, v.Y, v.Z);
    private static Vector Native(Vec v) => new(v.X, v.Y, v.Z);
    private static Vec At(CCSPlayerPawn pawn) => VectorOf(pawn.AbsOrigin!);
    private static Vec Eye(CCSPlayerPawn pawn) => At(pawn) + Vec.UnitZ * pawn.ViewOffset.Z;
    private static bool Clear(CCSPlayerPawn source, CCSPlayerPawn target)
    {
        var trace = Trace.TraceEndShape(Native(Eye(source)), Native(Eye(target)), source);
        return !trace.IsAllSolid && (trace.Fraction >= .99f || trace.HitEntity()?.EntityHandle.Raw == target.EntityHandle.Raw);
    }
    private static IEnumerable<CBasePlayerWeapon> Weapons(CCSPlayerPawn pawn) =>
        pawn.WeaponServices?.MyWeapons.Select(h => h.Value).OfType<CBasePlayerWeapon>().Where(w => w.IsValid) ?? [];
    private static void Health(CCSPlayerPawn pawn, int hp)
    {
        pawn.Health = hp;
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
    }
    private static void Heal(CCSPlayerPawn pawn, int amount)
    {
        if (pawn.Health > 0 && pawn.Health < pawn.MaxHealth && amount > 0)
            Health(pawn, Math.Min(pawn.MaxHealth, pawn.Health + amount));
    }

    private Life State(CCSPlayerController p)
    {
        uint id = p.EntityHandle.Raw;
        if (_lives.TryGetValue(id, out var state))
        {
            if (state.Pawn.Raw == p.PlayerPawn.Raw && state.Side == p.TeamNum) return state;
            Retire(state);
        }
        return _lives[id] = new(p);
    }

    private bool Current(Life life) => !_closed && !life.Dead && life.Active &&
        _lives.GetValueOrDefault(life.Controller.Raw) == life;

    internal override void Prepare()
    {
        _trackJump = enabled.Overlaps(["M04", "M07", "M14", "M15", "M16", "M18", "M19"]);
        if (Has("M05")) context.Set("sv_friction", 1.8m);
        if (Has("M06"))
        {
            context.Set("sv_autobunnyhopping", 1);
            context.Set("sv_enablebunnyhopping", 1);
            context.Set("sv_staminajumpcost", 0);
            context.Set("sv_staminalandcost", 0);
        }
        if (Has("M10")) _release.Add(context.Feature("head", new Dictionary<string, decimal> { ["scale"] = 1.5m }));
        if (Has("W08")) context.Set("mp_taser_recharge_time", 8);
        if (Has("W12")) context.Set("weapon_accuracy_nospread", 1);
        if (Has("E03"))
        {
            context.Set("mp_buy_anywhere", 1);
            context.Set("mp_buytime", 9999);
        }
        if (Has("G01") || Has("G11")) _release.Add(context.Inventory.Apply("refund", Has("G01") ? 100 : 50));
    }

    internal override void Start()
    {
        if (_closed || _started) return;
        _started = true;
        Tick();
    }

    internal override void Tick()
    {
        if (_closed || !_started || !context.Playing || enabled.Count == 0) return;
        double now = Now;
        for (int i = _later.Count - 1; i >= 0; --i)
        {
            if (_later[i].Due > now) continue;
            var invoke = _later[i].Run;
            _later.RemoveAt(i);
            invoke();
            if (_closed) return;
        }
        if (now >= _readGravity && (Has("M21") || Has("M24")))
        {
            _worldGravity = (float)NumericCvar.Read("sv_gravity");
            _readGravity = now + .5;
        }
        var players = Utilities.GetPlayers().Where(Alive).ToArray();
        foreach (var p in players)
        {
            var life = State(p);
            if (life.Dead) continue;
            var pawn = p.PlayerPawn.Value!;
            if (!life.Equipped)
            {
                life.Equipped = true;
                Issue(p, pawn);
            }
            Move(p, pawn, life);
            Equipment(p, pawn, life);
        }
        Clock(players);
        Elements(players);
        if (!_closed) Vision(players);
    }

    private void Clock(CCSPlayerController[] players)
    {
        double now = Now;
        if (Has("W18") && now >= _warnSpeed)
        {
            ChaosChat.Global($"红灯慢射，绿灯快射：1 秒后射速 {ModifierRules.FireRate(_warnSpeed + 1)}%。");
            _warnSpeed += 4;
        }
        if (Has("M24") && now >= _warnGravity)
        {
            ChaosChat.Global($"地心打节拍：1 秒后重力 {ModifierRules.Gravity(_warnGravity + 1)}。");
            _warnGravity += 5;
        }
        if (Has("H08") && !_finishWarned && context.Remaining is > 0 and <= 18)
        {
            _finishWarned = true;
            ChaosChat.Global("决胜时刻：最后 15 秒对敌直接武器伤害 ×1.5。");
        }
        if (Has("H18") && !_pulseWarned && now >= _pulse - 1)
        {
            _pulseWarned = true;
            ChaosChat.Global(_drain ? "血压钟摆：1 秒后扣除上限的 25%。" : "血压钟摆：1 秒后恢复上限的 25%。");
        }
        if (Has("H18") && now >= _pulse)
        {
            foreach (var p in players)
            {
                var pawn = p.PlayerPawn.Value!;
                int delta = ModifierRules.Percent(pawn.MaxHealth, 25);
                if (_drain) Health(pawn, Math.Max(1, pawn.Health - delta));
                else Heal(pawn, delta);
            }
            _drain = !_drain;
            _pulse += 6;
            _pulseWarned = false;
        }
        if (Has("H13") && !_groupWarned && now >= _group - 2)
        {
            _groupWarned = true;
            ChaosChat.Global("抱团取暖：2 秒后给 250 单位内能看见队友的玩家回血。");
        }
        if (Has("H13") && now >= _group)
        {
            foreach (var p in players)
            {
                var pawn = p.PlayerPawn.Value!;
                if (players.Any(q => q.TeamNum == p.TeamNum && q.Slot != p.Slot &&
                    Vec.Distance(At(pawn), At(q.PlayerPawn.Value!)) <= 250 && Clear(pawn, q.PlayerPawn.Value!)))
                    Heal(pawn, ModifierRules.Percent(pawn.MaxHealth, 20));
            }
            _group += 12;
            _groupWarned = false;
        }
        if (Has("G07") && now >= _nextKit)
        {
            var type = System.Random.Shared.Next(4);
            foreach (var p in players)
                GrantGrenade(p, type switch
                {
                    0 => "weapon_hegrenade", 1 => "weapon_flashbang", 2 => "weapon_smokegrenade",
                    _ => p.TeamNum == 2 ? "weapon_molotov" : "weapon_incgrenade"
                });
            _nextKit += 15;
        }
        if (Has("G09") && now >= _nextSmoke)
        {
            foreach (var p in players) GrantGrenade(p, "weapon_smokegrenade");
            _nextSmoke += 5;
        }
        if (Has("T12") && !_snapshotWarned && now >= _snapshot - 2)
        {
            _snapshotWarned = true;
            ChaosChat.Global("全场快照：2 秒后扫描 1200 单位内的敌人。");
        }
        if (Has("T12") && now >= _snapshot)
        {
            Capture(players);
            _snapshot += 12;
            _snapshotWarned = false;
        }
    }

    internal override string Hud(CCSPlayerController player)
    {
        if (!_started || _closed || enabled.Count == 0) return "";
        var text = new List<string>(3);
        if (Has("W18"))
        {
            int rate = ModifierRules.FireRate(Now);
            text.Add($"{(rate == 60 ? "红灯" : "绿灯")} {rate}% · {Math.Ceiling(4 - Now % 4)}秒");
        }
        if (Has("H18")) text.Add($"下次{(_drain ? "扣血" : "回血")} 25% · {Math.Ceiling(_pulse - Now)}秒");
        if (Has("M24")) text.Add($"重力 {ModifierRules.Gravity(Now)} · {Math.Ceiling(5 - Now % 5)}秒");
        if (_lives.TryGetValue(player.EntityHandle.Raw, out var life))
        {
            if (life.Temporary > 0) text.Add($"临时生命 {life.Temporary} · {Math.Ceiling(life.Expires - Now)}秒");
            if (life.Immune > Now) text.Add($"保护 {life.Immune - Now:0.0} 秒");
            if (life.Shield is { Taken: >= 65 } shield && shield.Until > Now)
                text.Add($"限流护盾 {shield.Until - Now:0.0} 秒");
        }
        return string.Join(" · ", text);
    }

    internal override void Leave(CCSPlayerController player)
    {
        if (_lives.Remove(player.EntityHandle.Raw, out var life)) Retire(life);
        foreach (var entry in _before.Keys.Where(key => key.Pawn == player.PlayerPawn.Raw).ToArray())
            _before.Remove(entry);
    }

    private void Retire(Life life)
    {
        life.Dead = true;
        RestoreMovement(life);
        ExpireBonus(life);
        RemoveSight(life.Pawn.Raw);
    }

    public override void Dispose()
    {
        if (_closed) return;
        _closed = true;
        _later.Clear();
        _before.Clear();
        var failures = new List<Exception>();
        void Restore(Action action) { try { action(); } catch (Exception ex) { failures.Add(ex); } }
        foreach (var life in _lives.Values) Restore(() => Retire(life));
        _lives.Clear();
        Restore(ClearVision);
        Restore(ClearElements);
        foreach (var (id, units) in _loans) Restore(() => context.Inventory.Loans.Return(id, units));
        _loans.Clear();
        for (int i = _release.Count - 1; i >= 0; i--) Restore(_release[i]);
        _release.Clear();
        if (failures.Count != 0) throw new AggregateException($"F{game:00} 小修改恢复失败", failures);
    }
}
