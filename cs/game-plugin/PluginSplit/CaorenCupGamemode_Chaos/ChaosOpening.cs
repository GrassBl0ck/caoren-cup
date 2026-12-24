using System.Text.Json;

namespace CaorenCup.Gamemodes.Chaos;

// An operator can replay a short opening without changing the live pool or enabling QA commands.
internal sealed record OpeningRound(int Festival, string[] Rules)
{
    internal const string FileName = "chaos-opening.once.json";

    internal const int ShowcaseRounds = 17;

    internal static OpeningRound[] Take(string directory, ChaosPool pool, bool teamsReady = true,
        Func<OpeningRound, int, bool, bool>? playable = null)
    {
        string path = Path.Combine(directory, FileName);
        if (!File.Exists(path)) return [];
        var groups = JsonSerializer.Deserialize<string[][]>(File.ReadAllText(path));
        bool showcase = groups is { Length: 16 };
        if (groups == null || !showcase && groups.Length is not (>= 1 and <= 3))
            throw new InvalidDataException("开局安排需要 1～3 个回合或 16 套完整体验场。");

        var opening = new List<OpeningRound>();
        var festivals = new HashSet<int>();
        foreach (var group in groups)
        {
            if (group is [string code, ..] && code.Length == 3 && code[0] == 'F' && char.IsAsciiDigit(code[1]) &&
                int.TryParse(code.AsSpan(1), out int id) && id is >= 1 and <= 42)
            {
                if (!festivals.Add(id)) throw new InvalidDataException("开局安排不能重复指定同一玩法。");
                if (showcase && (id > 16 || group.Length != 1))
                    throw new InvalidDataException("全体验场必须是 F01–F16 各一次。");
                if (ChaosRules.Current.Band(ChaosRules.Current.Games.Single(g => g.Id == code), group[1..], true, true, true) < 0)
                    throw new InvalidDataException("开局安排含禁配或无效修改，已保留文件。");
                opening.Add(new(id, group[1..]));
                if (id == 5) opening.Add(new(id, group[1..]));
                continue;
            }
            if (showcase) throw new InvalidDataException("全体验场只能包含 16 套不同的完整玩法。");
            if (group is not { Length: > 0 } || group.Any(key => key == null || key.StartsWith('F')) || group.Distinct().Count() != group.Length ||
                group.Any(key => !pool.Rules.Any(r => r.Enabled && r.Id == key)))
                throw new InvalidDataException("开局安排包含无效、重复或已禁用的词条。");
            if (!ChaosRules.Current.Games.Any(g => ChaosRules.Current.Band(g, group, true, true, true) >= 0))
                throw new InvalidDataException("开局安排含互斥或无效搭配，未消费安排。");
            opening.Add(new(0, group));
        }
        if (showcase && !teamsReady)
            throw new InvalidOperationException("全体验场需要两队各至少 2 名玩家，已保留安排，请配齐人数后再开赛。");
        for (int i = 0; i < opening.Count; i++)
        {
            if (playable != null && !playable(opening[i], i + 1, showcase))
                throw new InvalidOperationException($"第 {i + 1} 回合安排不满足地图、人数或启用池条件。");
            if (opening[i].Festival == 5) i++;
        }
        // Claim only at live start. A cancelled warmup or another server restart cannot spend it twice.
        File.Move(path, path + "." + Guid.NewGuid().ToString("N") + ".used");
        return opening.ToArray();
    }
}
