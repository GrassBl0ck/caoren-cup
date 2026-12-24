using CaorenCup.Contracts;
using System.Globalization;

namespace CaorenCup.Features.InGameMenu;

internal readonly record struct HudEffectItem(string Text, string Icon, string Tone = "",
    string Clock = "");

internal static class HudEffectsPresentation
{
    internal const int Capacity = 3;

    // The upper strip occupies 14–23% of the screen. Move it only when a saved
    // combat bar intersects it, and never into the blind mask or the Chaos reel.
    internal static bool UseLowerStrip(CombatHudLayout layout, bool blind)
    {
        static bool Intersects(HudPoint point, int top) =>
            point.Y * .84 < top + 9 && point.Y * .84 + 16 > top;

        bool Occupied(int top) => Intersects(layout.Buffs, top) ||
            Intersects(layout.Skills, top) || Intersects(layout.Intel, top);

        return !blind && Occupied(14) && !Occupied(62);
    }

    internal static IReadOnlyList<HudEffectItem> Build(IReadOnlyList<VisualEffect> snapshot,
        VisualPlayer viewer, float now, long randomRound, long chaosRound)
    {
        if (snapshot.Count == 0) return [];
        var current = new Dictionary<(string Key, string State), VisualEffect>();
        foreach (var effect in snapshot)
        {
            if (!Eligible(effect, viewer, now, randomRound, chaosRound)) continue;
            var id = (effect.Key, effect.State);
            // Repeated ticks are a single cue, not a sum of historical damage.
            if (!current.TryGetValue(id, out var prior) || prior.ExpiresAt <= effect.ExpiresAt)
                current[id] = effect;
        }

        var result = new List<HudEffectItem>(Math.Min(current.Count, Capacity));
        foreach (var effect in current.Values.OrderBy(Priority))
        {
            if (Describe(effect) is not { } item) continue;
            var clock = effect.Phase != VisualPhase.Pulse && Timed(effect)
                ? Countdown(effect.ExpiresAt - now) : "";
            result.Add(item with { Clock = clock });
            if (result.Count == Capacity) break;
        }
        return result;
    }

    // Short action constraints take precedence over reminders and persistent rules.
    private static int Priority(VisualEffect effect) => effect.State switch
    {
        "root" or "shield" or "up" or "wait" or "weak" or "vortex" or "damage" or "reveal" or "scan" or "exposed" => 0,
        "hidden" or "sealed" or "invalid" => 1,
        "preview" or "swap" or "rewind" or "blocked" or "bleed" or "heal" => 2,
        _ when effect.Critical => 2,
        _ when Timed(effect) => 3,
        _ => 4
    };

    private static bool Eligible(VisualEffect effect, VisualPlayer viewer, float now, long randomRound, long chaosRound)
    {
        var round = effect.Mode switch { "random" => randomRound, "chaos" => chaosRound, _ => 0 };
        if (round == 0 || effect.Round != round || effect.Phase == VisualPhase.End ||
            effect.Channel != VisualChannel.Hud || effect.Audience == VisualAudience.Scene ||
            !float.IsFinite(effect.ExpiresAt) || effect.ExpiresAt <= now || !float.IsFinite(effect.Value) ||
            effect.Player is not { } owner) return false;

        if (effect.Audience == VisualAudience.Attacker && !effect.VisibilityConfirmed) return false;
        if (effect.Key == "head_only" && (effect.Audience != VisualAudience.Attacker ||
            effect.State != "blocked" || !effect.VisibilityConfirmed)) return false;
        if (effect.State == "wait")
            return effect.Key is "death_return" or "H07" && effect.Audience == VisualAudience.Self &&
                owner == (viewer with { Pawn = 0 });
        // Team entries have already been filtered by F; their owner is the team reference.
        return owner.Pawn != 0 && (owner == viewer ||
            effect.Audience == VisualAudience.Team && effect.Key != "shadow_cloak");
    }

    private static bool Timed(VisualEffect effect) => effect.State is
        "scan" or "exposed" or "active" or "shield" or "root" or "wait" or "vortex" or "placed" or "overdrive" or "weak" or "bleed" or
        "speed" or "halve" or "hidden" or "regen" or "resist" or "next_heal" or "next_damage" or
        "phase" or "gravity" or "vulnerability" or "attack" or "vulnerable";

    private static string Countdown(float seconds)
    {
        if (seconds > 999) return "";
        // Round up: an active effect must never show 0.0s.
        return seconds <= 10
            ? (MathF.Ceiling(seconds * 10) / 10).ToString("0.0", CultureInfo.InvariantCulture) + "s"
            : MathF.Ceiling(seconds).ToString(CultureInfo.InvariantCulture) + "s";
    }

    private static string Number(float value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static HudEffectItem? Describe(VisualEffect e)
    {
        var amount = e.Value == 0 ? "" : Number(Math.Abs(e.Value));
        return (e.Key, e.State) switch
        {
            ("death_insurance" or "H05" or "H14" or "E07", "shield") => new("无敌", "rb_category_defense", "Guard"),
            ("death_return" or "H07", "wait") => new("等待返场", "death_return", "Guard"),
            ("black_hole", "vortex") => new(e.Value > 0 ? $"黑洞 {amount}杀" : "黑洞", "black_hole", "Guard"),
            ("quick_scrape" or "M18", "up") => new("被击飞", "extra_jump", "Motion"),
            ("hit_swap", "swap") => new("位置交换", "hit_swap", "Motion"),
            ("damage_rewind", "rewind") => new("已回溯", "damage_rewind", "Motion"),
            ("root_bomb", "root") => new("定身", "root_bomb", "Frost"),
            ("head_only", "blocked") => new("身体命中无效", "head_only", "Danger"),
            ("duel_domain", "sealed") => new("强化被封印", "duel_domain", "Danger"),
            ("duel_domain", "active") => new("单挑领域", "duel_domain", "Guard"),
            ("wager", "exposed") => new("悬赏 · 远距暴露", "wager", "Danger"),
            ("combat_insight", "scan") => new("即将被扫描", "combat_insight", "Danger"),
            ("lifesteal", "active") => new("嗜血", "lifesteal", "Guard"),
            ("battering_ram", "ready") => new("冲撞就绪", "battering_ram", "Motion"),
            ("earth_wall", "preview") => new("掩体预览", "earth_wall", "Motion"),
            ("earth_wall", "invalid") => new("无法放置", "earth_wall", "Danger"),
            ("earth_wall", "placed") => new("掩体剩余", "earth_wall"),
            ("combat_overdrive", "overdrive") => new("超载", "combat_overdrive", "Guard"),
            ("combat_overdrive", "weak") => new("虚弱 · 轮廓暴露", "half_life", "Danger"),
            ("gun_bleed", "bleed") => new("流血", "half_life", "Danger"),
            ("first_strike", "attack") => new("先手增伤", "first_strike", "Guard"),
            ("first_strike", "vulnerable") => new("先手易伤", "half_life", "Danger"),
            ("half_life", "halve") => new("生命将折半", "half_life", "Danger"),
            ("shadow_cloak", "hidden") => new("隐身", "shadow_cloak", "Motion"),
            ("shadow_cloak", "reveal") => new("已显形", "rb_category_control", "Danger"),
            ("H14", "speed") => new("加速", "knife_sprint", "Motion"),

            ("G03" or "G10", "heal") => new("烟疗", "smoke_plus", "SmokeHeal"),
            ("G04", "damage") => new("中毒", "smoke_poison", "SmokePoison"),
            ("toxic_smoke", "heal") => new("烟疗", "pocket_medkit", "Recovery"),
            ("toxic_smoke", "damage") => new("中毒", "toxic_smoke", "Danger"),
            ("E06", "regen") => new("持续回血", "pocket_medkit", "Recovery"),
            ("E08", "resist") => new("药效减伤", "armor_buddy", "Barrier"),
            ("W05", "head_only") => new("仅爆头有效", "rb_category_ranged"),
            ("W06", "legs_only") => new("仅腿脚有效", "rb_category_mobility"),
            ("W16", "body") => new("身体×" + Number(e.Value), "rb_category_ranged"),
            ("H08", "vulnerability") => new($"易伤+{Number(e.Value)}%", "half_life", "Danger"),
            ("H13" or "H16" or "H18", "next_heal") => new("下次回血", "pocket_medkit", "Recovery"),
            ("H13" or "H16" or "H18", "next_damage") => new("下次扣血", "half_life", "Danger"),
            ("M24", "phase") or ("M20", "gravity") => Gravity(e.Value),
            ("W18", "phase") => new((e.Value < 100 ? "慢射" : "快射") + amount + "%", "rb_category_ranged", "Motion"),
            ("T08", "phase") => new(e.Value == 0 ? "雷达关闭" : "雷达开启", "rb_category_control"),
            _ => null
        };
    }

    private static HudEffectItem Gravity(float value)
    {
        if (value == 0) return new("零重力", "rb_category_magic", "Motion");
        var strength = Math.Abs(value) < .01f ? "<0.01" : Number(Math.Abs(value));
        return new((value < 0 ? "上浮" : "下坠") + strength,
            value < 0 ? "extra_jump" : "rb_category_control", "Motion");
    }
}
