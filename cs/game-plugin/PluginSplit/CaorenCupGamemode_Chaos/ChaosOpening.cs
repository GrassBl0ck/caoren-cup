using System.Text.Json;

namespace CaorenCup.Gamemodes.Chaos;

// An operator can replay a short opening without changing the live pool or enabling QA commands.
internal sealed record OpeningRound(int Festival, string[] Rules)
{
    internal const string FileName = "chaos-opening.once.json";

    internal const int ShowcaseRounds = 17;

    internal static OpeningRound[] Take(string directory, ChaosPool pool, bool teamsReady = true)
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
            if (group is [string code] && code.Length == 3 && code[0] == 'F' &&
                int.TryParse(code.AsSpan(1), out int id) && id is >= 1 and <= 16 && (id != 5 || showcase))
            {
                if (!festivals.Add(id)) throw new InvalidDataException("开局安排不能重复完整玩法。");
                opening.Add(new(id, []));
                if (id == 5) opening.Add(new(id, [])); // paired role reversal
                continue;
            }
            if (showcase) throw new InvalidDataException("全体验场只能包含 16 套不同的完整玩法。");
            if (group is not { Length: > 0 } || group.Distinct().Count() != group.Length ||
                group.Any(key => !pool.Rules.Any(r => r.Enabled && r.Id == key)))
                throw new InvalidDataException("开局安排包含无效、重复或已禁用的词条。");
            var cards = group.Select(key => pool.Rules.Single(r => r.Id == key)).ToArray();
            if (cards.Any(a => cards.Any(b => a != b && (a.Family == b.Family || a.Blocks(b)))))
                throw new InvalidDataException("开局安排含互斥或无效搭配，未消费安排。");
            opening.Add(new(0, group));
        }
        if (showcase && !teamsReady)
            throw new InvalidOperationException("全体验场需要两队各至少 2 名玩家，已保留安排，请配齐人数后再开赛。");
        // Claim only at live start. A cancelled warmup or another server restart cannot spend it twice.
        File.Move(path, path + "." + Guid.NewGuid().ToString("N") + ".used");
        return opening.ToArray();
    }
}
