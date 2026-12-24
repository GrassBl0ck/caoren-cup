using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Events;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Gamemodes.Chaos;

// No engine handles are carried into a submitted report. Slot changes do not split a player's totals.
internal sealed class ChaosLine(string id, string name, int team)
{
    internal string Id { get; } = id;
    internal string Name = name;
    internal int Team = team;
    internal int Kills, Deaths, Assists, Damage, Net, CarnivalKills;
    internal bool Alive, JoinedAtStart;
    internal int CurrentStreak;
    internal double AirTotal, EnvironmentTotal, ControlsTotal;
    internal readonly Dictionary<string, int> Victims = [];
    internal readonly Dictionary<string, int> Killers = [];
    internal readonly Dictionary<string, int> Healed = [];
    internal readonly HashSet<string> Methods = [];
    internal readonly HashSet<int> Achievements = [];
    private readonly Dictionary<string, double> _counts = [];
    internal double this[string key]
    {
        get => _counts.GetValueOrDefault(key);
        set => _counts[key] = value;
    }

    internal void Add(string key, double amount = 1)
    {
        this[key] += amount;
        switch (key)
        {
            case "airTime" or "carnival.airTime": AirTotal += amount; break;
            case "environment" or "carnival.environment": EnvironmentTotal += amount; break;
            case "controlled" or "carnival.controlled": ControlsTotal += amount; break;
        }
    }
    internal void Special(string method)
    {
        Methods.Add(method);
        Add("special");
    }

    internal string Detail(string category)
    {
        var detail = new List<string>();
        if (category == "points") detail.Add($"净积分 {Net}");
        if (this["answers"] > 0) detail.Add($"平均答题 {this["answerTime"] / this["answers"]:F2} 秒");
        foreach (var (key, title) in Labels)
            if (this[key] > 0) detail.Add($"{title} {this[key]:0.#}");
        if (CarnivalKills > 0 || this["carnivalDeaths"] > 0)
            detail.Add($"狂欢 {CarnivalKills} 杀 {this["carnivalDeaths"]} 死");
        return string.Join(" · ", detail);
    }

    private static readonly (string, string)[] Labels =
    [
        ("freeze", "冰封"), ("rescue", "解救"), ("healing", "队友治疗"), ("fake", "排假包"),
        ("blade", "剑气"), ("bladeKills", "剑气击杀"), ("bounceKills", "反弹击杀"),
        ("answers", "答题"), ("correct", "正确"), ("wrong", "错误"), ("quizFirst", "抢答第一"),
        ("slaps", "拍击"), ("extreme", "极限"), ("maxLevel", "最高层数"), ("selfSave", "自救"),
        ("marks", "施印"), ("kingKills", "弑君"), ("lightning", "连锁电击"), ("misses", "射失"),
        ("ticket", "传送"), ("pulls", "拉拽"), ("wallHits", "撞墙"), ("control", "控制"),
        ("overheat", "过热"), ("scans", "扫描"), ("legHits", "腿脚命中"), ("red", "违规"),
        ("revenge", "复仇"), ("chain", "连锁引爆"), ("blocks", "挡板拦截"), ("clutch", "残局对手"),
        ("plant", "安包"), ("defuse", "拆包"), ("headshots", "爆头"), ("airTime", "滞空秒数")
    ];
}

internal sealed partial class ChaosEvidence(int game, string win, string[] modifiers)
{
    internal int Game { get; } = game;
    internal string Win { get; } = win;
    internal string[] Modifiers { get; } = modifiers;
    internal double Elapsed;
    internal bool Carnival;
    internal double Time;
    internal double LiveAt;
    internal string Objective = "";
    internal bool Closed;
    internal Func<CCSPlayerController, bool>? InOxygen;
    private readonly Dictionary<string, ChaosLine> _players = [];
    internal IReadOnlyDictionary<string, ChaosLine> Players => _players;
    private readonly HashSet<string> _objectives = [];
    private string? _planter;
    private double _lastSample;
    private double _plantAt, _originalFuse;
    private bool _defusing;
    private float _realDeadline;

    internal ChaosLine Get(string id, string name, int team)
    {
        if (!_players.TryGetValue(id, out var line)) _players[id] = line = new(id, name, team);
        line.Name = name;
        line.Team = team;
        return line;
    }

    internal ChaosLine? Row(CCSPlayerController? player)
    {
        if (Closed || !RoundHonor.Eligible(player)) return null;
        return Get(player!.SteamID.ToString(), player.PlayerName, player.TeamNum);
    }

    internal void Add(CCSPlayerController? player, string key, double value = 1)
    {
        if (!Closed) Row(player)?.Add(Carnival ? "carnival." + key : key, value);
    }

    internal void Start(IEnumerable<CCSPlayerController> roster)
    {
        foreach (var p in roster)
            if (Row(p) is { } row) row.Alive = row.JoinedAtStart = p.PawnIsAlive;
    }

    internal void Sample(double now, bool carnival)
    {
        if (Carnival && !carnival)
        {
            LiveAt = now;
            Start(Utilities.GetPlayers());
        }
        Carnival = carnival;
        Time = now;
        if (now - _lastSample < .1) return;
        double dt = Math.Clamp(now - _lastSample, 0, .25);
        _lastSample = now;
        if (Win == "bomb" && _objectives.Contains("plant"))
        {
            var c4 = Utilities.FindAllEntitiesByDesignerName<CPlantedC4>("planted_c4")
                .FirstOrDefault(c => c.IsValid && c.BombTicking);
            if (c4 != null)
            {
                _realDeadline = c4.C4Blow;
                _defusing = c4.BeingDefused;
                if (_originalFuse == 0) _originalFuse = now + c4.C4Blow - Server.CurrentTime;
            }
        }
        bool specialAir = Game is 1 or 12 or 17 or 18 or 23 or 27 or 32 or 39 ||
            Modifiers.Any(m => m is "M04" or "M14" or "M16" or "M19" or "M21" or "M24");
        if (!specialAir && Game != 34) return;
        foreach (var p in Utilities.GetPlayers())
            if (p.PawnIsAlive && Row(p) is { } row && p.PlayerPawn.Value is { IsValid: true } pawn)
            {
                if (specialAir && Airborne(pawn)) row.Add(Carnival ? "carnival.airTime" : "airTime", dt);
                if (InOxygen?.Invoke(p) == true) row.Add("smokeTime", dt);
            }
    }

    private static bool Airborne(CCSPlayerPawn? pawn) => pawn is { IsValid: true, MoveType: MoveType_t.MOVETYPE_WALK } &&
        (pawn.Flags & (uint)PlayerFlags.FL_ONGROUND) == 0;

    internal void Action(GameEvent ev)
    {
        if (Closed) return;
        switch (ev)
        {
            case EventPlayerSpawn spawn when Row(spawn.Userid) is { } p:
                if (!p.Alive) Add(spawn.Userid, "respawns");
                p.Alive = true;
                break;
            case EventWeaponFire shot when CaorenCupDamageSources.IsGun(shot.Weapon):
                Add(shot.Userid, "shots");
                break;
            case EventGrenadeThrown thrown:
                Add(thrown.Userid, "throws");
                break;
            case EventBombPlanted plant when !Carnival && _objectives.Add("plant"):
                _plantAt = Time;
                _planter = Row(plant.Userid)?.Id;
                Add(plant.Userid, "plant");
                break;
            case EventBombBegindefuse:
                _defusing = true;
                break;
            case EventBombAbortdefuse:
                _defusing = false;
                break;
            case EventBombDefused defuse when !Carnival && _objectives.Add("defuse"):
                if (Row(defuse.Userid) is not { } ct) break;
                ct.Add("defuse");
                ct["plantDuration"] = Time - _plantAt;
                if (_realDeadline > 0 && _realDeadline - Server.CurrentTime is >= 0 and <= 1) ct.Add("lastSecond");
                if (Game == 29 && _originalFuse > 0 && Time > _originalFuse) LateDefuse(Time - _originalFuse);
                break;
            case EventBombExploded when !Carnival && _objectives.Add("explode"):
                if (_planter != null) _players[_planter].Add("exploded");
                if (Game == 29 && _defusing && Time < _originalFuse) EarlyExplosion();
                break;
        }
    }

    internal void Kill(CCSPlayerController victim, EventPlayerDeath death, bool scripted, bool dark)
    {
        var dead = Row(victim);
        if (dead == null) return;
        dead.Alive = false;
        var killer = Row(death.Attacker);
        _hover.Remove(dead.Id);
        _immune.Remove(dead.Id);
        if (Carnival)
        {
            dead.Add("carnivalDeaths");
            if (killer != null && killer.Team != dead.Team)
            {
                killer.CarnivalKills++;
                if (dark) killer.Add("carnival.blindKills");
            }
            return;
        }
        dead.Deaths++;
        dead.CurrentStreak = 0;
        if (killer == null && death.Attacker is { IsValid: true, IsBot: true }) return;
        if (killer == null || killer == dead)
        {
            dead.Add("suicides");
            return;
        }
        if (killer.Team == dead.Team) return;
        if (++killer.Kills == 1) killer["firstKill"] = Math.Max(.001, Time - LiveAt);
        killer["streak"] = Math.Max(++killer.CurrentStreak, killer["streak"]);
        killer.Victims[dead.Id] = killer.Victims.GetValueOrDefault(dead.Id) + 1;
        dead.Killers[killer.Id] = dead.Killers.GetValueOrDefault(killer.Id) + 1;
        if (death.Headshot) killer.Add("headshots");
        if (Airborne(death.Attacker!.PlayerPawn.Value)) killer.Add("airKills");
        if (Airborne(victim.PlayerPawn.Value)) killer.Add("airTargets");
        if (dark) killer.Add("blindKills");
        if (Game == 31 && MovementRound.Hunting(Time)) killer.Add("huntKills");
        var weapon = death.Weapon;
        if (!scripted && (weapon.Contains("knife") || weapon.Contains("bayonet")))
        {
            killer.Add("knife");
            KnifeKill(killer, dead);
        }
        if (weapon is "hegrenade" or "molotov" or "incgrenade" or "inferno") killer.Add("grenade");
        if (scripted || !CaorenCupDamageSources.IsGun(weapon)) killer.Add("nonGun");
        if (!scripted && weapon is "ssg08" or "awp" or "scar20" or "g3sg1") HoverKill(killer);
        if (Game is 8 or 12 && scripted)
        {
            killer.Special(Game == 8 ? "冲撞" : "下劈");
            if (Game == 8) killer.Add("ramKills");
        }
        if (Game == 23 && scripted) killer.Special("诱饵弹");
    }

    internal void Heal(CCSPlayerController healer, CCSPlayerController target, int amount)
    {
        if (Carnival || amount <= 0 || Row(healer) is not { } a || Row(target) is not { } b ||
            a.Team != b.Team || a == b) return;
        a.Add("healing", amount);
        a.Healed[b.Id] = a.Healed.GetValueOrDefault(b.Id) + amount;
    }
}
