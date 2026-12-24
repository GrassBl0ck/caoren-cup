using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CaorenCup.Gamemodes.Chaos;

internal sealed record ChaosSettings
{
    public string[]? Games { get; init; }
    public string[]? Modifiers { get; init; }
    public int[]? Weights { get; init; }
    public bool AvoidRecent { get; init; } = true;
    public bool? Space { get; init; }

    public static ChaosSettings Read(string directory)
    {
        var path = Path.Combine(directory, "chaos-settings.json");
        if (!File.Exists(path)) return new();
        return JsonSerializer.Deserialize<ChaosSettings>(File.ReadAllText(path),
            new JsonSerializerOptions(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow })
            ?? throw new InvalidDataException("轮盘设置为空。");
    }
}

internal sealed record DrawConditions(bool Bomb, bool Space, bool Shop, bool FriendlyFire,
    bool CanSwap, bool Ice, bool Navigation, bool Native, bool Effects, bool Head = true, bool Restrict = true)
{
    public bool Accept(ChaosRules.Game game) =>
        (Bomb || game.Win != "bomb") && (game.Id != "F05" || CanSwap) &&
        (Head || game.Id != "F18") &&
        (Restrict || game.Id is not ("F01" or "F05" or "F12" or "F17" or "F18" or "F20" or "F21" or "F23" or
            "F24" or "F26" or "F28" or "F32" or "F33" or "F34" or "F36" or "F42")) &&
        (game.Id != "F07" || Ice) && (game.Id is not ("F14" or "F25") || Navigation) &&
        (Native || game.Id is not ("F17" or "F19" or "F20" or "F21" or "F27" or "F34" or "F37" or "F39")) &&
        (Effects || game.Id is not ("F17" or "F18" or "F19" or "F23" or "F26" or "F27" or "F33" or "F37" or "F39" or "F42"));
}

internal sealed record ChaosSelection(ChaosRules.Game Game, string[] Items, int Requested, int Actual, int Total)
{
    public int Number => int.Parse(Game.Id.AsSpan(1));
    public static readonly string[] Bands = ["原味", "轻变", "混搭", "狂欢", "暴走"];
    public string Label => Requested == Actual ? Bands[Actual] : $"{Bands[Requested]}降至{Bands[Actual]}";
}

// The expensive part is independent of the current map. Build it once off the game thread.
// Each combination has at most three members and all 56 modifiers fit in one mask.
internal sealed class ChaosCombinations
{
    internal readonly record struct Option(ulong Mask, int Band, int Total);
    private readonly Dictionary<string, ulong> _bits;
    private readonly Dictionary<string, int> _impact;
    private readonly Dictionary<string, Option[]> _options = [];
    public static readonly Lazy<ChaosCombinations> Shared = new(() => new(ChaosRules.Current));

    private ChaosCombinations(ChaosRules rules)
    {
        if (rules.Modifiers.Length > 64) throw new InvalidDataException("轮盘修改超出索引容量。");
        _bits = rules.Modifiers.Select((m, i) => (m.Id, bit: 1UL << i)).ToDictionary(x => x.Id, x => x.bit);
        _impact = rules.Modifiers.ToDictionary(m => m.Id, m => m.Impact);
        var movement = Mask(rules.Movement);
        var required = rules.Prerequisites.Select(kv => (Key: _bits[kv.Key], Needs: Mask(kv.Value))).ToArray();
        foreach (var game in rules.Games)
        {
            var exclusive = rules.Exclusive.Concat(rules.GameExclusive.GetValueOrDefault(game.Id) ?? [])
                .Select(Mask).Distinct().ToArray();
            var conflicts = game.Allow.ToDictionary(id => id, id => exclusive.Where(f => (f & _bits[id]) != 0)
                .Aggregate(0UL, (a, b) => a | b));
            List<Option> options = [];
            void Visit(int start, int count, ulong mask, int total)
            {
                int band = Array.FindIndex(rules.Bands, limits => total >= limits[0] && total <= limits[1]);
                if (band >= 0 && required.All(pair => (mask & pair.Key) == 0 || (mask & pair.Needs) == pair.Needs))
                    options.Add(new(mask, band, total));
                if (count == rules.MaxModifiers) return;
                for (int i = start; i < game.Allow.Length; i++)
                {
                    var id = game.Allow[i];
                    var next = mask | _bits[id];
                    if ((mask & conflicts[id]) != 0 || BitOperations.PopCount(next & movement) > rules.MaxMovement ||
                        total + _impact[id] > rules.Bands[^1][1]) continue;
                    Visit(i + 1, count + 1, next, total + _impact[id]);
                }
            }
            Visit(0, 0, 0, 0);
            _options.Add(game.Id, options.ToArray());
        }
    }
    public int Impact(string id) => _impact[id];
    public ulong Mask(IEnumerable<string> items) => items.Aggregate(0UL, (mask, id) => mask | _bits[id]);
    public bool Contains(ulong mask, string id) => (mask & _bits[id]) != 0;
    public Option[] For(string game) => _options[game];
}

internal sealed class ChaosDraft
{
    private readonly ChaosRules _rules = ChaosRules.Current;
    private readonly ChaosCombinations _index = ChaosCombinations.Shared.Value;
    private readonly HashSet<string> _games;
    private readonly HashSet<string> _enabled;
    private readonly HashSet<string> _used = [];
    private readonly HashSet<string> _disabled = [];
    private readonly List<ChaosSelection> _past = [];
    private readonly bool _avoidRecent;
    private readonly int[] _weights;
    private readonly Random _rng;
    public ChaosSelection? Current => _past.FirstOrDefault();
    public ChaosSelection? Pending { get; private set; }
    public bool Redraw { get; private set; }
    public bool SwapNext { get; private set; }
    public int RoundsLeft { get; private set; }

    public ChaosDraft(ChaosSettings settings, Random rng)
    {
        ChaosOptions.Validate(settings);
        _rng = rng;
        _games = new(settings.Games ?? _rules.Games.Select(g => g.Id).ToArray());
        _enabled = new(settings.Modifiers ?? _rules.Modifiers.Select(m => m.Id).ToArray());
        _weights = settings.Weights ?? _rules.Presets["标准轮盘"];
        _avoidRecent = settings.AvoidRecent;
    }

    public bool Allowed(string key) => !_disabled.Contains(key) && (_games.Contains(key) || _enabled.Contains(key));
    public bool CanStart(DrawConditions env) => _rules.Games.Any(g => Allowed(g.Id) && env.Accept(g));

    internal bool Disable(string id, DrawConditions env)
    {
        if (!Allowed(id) || Pending?.Game.Id == id || Pending?.Items.Contains(id) == true) return false;
        if (_games.Contains(id) && !_rules.Games.Any(g => g.Id != id && Allowed(g.Id) && env.Accept(g))) return false;
        return _disabled.Add(id);
    }

    internal bool RequestRedraw(DrawConditions env)
    {
        if (Redraw || !CanStart(env)) return false;
        Pending = null;
        Redraw = true;
        return true;
    }

    private ulong AllowedMask(DrawConditions env)
    {
        var mask = _index.Mask(_enabled.Where(Allowed));
        if (!env.Space) mask &= ~_index.Mask(_rules.Requires["space"]);
        if (!env.FriendlyFire) mask &= ~_index.Mask(_rules.Requires["friendlyFire"]);
        if (!env.Shop) mask &= ~_index.Mask(_rules.Requires["shop"]);
        if (!env.Head) mask &= ~_index.Mask(["M10"]);
        if (!env.Native) mask &= ~_index.Mask(["W04", "G04", "G05", "G09", "G10"]);
        if (!env.Effects) mask &= ~_index.Mask(["W01", "W02", "W04", "W12", "W14", "W17", "W18", "M10"]);
        return mask;
    }

    public ChaosSelection? Exact(string id, string[] items, DrawConditions env)
    {
        var game = _rules.Games.FirstOrDefault(g => g.Id == id);
        if (game == null || !Allowed(id) || !env.Accept(game) || items.Any(k => !Allowed(k))) return null;
        int band = _rules.Band(game, items, env.Space, env.Shop, env.FriendlyFire);
        if (band < 0 || (_index.Mask(items) & ~AllowedMask(env)) != 0) return null;
        return new(game, [.. items], band, band, items.Sum(_index.Impact));
    }

    public bool Schedule(string id, string[] items, DrawConditions env)
    {
        var selection = Exact(id, items, env);
        if (selection == null) return false;
        Redraw = false;
        Pending = selection;
        return true;
    }

    public void Cancel()
    {
        Pending = null;
        Redraw = false;
    }

    public void Reset()
    {
        Cancel();
        _disabled.Clear();
        _past.Clear();
        _used.Clear();
        SwapNext = false;
        RoundsLeft = 0;
    }

    private int RollBand()
    {
        int roll = _rng.Next(100);
        for (int i = 0; i < _weights.Length; i++)
            if ((roll -= _weights[i]) < 0) return i;
        throw new InvalidDataException("抽取权重无效。");
    }

    private T Pick<T>(T[] choices) => choices[_rng.Next(choices.Length)];

    // Match the approved simulator: choose a legal total, then a score and one card
    // of that score among the remaining completions. Never sample an invalid suffix.
    internal ChaosSelection Roll(ChaosRules.Game game, DrawConditions env, int requested)
    {
        ulong allowed = AllowedMask(env);
        var previous = _avoidRecent && Current != null ? _index.Mask(Current.Items) : 0;
        int bestBand = -1, bestOverlap = int.MaxValue;
        List<ChaosCombinations.Option> candidates = [];
        foreach (var option in _index.For(game.Id))
        {
            if (option.Band > requested || option.Band < bestBand || (option.Mask & ~allowed) != 0) continue;
            int overlap = BitOperations.PopCount(option.Mask & previous);
            if (option.Band == bestBand && overlap > bestOverlap) continue;
            if (option.Band > bestBand || overlap < bestOverlap)
            {
                bestBand = option.Band;
                bestOverlap = overlap;
                candidates.Clear();
            }
            candidates.Add(option);
        }
        var totals = candidates.Select(o => o.Total).Distinct().ToArray();
        ChaosSelection Attempt()
        {
            int total = Pick(totals);
            var pool = candidates.Where(o => o.Total == total).ToList();
            List<string> result = [];
            int points = 0;
            while (points < total)
            {
                ulong available = pool.Aggregate(0UL, (mask, o) => mask | o.Mask) & ~_index.Mask(result);
                var options = game.Allow.Where(id => _index.Contains(available, id)).ToArray();
                int impact = Pick(options.Select(_index.Impact).Distinct().ToArray());
                string next = Pick(options.Where(id => _index.Impact(id) == impact).ToArray());
                result.Add(next);
                points += impact;
                pool.RemoveAll(o => !_index.Contains(o.Mask, next));
            }
            return new(game, result.ToArray(), requested, bestBand, total);
        }
        var best = Attempt();
        if (!_avoidRecent || _past.Count == 0 || bestBand == 0) return best;
        double Usage(ChaosSelection s) => s.Items.Average(id => _past.Count(p => p.Items.Contains(id)));
        for (int i = 1; i < 3; i++)
        {
            var other = Attempt();
            if (Usage(other) < Usage(best)) best = other;
        }
        return best;
    }

    public ChaosSelection? Next(DrawConditions env)
    {
        if (SwapNext) return Current;
        if (Pending != null) return Exact(Pending.Game.Id, Pending.Items, env);
        if (!Redraw && RoundsLeft > 0 && Current != null && Exact(Current.Game.Id, Current.Items, env) != null) return Current;
        var game = ChooseGame(env);
        return game == null ? null : Roll(game, env, RollBand());
    }

    internal ChaosRules.Game? ChooseGame(DrawConditions env, string[]? required = null)
    {
        var playable = _rules.Games.Where(g => Allowed(g.Id) && env.Accept(g) &&
            (required == null || Exact(g.Id, required, env) != null)).ToArray();
        if (playable.Length == 0) return null;
        if (!_avoidRecent) return Pick(playable);
        var deck = playable.Where(g => !_used.Contains(g.Id)).ToArray();
        if (deck.Length == 0)
        {
            deck = playable.Length > 1 ? playable.Where(g => g.Id != Current?.Game.Id).ToArray() : playable;
        }
        return Pick(deck);
    }

    // Commit only after the game and all modifiers have installed successfully.
    public void Commit(ChaosSelection selection, int interval, DrawConditions env)
    {
        if (SwapNext || ReferenceEquals(selection, Current))
        {
            SwapNext = false;
            RoundsLeft = Math.Max(0, RoundsLeft - 1);
            return;
        }
        if (Pending == null && _used.Contains(selection.Game.Id) &&
            !_rules.Games.Any(g => Allowed(g.Id) && env.Accept(g) && !_used.Contains(g.Id)))
            _used.Clear();
        Cancel();
        _used.Add(selection.Game.Id);
        _past.Insert(0, selection);
        if (_past.Count > _rules.Games.Length) _past.RemoveAt(_past.Count - 1);
        SwapNext = selection.Game.Id == "F05";
        RoundsLeft = SwapNext ? 1 : interval - 1;
    }
}
