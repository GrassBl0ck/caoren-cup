using System.Text.Json;
using System.Text.Json.Serialization;

namespace CaorenCup.Gamemodes.Chaos;

public sealed class ChaosEffect
{
    public required string Kind { get; init; }
    public Dictionary<string, decimal> Values { get; init; } = [];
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
    public required string Name { get; init; }
    public required string Family { get; init; }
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
                || rule.Tags.Distinct().Count() != rule.Tags.Length || rule.Tags.Any(t => !pool.Limits.ContainsKey(t))
                || (rule.Enabled && rule.Effects.Length == 0 && rule.Cycle.Length == 0)
                || rule.Cycle.Length == 1 || rule.Cycle.Any(p=>p.Seconds is < 1 or > 90 || p.Effects.Length+p.OnElapsed.Length==0 || string.IsNullOrWhiteSpace(p.Label) || p.OnElapsed.Any(e=>e.Kind!="pulseStep")))
                throw new InvalidDataException($"修改条目无效：{rule.Id}");
            foreach (var effect in rule.Effects.Concat(rule.Cycle.SelectMany(p=>p.Effects.Concat(p.OnElapsed)))) ChaosParameters.Validate(effect);
        }
        return pool;
    }

    public IReadOnlyList<ChaosRule>? Draw(int count, IReadOnlySet<string> previous, Func<ChaosRule,bool> eligible, Random rng, IReadOnlySet<string>? environment=null)
    {
        if (count < 1 || count > 8) return null;
        var families = Rules.Where(rule => rule.Enabled && !previous.Contains(rule.Id) && eligible(rule))
            .GroupBy(rule => rule.Family).Select(g => g.ToArray()).ToArray();
        var resources=families.SelectMany(x=>x).ToDictionary(r=>r.Id,r=>r.Resources().ToHashSet());
        rng.Shuffle(families);
        foreach (var family in families) rng.Shuffle(family);
        var picked = new List<ChaosRule>(count);
        var attempts = 0;
        return Search(0) ? picked.ToArray() : null;

        bool Search(int start)
        {
            if (picked.Count == count) return environment==null || picked.All(r=>r.Requires.All(t=>
                environment.Contains(t) || picked.Any(other=>other.Supplies.Contains(t))));
            // Bounded per game-thread draw, including pathological custom catalogs.
            for (int i = start; i <= families.Length - (count - picked.Count); i++)
            {
                foreach (var candidate in families[i])
                {
                    if (++attempts > 30000) return false;
                    if (picked.Any(existing => existing.Conflicts.Contains(candidate.Id)
                        || candidate.Conflicts.Contains(existing.Id) || resources[existing.Id].Overlaps(resources[candidate.Id]))) continue;
                    if (candidate.Tags.Any(tag => picked.Count(r => r.Tags.Contains(tag)) >= Limits[tag])) continue;
                    picked.Add(candidate);
                    if (Search(i + 1)) return true;
                    picked.RemoveAt(picked.Count - 1);
                }
            }
            return false;
        }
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
            ["friendly"]=new(){["scale"]=new(-1,1)}, ["esp"]=new(){["range"]=new(100,1000,true),["aim"]=new(0,1,true)},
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
