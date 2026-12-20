namespace CaorenCup.Features;

// A scope follows the team rather than taking a snapshot of its current occupants.
// Individual scopes use the controller handle including its serial, never a reusable slot.
internal readonly record struct ClassicTarget(byte Team, uint Controller = 0)
{
    public bool Matches(byte team, uint controller) =>
        team is 2 or 3 && (Controller != 0 ? Controller == controller : Team == 0 || Team == team);

    public static bool TryGroup(string arg, out ClassicTarget target)
    {
        target = arg.ToLowerInvariant() switch
        {
            "all" => new(0), "t" => new(2), "ct" => new(3), _ => new(255)
        };
        return target.Team != 255;
    }
}

internal sealed record ClassicRule(int Id, string Key, string Title);
internal sealed record ClassicSelection(ClassicRule Rule, ClassicTarget Target, int Tick);

internal sealed class ClassicPresetRules
{
    public static readonly ClassicRule[] Catalog =
    [
        new(2, "headshot", "仅爆头有效"), new(3, "nohead", "仅腿脚命中有效"),
        new(4, "5szeus", "电击枪五秒充能"), new(6, "eleclow", "普通电击局"),
        new(8, "decoy", "诱饵弹砸人"), new(9, "fireandnade", "手雷与燃烧弹"),
        new(11, "smoke", "烟雾缭绕"), new(13, "laoda", "牢大 I"),
        new(14, "laoda2", "牢大 II"), new(15, "cjr2", "高减伤、慢回耐"), new(16, "bounce", "撞墙反弹"),
        new(17, "cjr1", "落地耗耐"), new(18, "cjr3", "高重力高跳"),
        new(19, "cjr4", "禁止跳跃"), new(20, "fly", "高跳免摔"),
        new(21, "flyshoot", "高跳精准射击"), new(22, "highgravity", "高重力"),
        new(23, "lowgravity", "低重力免摔"), new(25, "gravity_wave", "重力循环"),
        new(26, "huabing", "滑冰"), new(28, "tjfr", "跳狙飞人")
    ];

    private readonly List<ClassicSelection> _entries = [];
    private ClassicSelection? _temporary;
    internal bool Overrides(ClassicRule rule) => _temporary?.Rule == rule;
    public bool Active => _temporary != null || _entries.Count != 0;

    public Action Override(ClassicRule rule, int tick)
    {
        var selected = new ClassicSelection(rule, new ClassicTarget(0), tick);
        _temporary = selected;
        return () => { if (ReferenceEquals(_temporary, selected)) _temporary = null; };
    }
    public static ClassicRule? Find(string key) => Catalog.FirstOrDefault(r =>
        r.Key.Equals(key, StringComparison.OrdinalIgnoreCase) || r.Id.ToString() == key);
    public ClassicSelection? For(byte team, uint controller) =>
        _temporary is { } active && active.Target.Matches(team, controller) ? active :
        _entries.FindLast(entry => entry.Target.Matches(team, controller));
    public void Set(ClassicRule rule, ClassicTarget target, int tick)
    {
        _entries.RemoveAll(entry => entry.Target == target);
        _entries.Add(new(rule, target, tick));
    }
    public bool Remove(ClassicRule rule) => _entries.RemoveAll(entry => entry.Rule.Id == rule.Id) > 0;
    public void Disconnect(uint controller) => _entries.RemoveAll(e => e.Target.Controller == controller && controller != 0);
    public void Clear() { _temporary = null; _entries.Clear(); }

    // 36 phases; the extra phases are endpoint dwells (600 simulation ticks per phase).
    public static int WaveGravity(int elapsedTicks)
    {
        int phase = Math.Max(0, elapsedTicks) / 600 % 36;
        return phase switch
        {
            0 or 35 => 800,
            <= 17 => 800 - (phase - 1) * 100,
            18 or 19 => -800,
            _ => -800 + (phase - 19) * 100
        };
    }

    public static float? Gravity(ClassicSelection selection, int tick) => selection.Rule.Id switch
    {
        18 => 3000, 22 => 1600, 23 => 200, 25 => WaveGravity(tick - selection.Tick), _ => null
    };
    // A live trace supplies the most precise group. Damage without a trace can still
    // carry the hit group on the engine damage event itself.
    public static int HitGroup(int traced, int recorded) => traced > 0 ? traced : recorded;
    public static float DamageFactor(int attacker, int victim, bool bullet, int hitGroup, bool he, bool fire, bool fall)
    {
        if ((bullet && attacker == 2 && hitGroup != 1) || (attacker == 3 && hitGroup is not (6 or 7))) return 0;
        float outgoing = (attacker, he, fire) switch
        {
            (14, true, _) => .35f, (9, true, _) => .25f, (9, _, true) => .75f, (11, true, _) => .13f, _ => 1f
        };
        float incoming = victim switch
        {
            13 or 14 when bullet => .1f, 13 or 14 when fire => .125f,
            15 when bullet || he => .15f, 15 when fire => .25f,
            16 when fall => .05f, 18 when fall => .625f,
            20 or 21 or 23 or 28 when fall => 0f, _ => 1f
        };
        return incoming * outgoing;
    }
}
