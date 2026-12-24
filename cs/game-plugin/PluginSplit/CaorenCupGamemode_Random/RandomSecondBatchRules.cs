namespace CaorenCup.Gamemodes.Random;

public sealed partial class RandomMatch
{
    private readonly HashSet<int> _spentBlackHoleTeams = [];

    private bool BlackHoleUnavailable(Player player, BuffDefinition card) =>
        card.Key == RandomCatalog.BlackHole && (player.Team is not (2 or 3) || _spentBlackHoleTeams.Contains(player.Team));

    private void RemoveSpentBlackHole(Player player)
    {
        if (!_spentBlackHoleTeams.Contains(player.Team)) return;
        Archive(player, RandomCatalog.BlackHole, "已消耗");
        if (!player.Levels.Remove(RandomCatalog.BlackHole)) return;
        player.PaidByLevel.Remove(RandomCatalog.BlackHole);
        UpdateActiveSlot(player, RandomCatalog.BlackHole, 0);
    }

    public bool TryActivateBlackHole(string id, Func<bool> start)
    {
        lock (_gate)
        {
            if (!Running || !RoundOpen || !_players.TryGetValue(id, out var player) ||
                player.Team is not (2 or 3) || _spentBlackHoleTeams.Contains(player.Team) ||
                player.Levels.GetValueOrDefault(RandomCatalog.BlackHole) == 0 || !start()) return false;

            _spentBlackHoleTeams.Add(player.Team);
            foreach (var teammate in _players.Values.Where(member => member.Team == player.Team))
            {
                RemoveSpentBlackHole(teammate);
                ReconcileOffers(teammate);
                teammate.Revision = ++_revision;
            }
            return true;
        }
    }
}

public static class RandomSecondBatchRules
{
    public static (int Cost, int MaxHealthGain) BloodHe(int level) => level switch
    {
        1 => (30, 60), 2 => (30, 90), 3 => (30, 120), _ => default,
    };

    public static int DashDistance(int level) => level switch { 1 => 100, 2 => 175, 3 => 250, _ => 0 };

    // Seven of the twenty tiles around the always-clear crosshair.
    public const uint HearingMask = (1u << 2) | (1u << 3) | (1u << 4) |
        (1u << 9) | (1u << 10) | (1u << 15) | (1u << 17);

    public static bool Exposed(bool bounty, bool penalty, bool enemy, float distance) =>
        (penalty && enemy) || (bounty && float.IsFinite(distance) && distance > 1200);

    public static float PullSpeed(float distance, int kills) =>
        120f / (1 + Math.Max(0, distance) / 180f) * (1 + 0.20f * Math.Max(0, kills));

    public static int VisionThreshold(float previousSeconds, float remainingSeconds)
    {
        if (remainingSeconds <= 0 || previousSeconds <= remainingSeconds) return 0;
        var threshold = (int)MathF.Ceiling(remainingSeconds / 10f) * 10;
        return threshold >= 10 && threshold < previousSeconds ? threshold : 0;
    }
}
