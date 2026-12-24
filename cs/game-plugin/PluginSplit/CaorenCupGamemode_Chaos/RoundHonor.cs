using CounterStrikeSharp.API.Core;

namespace CaorenCup.Gamemodes.Chaos;

internal sealed class RoundHonor(string win, int game)
{
    internal sealed class Player(string name, int team)
    {
        public string Name = name;
        public int Team = team;
        public int Kills, Assists, Deaths, Damage, Objective, Special, Penalty, Net;
        public double Healing;
        public string Reason = "";
        public int EnemyDeaths, Suicides, Clutch;
        public bool Active => Kills > 0 || Assists > 0 || Objective > 0 || Special > 0 || Damage > 0 || Net > 0 || Healing > 0;
    }

    internal void Reinforcement(int side, string id)
    {
        if (_clutches.TryGetValue(side, out var active) && active.Id != id)
            _clutches.Remove(side);
    }

    private readonly Dictionary<string, Player> _players = [];
    internal IReadOnlyDictionary<string, Player> Rows => _players;
    private readonly Dictionary<(string Attacker, uint Pawn), int> _damage = [];
    private readonly Dictionary<(string Rescuer, string Target), double> _rescues = [];
    private readonly Dictionary<string, int> _blocked = [];
    private readonly Dictionary<uint, Dictionary<Player, (int Damage, int Last)>> _iceHits = [];
    private int _hitOrder;
    private readonly Dictionary<int, (string Id, int Enemies)> _clutches = [];
    private readonly HashSet<string> _objectives = [];
    private string? _planter;
    private bool _closed;

    internal Player Get(string key, string name, int team)
    {
        if (!_players.TryGetValue(key, out var player)) _players[key] = player = new(name, team);
        player.Name = name;
        player.Team = team;
        return player;
    }

    internal static bool Eligible(CCSPlayerController? p) =>
        p is { IsValid: true, IsHLTV: false, IsBot: false, SteamID: not 0, TeamNum: 2 or 3 };

    private Player? Row(CCSPlayerController? p) =>
        Eligible(p) && !_closed ? Get(p!.SteamID.ToString(), p.PlayerName, p.TeamNum) : null;

    internal void Bonus(CCSPlayerController p, int points, string reason)
    {
        if (Row(p) is { } row) Bonus(row, points, reason);
    }

    internal void Bonus(Player row, int points, string reason)
    {
        if (_closed || points <= 0) return;
        row.Special = game is 7 or 22 or 38 ? row.Special + points : Math.Min(150, row.Special + points);
        row.Reason = reason;
    }

    internal void Points(CCSPlayerController p, int delta)
    {
        if (Row(p) is { } row) row.Net += delta;
    }

    internal void Heal(CCSPlayerController p, CCSPlayerController target, int before, int after)
    {
        if (p.Slot == target.Slot || p.TeamNum != target.TeamNum || after <= before || Row(p) is not { } row) return;
        row.Healing = Math.Min(300, row.Healing + (after - before) * .5 + (before < 20 && after >= 50 ? 30 : 0));
        row.Reason = "战地救援";
    }

    internal void Freeze(CCSPlayerController p, CCSPlayerController target, double now, bool rescue)
    {
        if (rescue)
        {
            _iceHits.Remove(target.PlayerPawn.Raw);
            var pair = (p.SteamID.ToString(), target.SteamID.ToString());
            if (_rescues.GetValueOrDefault(pair) > now) return;
            _rescues[pair] = now + 5;
        }
        else
        {
            CreditFreezeAssist(target.PlayerPawn.Raw, Row(p), p.TeamNum);
            if (Row(target) is { } frozen) frozen.Penalty += 30;
        }
        Bonus(p, 100, rescue ? "解救队友" : "冰封敌人");
    }

    internal void CreditFreezeAssist(uint target, Player? finisher, int team)
    {
        if (_closed || !_iceHits.Remove(target, out var hits)) return;
        var helper = hits.Where(h => h.Key != finisher && h.Key.Team == team)
            .OrderByDescending(h => h.Value.Damage).ThenByDescending(h => h.Value.Last)
            .Select(h => h.Key).FirstOrDefault();
        if (helper == null) return;
        helper.Assists++;
        if (helper.Reason == "") helper.Reason = "协助冰封";
    }

    internal void Leave(string id, uint pawn)
    {
        _iceHits.Remove(pawn);
        if (_players.TryGetValue(id, out var row))
            foreach (var hits in _iceHits.Values) hits.Remove(row);
    }

    internal void Block(CCSPlayerController owner, int loss)
    {
        var id = owner.SteamID.ToString();
        var sum = _blocked.GetValueOrDefault(id) + loss;
        _blocked[id] = sum % 100;
        Bonus(owner, sum / 100 * 20, "挡板拦截");
    }

    internal void Hit(CCSPlayerController attacker, uint target, int amount)
    {
        if (Row(attacker) is not { } row) return;
        Hit(row, attacker.SteamID.ToString(), target, amount);
    }

    internal void Hit(Player row, string id, uint target, int amount)
    {
        if (_closed) return;
        if (game == 7 && amount > 0)
        {
            if (!_iceHits.TryGetValue(target, out var hits)) _iceHits[target] = hits = [];
            hits[row] = (hits.GetValueOrDefault(row).Damage + amount, ++_hitOrder);
        }
        var key = (id, target);
        int credited = Math.Clamp(amount, 0, 200 - _damage.GetValueOrDefault(key));
        _damage[key] = _damage.GetValueOrDefault(key) + credited;
        row.Damage += credited;
    }

    internal void Death(CCSPlayerController victim, CCSPlayerController? killer, CCSPlayerController? assister)
    {
        bool self = killer is not { IsValid: true, TeamNum: 2 or 3 } || killer.Slot == victim.Slot;
        if (Row(victim) is { } dead)
        {
            dead.Deaths++;
            if (self) dead.Suicides++;
            else if (killer!.TeamNum != victim.TeamNum) dead.EnemyDeaths++;
        }
        if (self) return;
        if (killer!.TeamNum == victim.TeamNum)
        {
            if (Row(killer) is { } ally) ally.Penalty += 150;
            return;
        }
        if (Row(killer) is { } row) row.Kills++;
        if (game is not (22 or 38) && Row(assister) is { } helper &&
            helper.Team == killer.TeamNum && assister!.Slot != killer.Slot) helper.Assists++;
    }

    internal void ObserveClutch(IEnumerable<CCSPlayerController> players)
    {
        if (win != "bomb") return;
        foreach (int side in new[] { 2, 3 })
        {
            var live = players.Where(p => p.TeamNum == side && p.PawnIsAlive).ToArray();
            if (live.Length == 0) continue; // A planted bomb can still win after the last player dies.
            if (live.Length != 1 || !Eligible(live[0])) { _clutches.Remove(side); continue; }
            int enemies = players.Count(p => p.PawnIsAlive && p.TeamNum == 5 - side);
            if (enemies > 0) _clutches.TryAdd(side, (live[0].SteamID.ToString(), enemies));
        }
    }

    internal void Objective(string action, CCSPlayerController? player)
    {
        if (!_objectives.Add(action)) return;
        if (action == "explode")
        {
            if (_planter != null && _players.TryGetValue(_planter, out var planter)) planter.Objective += 100;
            return;
        }
        if (Row(player) is not { } row) return;
        if (action == "plant") _planter = player!.SteamID.ToString();
        row.Objective += action == "plant" ? 50 : 150;
        row.Reason = action == "plant" ? "安包" : "拆包";
    }

    internal double Score(Player p) => win switch
    {
        "points" => p.Net,
        "kills" => 100 * p.Kills + 30 * p.Assists - 30 * p.EnemyDeaths - 50 * p.Suicides + p.Special - p.Penalty,
        "freeze" => p.Special + 40 * p.Assists - p.Penalty,
        _ => (game is 22 or 38 ? 0 : 100 * p.Kills) + 40 * p.Assists + .2 * p.Damage +
            p.Objective + p.Special + p.Healing - p.Penalty
    };

    internal Player? Finish(int winner, Random random)
    {
        if (_closed) return null;
        _closed = true;
        if (_clutches.TryGetValue(winner, out var clutch) && _players.TryGetValue(clutch.Id, out var survivor))
        {
            survivor.Clutch = clutch.Enemies;
            survivor.Objective += Math.Min(3, clutch.Enemies) * 50;
            survivor.Reason = $"赢下 1v{clutch.Enemies}";
        }
        return _players.Values.Where(p => (winner is not (2 or 3) || p.Team == winner) && p.Active && Score(p) > 0)
            .OrderByDescending(Score).ThenByDescending(p => p.Objective + p.Special + p.Healing)
            .ThenByDescending(p => p.Kills).ThenByDescending(p => p.Assists).ThenBy(p => p.Deaths)
            .ThenByDescending(p => p.Damage).ThenBy(_ => random.Next()).FirstOrDefault();
    }

    internal string Reason(Player p) => win == "points" ? $"净得 {p.Net} 分" :
        p.Reason != "" ? p.Reason : p.Kills > 0 ? $"{p.Kills} 次击杀" :
        p.Assists > 0 ? $"{p.Assists} 次助攻" : $"{p.Damage} 点有效伤害";
}
