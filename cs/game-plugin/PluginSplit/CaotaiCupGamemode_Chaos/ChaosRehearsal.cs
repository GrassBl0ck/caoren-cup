using System.Drawing;
using CaotaiCup.Contracts;

namespace CaotaiCup.Gamemodes.Chaos;

public sealed partial class ChaosPlugin
{
    // PrepareForMatch already compiles declared methods. Exercise the closed generic
    // paths and compile constructors without constructing live modules (some roll dice).
    private WarmupPlan? _preparation;
    public WarmupPlan Preparation => _preparation ??= new WarmupPlan(
        [RehearseDraw, RehearseDamage, ModifierRound.RehearseDamage, RehearseGuardedHit,
         RehearseIceAssist, RehearseScore, PrepareDecorations, PrepareSmokeQuery],
        typeof(ChaosContext), typeof(ChaosEvidence), typeof(ChaosVisualRound), typeof(NumericCvar),
        typeof(Festival), typeof(CaotaiCupGrenadeSupply),
        typeof(RoundInventory), typeof(ArenaRound), typeof(MovementRound),
        typeof(BombRound), typeof(ModifierRound), typeof(BladeScene), ModifierRound.SnapshotType)
        // The Linux runtime can inline the rehearsal but still compile the shared
        // dictionary bodies at first contact. Missing runtime-specific names are
        // ignored; keep the real insert/remove exercise as the portable fallback.
        .LimitTo(ModifierRound.SnapshotType, "TryInsert", "Initialize", "Remove");

    private static void PrepareSmokeQuery()
    {
        if (OperatingSystem.IsLinux() && CaotaiCupNativeEngine.Available)
            CaotaiCupSmokeCoverage.EnsureAvailable();
    }

    internal static void RehearseDraw()
    {
        var random = new Random(291);
        var env = new DrawConditions(true, true, true, true, true, true, true, true, true);
        var draft = new ChaosDraft(new(), random);
        var rules = ChaosRules.Current;
        var pool = rules.Games.Select(Card).Concat(rules.Modifiers.Select(Card)).ToArray();
        var deck = new CarnivalDeck();
        for (int i = 0; i < 2; i++)
        {
            deck.Pick(Enumerable.Range(1, 16), random, id => draft.Allowed($"F{id:00}"));
            var pick = draft.Next(env)!;
            draft.Commit(pick, 1, env);
            var selected = pool.Where(rule => rule.Id == pick.Game.Id || pick.Items.Contains(rule.Id)).ToArray();
            _ = new RevealDraw(selected, pool, random).Batch(0);
        }
    }

    // The native pre/post hooks share a closed value-type dictionary. Compiling
    // the callbacks alone leaves its first insert and removal on the damage tick.
    internal static void RehearseDamage()
    {
        var journal = new RoundJournal();
        journal.Start("00000000-0000-0000-0000-000000000291");
        journal.Begin(1);
        var pending = new Dictionary<(uint Pawn, nint Info), RoundEventId>();
        pending[(1, 2)] = new(journal.Current, RoundEventKind.Damage, 1);
        if (pending.Remove((1, 2), out var hit))
            journal.TryRecord(hit, new("warmup-1", 75, "warmup-2"));

        // A lethal hit can also clear an arena marker on the same tick.
        var dead = new HashSet<uint>();
        if (dead.Add(1))
            journal.TryRecord(new(journal.Current, RoundEventKind.Kill, 2), new("warmup-1", 1, "warmup-2"));
        var colors = new Dictionary<uint, (Color Old, Color Applied)> { [1] = default };
        colors.ContainsKey(1);
        colors.Remove(1, out _);
    }

    internal static void RehearseGuardedHit()
    {
        // F21, F22 and F38 keep pre-damage health until the engine reports the loss.
        var guarded = new Dictionary<(uint Pawn, nint Info), (int Health, bool Own)>();
        guarded[(1, 2)] = (100, true);
        guarded.Remove((1, 2), out _);
    }

    internal static void RehearseIceAssist()
    {
        var honor = new RoundHonor("ice", 7);
        var helper = honor.Get("warmup-1", "helper", 2);
        honor.Hit(helper, "warmup-1", 3, 75);
        honor.CreditFreezeAssist(3, null, 2);
    }

    internal static void RehearseScore()
    {
        var sample = new ChaosLine("warmup", "warmup", 2) { PlayedLive = true };
        sample.Add("cloakTime", 1.25);
        sample.Add("cloakCost", 650);
        _ = sample.Report(16, "bomb", false);
        var honor = new RoundHonor("bomb", 1);
        var players = new List<MatchLine>();
        for (int i = 0; i < 10; i++)
        {
            string id = $"warmup-{i}";
            var player = honor.Get(id, id, i < 5 ? 2 : 3);
            honor.Hit(player, id, (uint)(10 - i), 75);
            players.Add(new(id, id, player.Team, 0, 0, 0, player.Damage));
        }
        var star = honor.Finish(2, new Random(291));
        MatchBook.Preview(new(1, 2, "F01", "", "", star?.Name ?? "", "", players,
            [new Moment("warmup", players[0].Id, "warmup", 1)]), _ => []);
    }
}

internal sealed partial class ModifierRound
{
    internal static Type SnapshotType => typeof(Dictionary<(uint Pawn, nint Info), Before>);

    internal static void RehearseDamage()
    {
        var pending = new Dictionary<(uint Pawn, nint Info), Before>();
        pending[(1, 2)] = new(100, true, true, 3);
        pending.Remove((1, 2), out _);
    }
}
