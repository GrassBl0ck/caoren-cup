using CaorenCup.Contracts;
using CaorenCup.Contracts.MatchRuntime;
using CaorenCupPlugin.MatchRuntime;

namespace CaorenCupPlugin;

public sealed partial class CaorenCupPlugin : IWarmupParticipant
{
    private WarmupPlan? _preparation;

    WarmupPlan IWarmupParticipant.Preparation => _preparation ??= new WarmupPlan(
        _journal is null ? [RehearseTelemetry] : [RehearseTelemetry, RehearseHistory],
        typeof(HeartbeatCommandTransactionGate), typeof(PluginTelemetryPolicy), typeof(PluginOutboundMessage),
        typeof(MatchRuntimeTelemetry), typeof(BridgeStatsCheckpoint), typeof(HistoryRound), typeof(HistoryLine), typeof(InfectionParticipation),
        typeof(CaorenCupPlugin)).LimitTo(typeof(CaorenCupPlugin),
            nameof(OnRoundStart), nameof(OnRoundEnd), nameof(OnPlayerHurt), nameof(OnPlayerDeath), nameof(OnTick),
            nameof(QueueEvent), nameof(SendSnapshotAsync), nameof(SendHeartbeatAsync),
            nameof(RefreshRoundHealthState), nameof(ShouldPublishMatchTelemetry), nameof(StartDemoRecording),
            nameof(StartHistory), nameof(HistoryDamage), nameof(HistoryDeath), nameof(CloseHistoryRound),
            nameof(EffectiveHealthDamage), nameof(IsEnemySideKill), nameof(EnsureLocalStats), nameof(ReadStringProperty),
            nameof(RecordAdjustment), nameof(RecordTransaction), nameof(ProjectTransaction),
            nameof(Participant), nameof(FlushHistory), nameof(RecordReview), nameof(RecordObjective),
            nameof(ObserveAuthoritativeRoundStart), nameof(ObserveAuthoritativeRoundEnd),
            nameof(TrackCoreMatchRound), nameof(TryStartCoreDemo), nameof(BuildLivePlayers), nameof(JournalId),
            nameof(TeamName), nameof(SafeMapName), nameof(WatchHistory), nameof(EndHistory),
            nameof(SendHistory), nameof(ProjectRound), nameof(ProjectPacket), nameof(RehearseHistory));

    internal static void RehearseTelemetry()
    {
        var players = new Dictionary<string, BridgePlayerStats>();
        for (int i = 0; i < 10; i++) players.Add($"warmup-{i}", new($"seat-{i}", 1, 1, 0, 100));
        var checkpoint = BridgeStatsCheckpoint.Capture(1, 1, players);
        checkpoint.RestoreTo(players);
        var snapshot = MatchRuntimeSnapshot.Empty with { MatchId = "warmup", Revision = 1, CurrentRoundKey = "preview" };
        long sequence = 0;
        var options = CreatePluginJsonOptions();
        var hit = new
        {
            round = 1, attackerSteamId = "warmup-1", attackerTeam = "T", victimSteamId = "warmup-7",
            victimTeam = "CT", damage = 50, rawDamage = 50, weapon = "ak47", health = 50,
            maxHealth = 100, mapName = "de_dust2"
        };
        MatchRuntimeTelemetry.AttachRoundIdentity(hit, snapshot, options, ref sequence);
    }

    internal static void RehearseInfectionHistory()
    {
        var game = new HistoryGame(Guid.Empty, "infection", "de_dust2") { Number = 1 };
        var round = new HistoryRound(1, 0) { Assigned = true, Winner = 2 };
        var line = new HistoryLine("preview", "preview", 3, 3, false) { Joined = 0, Infection = new() };
        round.Players.Add(line.Id,line);
        var log = line.Infection;
        log.Join(3,0);
        log.Damage(40);
        log.EffectiveKill();
        log.Convert(4,false);
        log.Death();
        log.Respawn();
        log.Kill();
        log.InfectedOpponent();
        var projected = ProjectPacket(game, ProjectRound(game,round,10), "complete", "warmup");
        RecordOutbox.Serialize(Stream.Null, projected.Packet);
    }

    internal static void RehearseHistory()
    {
        var game = new HistoryGame(new Guid(1, 0, 0, new byte[8]), "random", "de_dust2") { Number = 1 };
        var r = new HistoryRound(1, 0) { Winner = 2 };
        var players = new List<MatchLine>();
        for (int i = 0; i < 10; i++)
        {
            var id = $"warmup-{i}";
            int side = i < 5 ? 2 : 3;
            var player = new HistoryLine(id, id, side, side, false) { Joined = 0 };
            player.Purchases.Add("ak47");
            var key = (Target: "warmup-7", Weapon: "ak47");
            if (!IsGrenadeWeapon(key.Weapon))
                player.Hits[key] = player.Hits.GetValueOrDefault(key) + 50;
            r.Players.Add(id, player);
            players.Add(new(id, id, side, 1, 1, 0, 50)
            {
                Cards = [new("preview", "", "", 1, "", "")],
                Tickets = new(1, 2, 3, 4, "", ""),
                Metrics = new Dictionary<string, long> { ["spent"] = 1 }
            });
        }
        r.Add(ProjectTransaction(new("warmup-0", 2, "购点", 1200, 0, 1, 4000, 2800), 2));
        r.Add(new { kind = "adjustment", description = "preview", at = 3d });
        r.Review = new(new RoundReport(1, 2, "random", "", "", "", "", players, [])
        {
            RuleVersion = "preview",
            Rules = new Dictionary<string,string> { ["示例"] = "0" },
            ModifierIds = ["preview"]
        }, null);
        var (packet, recovery) = ProjectPacket(game, ProjectRound(game, r, 20), "playing", "warmup");
        // Same converters and payloads, no queue, disk, network or callbacks.
        RecordOutbox.Serialize(Stream.Null, packet);
        RecordOutbox.Serialize(Stream.Null, recovery!);
        RecordOutbox.Serialize(Stream.Null, RehearseAbilityHistory());
        RehearseInfectionHistory();
    }

    internal static object RehearseAbilityHistory()
    {
        var abilities = new HistoryGame(new Guid(1, 0, 0, new byte[8]), "ability", "de_dust2") { Number = 1 };
        var abilityRound = new HistoryRound(1, 0) { Winner = 2 };
        abilityRound.Players.Add("warmup", new("warmup", "warmup", 2, 3, false));
        abilityRound.Players.Add("other", new("other", "warmup", 2, 3, false));
        abilityRound.Players.Add("missing", new("missing", "missing", 3, 2, false));
        RecordAbilities(abilityRound.Players.Values, new Dictionary<string, AbilityRoundUsage>
        {
            ["warmup"] = new("medic", "医师", true, false),
            ["other"] = new("tank", "坦克", false, true)
        });
        return ProjectPacket(abilities, ProjectRound(abilities, abilityRound, 20), "playing", "warmup").Packet;
    }
}
