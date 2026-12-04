namespace CaorenCup.Gamemodes.Random;

public sealed partial class RandomMatch
{
    private readonly HashSet<int> _spentBlackHoleTeams = [];

    private bool BlackHoleUnavailable(Player player, BuffDefinition card) =>
        card.Key == RandomCatalog.BlackHole && (player.Team is not (2 or 3) || _spentBlackHoleTeams.Contains(player.Team));

    private void RemoveSpentBlackHole(Player player)
    {
        if (!_spentBlackHoleTeams.Contains(player.Team) || !player.Levels.Remove(RandomCatalog.BlackHole)) return;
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
                if (teammate.CopyTarget == RandomCatalog.BlackHole)
                {
                    teammate.CopyTargetRound = 0;
                    teammate.CopyTarget = null;
                }
                ReconcileOffers(teammate);
                teammate.Revision = ++_revision;
            }
            return true;
        }
    }
}

public static class RandomSecondBatchRules
{
    public static (int Cost, int PerSecond) BloodHe(int level) => level switch
    {
        1 => (40, 4), 2 => (30, 6), 3 => (20, 8), _ => default,
    };

    public static int DashDistance(int level) => level switch { 1 => 100, 2 => 175, 3 => 250, _ => 0 };

    public static int BlindTiles(int level) => level switch { 1 => 5, 2 => 8, 3 => 13, _ => 0 };

    public static uint BlindMask(int level, System.Random random)
    {
        Span<int> tiles = stackalloc int[20];
        for (var i = 0; i < tiles.Length; i++) tiles[i] = i;
        random.Shuffle(tiles);
        uint mask = 0;
        for (var i = 0; i < BlindTiles(level); i++) mask |= 1u << tiles[i];
        return mask;
    }

    public static float PullSpeed(float distance, int kills) =>
        120f / (1 + Math.Max(0, distance) / 180f) * (1 + 0.20f * Math.Max(0, kills));

    public static int VisionThreshold(float previousSeconds, float remainingSeconds)
    {
        if (remainingSeconds <= 0 || previousSeconds <= remainingSeconds) return 0;
        var threshold = (int)MathF.Ceiling(remainingSeconds / 10f) * 10;
        return threshold >= 10 && threshold < previousSeconds ? threshold : 0;
    }
}
