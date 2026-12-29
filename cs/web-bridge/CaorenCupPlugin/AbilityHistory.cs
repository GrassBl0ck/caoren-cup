using CaorenCup.Contracts;

namespace CaorenCupPlugin;

public sealed partial class CaorenCupPlugin
{
    private static void RecordAbilities(IEnumerable<HistoryLine> players,
        IReadOnlyDictionary<string, AbilityRoundUsage> usage)
    {
        foreach (var player in players)
        {
            var key = player.Bot ? "bot:" + player.Name : player.Id;
            if (!usage.TryGetValue(key, out var role)) continue;
            player.Ability = role;
            player.Metrics["abilityUses"] = role.Used ? 1 : 0;
            player.Metrics["abilityPurchases"] = role.BoughtCharge ? 1 : 0;
        }
    }

    // Existing round detail clients display this key/value list without a client update.
    private static Dictionary<string, string>? AbilityRoundDetails(IEnumerable<HistoryLine> players)
    {
        var details = new Dictionary<string, string>();
        foreach (var player in players)
        {
            if (player.Ability is not { } role) continue;
            var team = player.Team == 2 ? "A" : "B";
            var label = $"{team} 队 · {player.Name}";
            var value = $"{role.Name} · {(role.Used ? "已释放" : "未释放")}" + (role.BoughtCharge ? " · 已买充能" : "");
            var index = 2;
            var key = label;
            while (!details.TryAdd(key, value)) key = $"{label} ({index++})";
        }
        return details.Count == 0 ? null : details;
    }
}
