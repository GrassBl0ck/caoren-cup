using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CaorenCup.Gamemodes.Chaos;

public sealed class ChaosEffect
{
    public required string Kind { get; init; }
    public Dictionary<string, decimal> Values { get; init; } = [];

    // The temporary medic must work even if the optional visual observer is absent.
    internal string ServiceKey(string ruleId) => (ruleId, Kind) switch
    {
        ("H11", "friendly") => "friendly:H11",
        ("G13", "classic") => "classic:G13",
        _ => Kind
    };
}

public sealed class ChaosPhase
{
    public required int Seconds { get; init; }
    public required string Label { get; init; }
    public required ChaosEffect[] Effects { get; init; }
    public ChaosEffect[] OnElapsed { get; init; } = [];
}

public sealed class ChaosRule
{
    public required string Id { get; init; }
    public int Impact { get; init; } = 1; // Legacy custom pools had no rating.
    public required string Name { get; init; }
    public required string Family { get; init; }
    public string? VariantGroup { get; init; } // Ticket sharing only; Family still controls mutual exclusion.
    public required string Description { get; init; }
    // Optional for compatibility with previously installed and custom catalogs.
    public string Category { get; init; } = "";
    public string Summary { get; init; } = "";
    public string HudTitle { get; init; } = "";
    public bool Enabled { get; init; }
    public string DisabledReason { get; init; } = "";
    public string[] Conflicts { get; init; } = [];
    public string[] Tags { get; init; } = [];
    public string[] Requires { get; init; } = [];
    public string[] Supplies { get; init; } = [];
    public ChaosEffect[] Effects { get; init; } = [];
    public ChaosPhase[] Cycle { get; init; } = [];
    // A shop tag describes the map, not what the current loadout lets a player use.
    // Check both directions, including custom modifiers and older deployed catalogs.
    internal bool Blocks(ChaosRule other)
    {
        if (Conflicts.Contains(other.Id)) return true;
        static bool GrenadeTag(string key) => key is "grenades" or "smoke" or "fire" or "he";
        foreach (var limit in Effects)
        {
            if (limit.Kind != "restrict") continue;
            int mode = (int)limit.Values["value"];
            if (other.Requires.Any(GrenadeTag) || other.Supplies.Any(GrenadeTag)) return true;
            if (mode is 2 or 3 && other.Requires.Contains("taser")) return true;
            if (mode == 3 && (other.Requires.Any(key => key is "shop" or "buyArmor" or "friendlyDamage") ||
                other.Category is "射击" or "投掷" or "装备" or "生命" || other.Family == "受击位移")) return true;
        }
        return false;
    }

    internal IEnumerable<string> Resources() {
        foreach(var e in Effects.Concat(Cycle.SelectMany(s=>s.Effects.Concat(s.OnElapsed)))) {
            if(e.Kind=="cvar") { foreach(var key in e.Values.Keys) yield return "cvar:"+key; }
            else {
                yield return e.Kind switch { "pulseStep"=>"pulse","pop"=>"push","revive"=>"death",_=>e.Kind };
                if(e.Kind=="plant") { yield return "cvar:mp_plant_c4_anywhere"; yield return "cvar:mp_c4timer"; }
                if(e.Kind=="firearea") { yield return "cvar:inferno_damage"; yield return "cvar:inferno_max_range"; yield return "cvar:inferno_max_range_ct"; }
            }
        }
    }
}

public readonly record struct ChaosCountRange(int Minimum, int Maximum)
{
    internal const string Automatic = "auto";

    internal static bool TryParse(string value, out ChaosCountRange? range)
    {
        range = null;
        if (value.Equals(Automatic, StringComparison.OrdinalIgnoreCase)) return true;
        int dash = value.IndexOf('-');
        if (dash < 0 ||
            !int.TryParse(value.AsSpan(0, dash), NumberStyles.None, CultureInfo.InvariantCulture, out var min) ||
            !int.TryParse(value.AsSpan(dash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var max) ||
            min < 1 || max < min) return false;
        range = new(min, max);
        return true;
    }
}

public sealed class ChaosPool
{
    public int Schema { get; init; }
    public Dictionary<string, int> Limits { get; init; } = [];
    public Dictionary<string, string[]> MapTags { get; init; } = [];
    public required ChaosRule[] Rules { get; init; }

    public static ChaosPool Read(string path)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };
        var pool = JsonSerializer.Deserialize<ChaosPool>(File.ReadAllText(path), options)
            ?? throw new InvalidDataException("修改池为空。");
        if (pool.Schema != 1 || pool.Rules.Length == 0 || pool.Limits.Any(x => x.Value < 1))
            throw new InvalidDataException("修改池版本、额度或清单无效。");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in pool.Rules)
        {
            if (string.IsNullOrWhiteSpace(rule.Id) || !ids.Add(rule.Id) || string.IsNullOrWhiteSpace(rule.Family)
                || string.IsNullOrWhiteSpace(rule.Name) || rule.Conflicts.Contains(rule.Id)
                || (rule.VariantGroup != null && string.IsNullOrWhiteSpace(rule.VariantGroup))
                || rule.Impact is < 1 or > 5 || rule.Tags.Distinct().Count() != rule.Tags.Length || rule.Tags.Any(t => !pool.Limits.ContainsKey(t))
                || (rule.Enabled && rule.Effects.Length == 0 && rule.Cycle.Length == 0)
                || rule.Cycle.Length == 1 || rule.Cycle.Any(p=>p.Seconds is < 1 or > 90 || p.Effects.Length+p.OnElapsed.Length==0 || string.IsNullOrWhiteSpace(p.Label) || p.OnElapsed.Any(e=>e.Kind!="pulseStep")))
                throw new InvalidDataException($"修改条目无效：{rule.Id}");
            foreach (var effect in rule.Effects.Concat(rule.Cycle.SelectMany(p=>p.Effects.Concat(p.OnElapsed)))) ChaosParameters.Validate(effect);
        }
        return pool;
    }

    internal static double TicketsPerVariant(int count) => count switch
    {
        < 1 => throw new ArgumentOutOfRangeException(nameof(count)),
        1 => 1,
        2 => 1.5 / 2,
        3 => 2.0 / 3,
        4 => 2.25 / 4,
        _ => 2.5 / count
    };

    public IReadOnlyList<ChaosRule>? Draw(int budget, IReadOnlySet<string> previous, Func<ChaosRule, bool> eligible,
        Random rng, IReadOnlySet<string>? environment = null, bool requireFollowingGroup = false,
        ChaosCountRange? countRange = null, bool? ensureDisjointNext = null, IReadOnlyList<string>? preferred = null)
    {
        if (budget < 1) return null;
        int minimum = countRange?.Minimum ?? 1;
        int maximum = countRange?.Maximum ?? budget;
        if (minimum < 1 || maximum < minimum || budget < minimum || 5L * maximum < budget) return null;
        // Budget, map, previous group and dead ends do not redistribute a missing variant's ticket.
        var tickets = Rules.Where(r => r.Enabled && r.VariantGroup != null)
            .GroupBy(r => r.VariantGroup!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => TicketsPerVariant(g.Count()), StringComparer.Ordinal);
        var rules = Rules.Where(r => r.Enabled && r.Impact <= budget && eligible(r)).ToArray();
        var resources = rules.ToDictionary(r => r.Id, r => r.Resources().ToHashSet());
        var indices = rules.Select((r, i) => (r.Id, i)).ToDictionary(x => x.Id, x => x.i);
        static InvalidOperationException TooComplex() => new("组合搜索达到本次工作量限制，未抽取部分词条；请调整预算或词条池。");
        int states = 0;
        BudgetCompletion? completion = null;
        var source = rules.Where(r => !previous.Contains(r.Id)).ToArray();
        if (requireFollowingGroup && budget > rules.Length / 2)
        {
            if (Capacity(rules, 2) < 2L * budget) return null;
            // Start validation needs any disjoint pair, not a random live draw. Build both
            // sides together first, so the first group cannot consume all of the second's options.
            var blocked = rules.ToDictionary(r => r, r => rules.Where(other => !Compatible(r, other)).ToHashSet());
            // Validation needs a reproducible witness, not a lucky seed from a live draw.
            var probe = new Random(0);
            bool Fits(List<ChaosRule> group, ChaosRule candidate) =>
                group.Count < maximum && !group.Any(blocked[candidate].Contains) &&
                candidate.Tags.All(t => group.Count(r => r.Tags.Contains(t)) < Limits[t]);
            bool Complete(List<ChaosRule>[] pair) =>
                pair.All(g => g.Count >= minimum && g.Sum(r => r.Impact) == budget && HasSupplies(g));
            for (int attempt = 0; attempt < 32; attempt++)
            {
                var groups = new[] { new List<ChaosRule>(), new List<ChaosRule>() };
                var remaining = new[] { budget, budget };
                var order = rules.ToArray();
                probe.Shuffle(order);
                double price = (attempt % 8) * 0.035;
                var ranked = order.OrderByDescending(r => r.Impact / (1 + price * blocked[r].Count)).ToArray();
                void Fill(List<ChaosRule>[] pair, int[] free)
                {
                    foreach (var candidate in ranked)
                    {
                        if (pair[0].Contains(candidate) || pair[1].Contains(candidate)) continue;
                        int first = free[0] >= free[1] ? 0 : 1;
                        for (int choice = 0; choice < 2; choice++)
                        {
                            int side = choice == 0 ? first : 1 - first;
                            if (candidate.Impact > free[side] || side == 0 && previous.Contains(candidate.Id)
                                || !Fits(pair[side], candidate)) continue;
                            pair[side].Add(candidate);
                            free[side] -= candidate.Impact;
                            break;
                        }
                    }
                }
                Fill(groups, remaining);
                if (Complete(groups)) return groups[0];

                // Tight pairs can strand both sides one point short. Move one card,
                // evict its conflicts and refill both sides without relaxing a limit.
                if (remaining.Sum() > 10) continue;
                for (int step = 0; step < 256; step++)
                {
                    int side = probe.Next(2);
                    var card = order[probe.Next(order.Length)];
                    if (groups[side].Contains(card) || side == 0 && previous.Contains(card.Id)) continue;
                    List<ChaosRule>[] trial = [[.. groups[0]], [.. groups[1]]];
                    trial[1 - side].Remove(card);
                    var target = trial[side];
                    target.RemoveAll(blocked[card].Contains);
                    foreach (var tag in card.Tags)
                    {
                        var tagged = target.Where(r => r.Tags.Contains(tag)).ToArray();
                        if (tagged.Length >= Limits[tag]) target.Remove(tagged[probe.Next(tagged.Length)]);
                    }
                    while (target.Count >= maximum || target.Sum(r => r.Impact) + card.Impact > budget)
                        target.RemoveAt(probe.Next(target.Count));
                    target.Add(card);
                    var free = trial.Select(g => budget - g.Sum(r => r.Impact)).ToArray();
                    Fill(trial, free);
                    if (free.Sum() > remaining.Sum()) continue;
                    if (Complete(trial)) return trial[0];
                    groups = trial;
                    remaining = free;
                }
            }
        }
        return FindGroup(source, requireFollowingGroup || (ensureDisjointNext ?? countRange.HasValue));

        bool Compatible(ChaosRule a, ChaosRule b) =>
            a.Family != b.Family && !a.Blocks(b) && !b.Blocks(a)
            && !resources[a.Id].Overlaps(resources[b.Id]);

        bool HasSupplies(List<ChaosRule> group) => environment == null || group.All(r =>
            r.Requires.All(key => environment.Contains(key) || group.Any(other => other.Supplies.Contains(key))));

        static long Capacity(ChaosRule[] choices, int groups) => choices.GroupBy(r => r.Family)
            .Sum(g => g.OrderByDescending(r => r.Impact).Take(groups).Sum(r => (long)r.Impact));

        IReadOnlyList<ChaosRule>? FindGroup(ChaosRule[] source, bool checkNext)
        {
            if (budget > source.Length / 2 && Capacity(source, 1) < budget) return null;
            var picked = new List<ChaosRule>();
            var usedTags = new Dictionary<string, int>();
            var dead = new HashSet<BigInteger>();
            return Search(budget, source, 0) ? picked.ToArray() : null;

            bool Search(int remaining, ChaosRule[] available, BigInteger mask)
            {
                if (remaining == 0)
                {
                    if (picked.Count < minimum || !HasSupplies(picked)) return false;
                    if (!checkNext) return true;
                    var excluded = picked.Select(r => r.Id).ToHashSet();
                    return FindGroup(rules.Where(r => !excluded.Contains(r.Id)).ToArray(), false) != null;
                }
                int free = maximum - picked.Count;
                int needed = Math.Max(0, minimum - picked.Count);
                if (free == 0 || remaining > 5L * free || remaining < needed || available.Length < needed)
                    return false;
                if (dead.Contains(mask)) return false;
                // Never skip an unproven branch and silently bias the draw on a pathological custom pool.
                if (++states > 4096) throw TooComplex();
                var candidates = available.Where(r => r.Impact <= remaining).ToArray();
                long capacity = Capacity(candidates, 1);
                if (capacity >= remaining && budget > 20 && remaining > candidates.Length / 2
                    && (states >= 32 || budget * 4L >= rules.Length * 3L || remaining * 4L > capacity * 3L))
                {
                    completion ??= new BudgetCompletion(rules, Limits, environment, Compatible);
                    if (!completion.CanReach(remaining, candidates, picked, usedTags)) return false;
                }
                if (capacity >= remaining && (environment == null || picked.All(r => r.Requires.All(key =>
                    environment.Contains(key) || picked.Any(t => t.Supplies.Contains(key)) || candidates.Any(t => t.Supplies.Contains(key))))))
                {
                    // Only tier selection is uniform. Backtracking skips infeasible cards without
                    // increasing the odds of cards with more possible completions.
                    var tiers = candidates.GroupBy(r => r.Impact).Select(g => g.ToArray()).ToArray();
                    if (requireFollowingGroup)
                        Array.Sort(tiers, (a, b) => b[0].Impact.CompareTo(a[0].Impact));
                    else
                        rng.Shuffle(tiers);
                    // Scheduled openings prefer their original cards in order, but
                    // use the same legality checks and exact-budget backtracking.
                    // A missing companion must not discard a playable main card.
                    int Priority(ChaosRule card)
                    {
                        for (int i = 0; i < preferred!.Count; i++)
                            if (preferred[i] == card.Id) return i;
                        return int.MaxValue;
                    }
                    if (preferred != null) tiers = tiers.OrderBy(t => t.Min(Priority)).ToArray();
                    foreach (var tier in tiers)
                    {
                        // Independent exponential keys give a weighted order without replacement.
                        // Removing dead ends preserves the ticket ratio among the surviving cards.
                        var ordered = tier.OrderBy(r => -Math.Log(1.0 - rng.NextDouble()) /
                            (r.VariantGroup == null ? 1.0 : tickets[r.VariantGroup]));
                        if (preferred != null) ordered = ordered.OrderBy(Priority);
                        foreach (var next in ordered)
                        {
                            picked.Add(next);
                            foreach (var tag in next.Tags) usedTags[tag] = usedTags.GetValueOrDefault(tag) + 1;
                            var rest = next.Impact == remaining ? [] : candidates.Where(r =>
                                Compatible(r, next)
                                && r.Tags.All(t => usedTags.GetValueOrDefault(t) < Limits[t])).ToArray();
                            if (Search(remaining - next.Impact, rest, mask | (BigInteger.One << indices[next.Id]))) return true;
                            foreach (var tag in next.Tags) usedTags[tag]--;
                            picked.RemoveAt(picked.Count - 1);
                        }
                    }
                }
                dead.Add(mask);
                return false;
            }
        }
    }
}

// For tight budgets, cache the attainable sums of each remaining pool. Excluding a card,
// or including it and removing its conflicts, exhausts every legal unordered combination.
internal sealed class BudgetCompletion
{
    private readonly ChaosRule[] rules;
    private readonly Dictionary<string, int> indices;
    private readonly BigInteger[] blocked, supplies, needs;
    private readonly record struct Quota(int Shift, int Limit, BigInteger Field, BigInteger Members);
    private readonly Dictionary<string, Quota> quotas = [];
    private readonly Dictionary<(BigInteger Open, BigInteger Counts, BigInteger Need, BigInteger Have), BigInteger> memo = [];

    public BudgetCompletion(ChaosRule[] catalog, Dictionary<string,int> limits,
        IReadOnlySet<string>? environment, Func<ChaosRule,ChaosRule,bool> compatible)
    {
        rules = catalog.GroupBy(r => r.Family).SelectMany(g => g).ToArray();
        indices = rules.Select((r,i) => (r.Id,i)).ToDictionary(x => x.Id,x => x.i);
        blocked = new BigInteger[rules.Length];
        needs = new BigInteger[rules.Length];
        supplies = new BigInteger[rules.Length];
        var keys = rules.SelectMany(r => r.Requires).Where(t => environment != null && !environment.Contains(t))
            .Distinct().Select((t,i) => (t,i)).ToDictionary(x => x.t, x => BigInteger.One << x.i);
        int shift = 0;
        foreach (var (tag,limit) in limits)
        {
            int width = (int)BigInteger.Log2(limit) + 1;
            quotas[tag] = new(shift, limit, (BigInteger.One << width) - 1, 0);
            shift += width;
        }
        for (int i=0; i<rules.Length; i++)
        {
            var rule = rules[i];
            for (int j=0; j<rules.Length; j++)
                if (!compatible(rule,rules[j])) blocked[i] |= BigInteger.One << j;
            foreach (var key in rule.Requires) needs[i] |= keys.GetValueOrDefault(key);
            foreach (var key in rule.Supplies) supplies[i] |= keys.GetValueOrDefault(key);
            foreach (var tag in rule.Tags)
            {
                var q = quotas[tag];
                quotas[tag] = q with { Members = q.Members | (BigInteger.One << i) };
            }
        }
    }

    public bool CanReach(int target, ChaosRule[] choices, List<ChaosRule> picked, Dictionary<string,int> used)
    {
        BigInteger open = 0, counts = 0, need = 0, have = 0;
        foreach (var rule in choices) open |= BigInteger.One << indices[rule.Id];
        foreach (var rule in picked) { need |= needs[indices[rule.Id]]; have |= supplies[indices[rule.Id]]; }
        foreach (var (tag,n) in used) counts |= (BigInteger)n << quotas[tag].Shift;
        return ((Sums(open,counts,need & ~have,have) >> target) & 1) != 0;
    }

    private BigInteger Sums(BigInteger open, BigInteger counts, BigInteger need, BigInteger have)
    {
        if (open.IsZero) return need.IsZero ? BigInteger.One : BigInteger.Zero;
        var state = (open,counts,need,have);
        if (memo.TryGetValue(state,out var hit)) return hit;
        if (memo.Count >= 180000) throw new InvalidOperationException("修改池的组合过于复杂，未抽取部分词条；请调整预算或词条池。");
        int i = (int)BigInteger.TrailingZeroCount(open);
        var rest = open ^ (BigInteger.One << i);
        var take = rest & ~blocked[i];
        var nextCounts = counts;
        foreach (var tag in rules[i].Tags)
        {
            var q = quotas[tag];
            nextCounts += BigInteger.One << q.Shift;
            if (((nextCounts >> q.Shift) & q.Field) == q.Limit) take &= ~q.Members;
        }
        var nextHave = have | supplies[i];
        var sums = Sums(rest,counts,need,have) |
            (Sums(take,nextCounts,(need | needs[i]) & ~nextHave,nextHave) << rules[i].Impact);
        memo[state] = sums;
        return sums;
    }
}


// Effect names, writable fields and bounds are code-owned. Catalog entries never contain console commands.
// New numbers or combinations of existing effects require only a new rule in the JSON.
public static class ChaosParameters
{
    public sealed record Field(decimal Min, decimal Max, bool Integer = false);
    public static readonly IReadOnlyDictionary<string, Dictionary<string, Field>> Shapes =
        new Dictionary<string, Dictionary<string, Field>>(StringComparer.Ordinal) {
            ["cvar"] = new() {
                ["sv_gravity"]=new(100,1600), ["sv_jump_impulse"]=new(0,500), ["sv_friction"]=new(1,10),
                ["sv_maxspeed"]=new(120,450), ["sv_falldamage_scale"]=new(0,2),
                ["sv_enablebunnyhopping"]=new(0,1,true), ["sv_autobunnyhopping"]=new(0,1,true),
                ["sv_staminajumpcost"]=new(0,1), ["sv_staminalandcost"]=new(0,1),
                ["mp_damage_headshot_only"]=new(0,1,true), ["mp_damage_scale_t_body"]=new(0,2),
                ["mp_damage_scale_ct_body"]=new(0,2), ["mp_damage_scale_t_head"]=new(0,2),
                ["mp_damage_scale_ct_head"]=new(0,2), ["mp_damage_vampiric_amount"]=new(0,1),
                ["mp_weapon_self_inflict_amount"]=new(0,1), ["sv_hegrenade_damage_multiplier"]=new(0,2),
                ["weapon_accuracy_nospread"]=new(0,1,true), ["sv_disable_radar"]=new(0,1,true),
                ["mp_taser_recharge_time"]=new(-1,120),
                ["sv_min_jump_landing_sound"]=new(0,1000000), ["mp_buytime"]=new(0,45), ["mp_buy_anywhere"]=new(0,1,true)
            },
            ["jump"]=new(){["count"]=new(2,5,true),["push"]=new(-450,450),["ascending"]=new(0,1,true)},
            ["push"]=new(){["horizontal"]=new(-350,350),["vertical"]=new(0,250)},
            ["ammo"]=new(){["bullets"]=new(0,100,true)},
            ["kill"]=new(){["hp"]=new(-80,100,true)},
            ["pulse"]=new(){["seconds"]=new(1,30),["hp"]=new(-50,50,true)},
            ["damage"]=new(){["scale"]=new(0.2m,2),["cap"]=new(0,200,true),["window"]=new(0.1m,5)},
            ["fire"]=new(){["scale"]=new(-1,2)},
            ["smoke"]=new(){["seconds"]=new(1,20),["hp"]=new(-20,20,true)},
            ["ramp"]=new(){["rate"]=new(0,0.1m)},
            ["aura"]=new(){["decay"]=new(0.1m,1),["minimum"]=new(1,40,true)},
            ["death"]=new(){["damage"]=new(1,100,true),["radius"]=new(20,250)},
            ["speed"]=new(){["switch"]=new(50,250),["fire"]=new(50,180)},
            ["accuracy"]=new(){["movement"]=new(0,4),["recoil"]=new(0,2)},
            ["lastlife"]=new(){["seconds"]=new(0.1m,2),["boost"]=new(0,100)},
            ["friendly"]=new(){["scale"]=new(-1,1)}, ["esp"]=new(){["range"]=new(100,1200,true),["aim"]=new(0,1,true)},
            ["quiz"]=new(){["type"]=new(7,7,true),["seconds"]=new(5,15,true)},
            ["classic"]=new(){["id"]=new(1,37,true)},
            ["armor"]=new(){["amount"]=new(0,200,true)}, ["head"]=new(){["scale"]=new(0.5m,2)},
            ["bodycycle"]=new(){["min"]=new(0.65m,1),["max"]=new(1,1.4m),["seconds"]=new(2,15)},
            ["pulseStep"]=new(){["hp"]=new(-30,30,true)},
            ["pop"]=new(){["horizontal"]=new(0,0),["vertical"]=new(80,250),["cooldown"]=new(0.3m,1)},
            ["restrict"]=new(){["value"]=new(1,3,true)}, ["refund"]=new(){["value"]=new(1,100,true)},
            ["belt"]=new(){["value"]=new(1,1,true)}, ["weapon"]=new(){["value"]=new(1,1,true)},
            ["vest"]=new(){["value"]=new(1,1,true)},
            ["size"]=new(){["value"]=new(70,130,true)},
            ["cash"]=new(){["scale"]=new(1,3)}, ["revive"]=new(){["wait"]=new(1,4),["hp"]=new(10,80,true)},
            ["firearea"]=new(){["range"]=new(1,1.5m),["damage"]=new(.5m,1)},
            ["plant"]=new(){["fuse"]=new(35,60,true)},
            ["shot"]=new(){["kind"]=new(0,3,true)}
        };

    public static void Validate(ChaosEffect effect)
    {
        if (!Shapes.TryGetValue(effect.Kind, out var fields) || effect.Values.Count == 0 ||
            effect.Kind != "cvar" && effect.Values.Count != fields.Count)
            throw new InvalidDataException($"未知或不完整的效果：{effect.Kind}");
        foreach (var (key,value) in effect.Values)
            if (!fields.TryGetValue(key, out var field) || value < field.Min || value > field.Max ||
                field.Integer && decimal.Truncate(value) != value)
                throw new InvalidDataException($"无效效果参数：{effect.Kind}.{key}={value}");
    }
}
