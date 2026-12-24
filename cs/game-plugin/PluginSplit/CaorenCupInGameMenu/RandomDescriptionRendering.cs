using CaorenCup.Contracts;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Features.InGameMenu;

public readonly record struct RandomTextRun(string Text, bool Number, bool Previous = false);
public sealed record RandomDescriptionPage(IReadOnlyList<IReadOnlyList<RandomTextRun>> Lines)
{
    public string Plain => string.Join("\n", Lines.Select(line => string.Concat(line.Select(run => run.Text))));
}

public static partial class RandomDescriptionRendering
{
    // A named weapon identifier, score/format notation, and a numeric value are not interchangeable.
    [GeneratedRegex(@"SSG[ ]+08|(?<![A-Za-z0-9])\d+v\d+(?![A-Za-z0-9])|(?<![A-Za-z0-9])(?<number>[+−-]?\d+(?:[.．]\d+)?(?:/\d+)?(?:[%％])?)(?<unit>单位(?:[/／]秒)?|秒|点|次|层|颗|发|张|券|倍|度)?(?![A-Za-z0-9])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StyledTokens();

    internal const int SlotsPerLine = 8;

    // Only changed numbers are highlighted. The current and next levels come from the
    // same card catalog, so a balance update never requires hand-editing another value.
    internal static string Comparison(RandomBuffView current, RandomBuffView next)
    {
        string[] captions = next.Key switch
        {
            "extra_jump" => ["额外跳跃"], "quick_dash" => ["突进距离"], "hit_swap" => ["换位次数"],
            "shadow_cloak" => ["隐身秒数"], "earth_wall" => ["每段生命", "持续秒数", "冷却秒数"],
            "grenade_split" => ["总颗数"], "nuke" => ["伤害", "高爆上限"],
            "grenade_reserve" => ["总上限", "闪光", "其他单种"], "blood_he" => ["回血上限"],
            "smoke_haste" => ["移速"], "toxic_smoke" => ["每秒伤害", "每秒治疗"],
            "friendly_medic" => ["治疗量"], "chicken_charge" => ["召唤数量"],
            "extra_trajectories" => ["附加弹道"], "mobile_accuracy" => ["散布减免"],
            "damage_rewind" => ["回溯次数"], "fast_trigger" => ["射速加成", "射击间隔"],
            "grenade_refund" => ["返还数量"], "smoke_supply" => ["初始烟雾", "补充秒数"],
            "kill_he" => ["高爆数量", "引爆秒数"], "arsenal" => ["持续秒数", "半径", "间隔秒数"],
            "ammo_coupon" => ["返弹概率"], "field_repair" => ["回复生命"],
            "team_rescue" => ["生命", "移速", "伤害", "补弹比例"],
            "soft_landing" => ["震荡范围", "伤害比例", "伤害上限"],
            "smoke_regen" => ["每秒治疗", "治疗上限"], "time_resist" => ["间隔秒数", "减伤上限"],
            "army_together" => ["每人减伤点数"], "stable_armor" => ["护盾", "等待秒数", "每秒恢复"],
            "ghost_delivery" => ["投掷数量"], "flash_retaliation" => ["闪光数量", "致盲减免"],
            "diagonal_speed" => ["移速"], "recoil_control" => ["后坐减免"],
            "sniper_specialist" => ["移速", "散布减免"], "knife_accel" => ["每层移速"],
            "combat_insight" => ["扫描次数", "残影秒数"], "gun_bleed" => ["每秒流血"],
            "leg_hit" => ["腿脚伤害"], _ => []
        };
        if (captions.Length == 0 || current.Key != next.Key || current.Level + 1 != next.Level) return "";
        static string[] Values(string text) => StyledTokens().Matches(text)
            .Where(m => m.Groups["number"].Success).Select(m => m.Groups["number"].Value).ToArray();
        var before = Values(current.DetailedDescription);
        var after = Values(next.DetailedDescription);
        if (before.Length != after.Length) return "";
        var changes = new List<string>();
        for (int i = 0; i < after.Length; i++)
        {
            if (before[i] == after[i]) continue;
            if (changes.Count >= captions.Length) return "";
            changes.Add($"{captions[changes.Count]} {before[i]}→{after[i]}");
        }
        return string.Join("\n", changes);
    }

    private static IEnumerable<(string Text, string Number, bool Previous)> Atoms(string paragraph)
    {
        var position = 0;
        foreach (Match match in StyledTokens().Matches(paragraph))
        {
            foreach (var plain in Elements(paragraph[position..match.Index])) yield return (plain, "", false);
            yield return (match.Value, match.Groups["number"].Value, paragraph.AsSpan(match.Index + match.Length).StartsWith("→"));
            position = match.Index + match.Length;
        }
        foreach (var plain in Elements(paragraph[position..])) yield return (plain, "", false);
    }

    private static IEnumerable<string> Elements(string text)
    {
        var units = StringInfo.GetTextElementEnumerator(text);
        while (units.MoveNext()) yield return units.GetTextElement();
    }

    public static IReadOnlyList<RandomDescriptionPage> Pages(string description, bool colorNumbers, int columns, int rows)
    {
        var lines = new List<IReadOnlyList<RandomTextRun>>();
        var current = new List<RandomTextRun>();
        var width = 0;
        foreach (var paragraph in description.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            foreach (var (text, number, previous) in Atoms(paragraph))
            {
                var parts = colorNumbers && number.Length > 0
                    ? new[] { new RandomTextRun(number, true, previous), new RandomTextRun(text[number.Length..], false) }
                    : [new RandomTextRun(text, false)];
                var nextWidth = new StringInfo(text).LengthInTextElements;
                var runsNeeded = parts.Count(part => part.Text.Length > 0);
                if (current.Count > 0 && (width + nextWidth > columns ||
                    (current.Count + runsNeeded > SlotsPerLine && runsNeeded > 1 ||
                     current.Count == SlotsPerLine && current[^1].Number != parts[0].Number)))
                    Flush();
                foreach (var part in parts)
                {
                    if (part.Text.Length == 0) continue;
                    if (current.Count > 0 && current[^1].Number == part.Number && current[^1].Previous == part.Previous)
                        current[^1] = current[^1] with { Text = current[^1].Text + part.Text };
                    else current.Add(part);
                }
                width += nextWidth;
            }
            Flush();
        }
        return lines.Chunk(rows).Select(chunk => new RandomDescriptionPage(chunk)).ToArray();

        void Flush()
        {
            lines.Add(current.ToArray());
            current.Clear();
            width = 0;
        }
    }

    internal static RandomDescriptionPage Preview(IReadOnlyList<RandomDescriptionPage> pages)
    {
        if (pages.Count <= 1) return pages[0];
        var lines = pages[0].Lines.ToArray();
        var last = lines[^1].ToList();
        if (last.Count > 0 && !last[^1].Number)
            last[^1] = last[^1] with { Text = last[^1].Text + "…" };
        else if (last.Count < SlotsPerLine) last.Add(new("…", false));
        lines[^1] = last;
        return new(lines);
    }

    internal static void Paint(HudPaint paint, IMenuHudSurface surface, CCSPlayerController player,
        string prefix, string quality, RandomDescriptionPage contents, int rows)
    {
        paint.Style(surface, player, prefix, "grade", "RbTextGrade" + quality);
        for (var row = 0; row < rows; row++)
        {
            var line = contents.Lines.ElementAtOrDefault(row);
            paint.Style(surface, player, $"{prefix}_{row}", "visibility", line is null || line.Count == 0 ? "Hidden" : "");
            if (line is null || line.Count == 0) continue;
            for (var slot = 0; slot < SlotsPerLine; slot++)
            {
                var run = slot < line.Count ? line[slot] : new RandomTextRun("", false);
                var id = $"{prefix}_{row}_{slot}";
                paint.Text(surface, player, id, run.Text);
                paint.Style(surface, player, id, "numeric", run.Previous ? "RbPrevious" : run.Number ? "RbNumeric" : "");
            }
        }
    }

    internal static string ChatText(string description, string quality)
    {
        var grade = quality switch { "C" => '\x04', "B" => '\x0B', "A" => '\x0E', "S" => '\x10', _ => '\x01' };
        return StyledTokens().Replace(description, match => match.Groups["number"].Success
            ? $"{grade}{match.Groups["number"].Value}\x01{match.Groups["unit"].Value}" : match.Value);
    }
}
