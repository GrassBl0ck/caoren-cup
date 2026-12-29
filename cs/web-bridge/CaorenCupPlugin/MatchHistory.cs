using CaorenCup.Contracts;
using CaorenCup.Contracts.MatchRuntime;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using Microsoft.Extensions.Logging;

namespace CaorenCupPlugin;

public sealed partial class CaorenCupPlugin
{
    private RecordOutbox? _journal;
    private HistoryGame? _game;

    private sealed class HistoryGame(Guid id, string mode, string map)
    {
        public Guid Id { get; } = id;
        public string Mode { get; } = mode;
        public string Map { get; } = map;
        public long Start { get; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        public long Timeline;
        public int Rewind = 1;
        public int Number;
        public int TeamA = 2;
        public bool Mixed, Gap, Complete, Formal, Surrender;
        public int Half;
        public string? Recording;
        public int InfectionRounds;
        public readonly List<string> BetweenRounds = [];
        public IReadOnlyDictionary<string, string>? Rules;
        public HistoryRound? Current;
        public string[] Honors = [];
        public IReadOnlyDictionary<string, string[]>? Personal;
        public int Logical(int side) => side is 2 or 3 ? side == TeamA ? 2 : 3 : 0;
    }

    private sealed class HistoryLine(string id, string name, int team, int side, bool bot)
    {
        public string Id { get; } = id;
        public string Name { get; } = name;
        public bool Bot { get; } = bot;
        public int Team { get; } = team;
        public int Side { get; } = side;
        public int Kills { get; set; }
        public int Deaths { get; set; }
        public int Assists { get; set; }
        public int Damage { get; set; }
        public int Equipment { get; set; }
        public AbilityRoundUsage? Ability;
        public List<string> Purchases { get; } = [];
        public Dictionary<string, long> Metrics { get; } = [];
        public double Seconds { get; set; }
        public double? Joined;
        public bool Dead, TakenOver;
        public InfectionParticipation? Infection;
        public Dictionary<(string Target, string Weapon), int> Hits { get; } = [];
        public void Leave(double now)
        {
            Infection?.Leave(now);
            if (Joined is double start) Seconds += Math.Max(0, now - start);
            Joined = null;
        }
    }

    private sealed class HistoryRound(int number, double start)
    {
        public readonly int Number = number;
        public readonly double Start = start;
        public double Elapsed => Math.Max(0, Server.EngineTime - Start);
        public readonly Dictionary<string, HistoryLine> Players = [];
        public readonly List<object> Events = [];
        public int? Winner;
        public bool Assigned;
        public double? EndSeconds;
        public string? Reason;
        public RoundReview? Review;
        public bool Gap;
        public void Add(object entry)
        {
            if (Events.Count < 2048) Events.Add(entry);
            else Gap = true;
        }
    }

    private void LoadJournal()
    {
        var dir = Environment.GetEnvironmentVariable("CAOREN_RECORDS_OUTBOX");
        if (!Path.IsPathFullyQualified(dir ?? "")) return;
        _journal = new RecordOutbox(dir!, _http, message => Logger.LogWarning("{JournalWarning}", message));
        MatchJournal.Report += RecordReview;
        MatchJournal.Finished += RecordFinished;
        MatchJournal.Objective += RecordObjective;
        MatchJournal.Transaction += RecordTransaction;
        MatchJournal.Adjustment += RecordAdjustment;
        RegisterEventHandler<EventBombPlanted>((e, _) => Observe(() => Note("plant", e.Userid)));
        RegisterEventHandler<EventBombDefused>((e, _) => Observe(() => Note("defuse", e.Userid)));
        RegisterEventHandler<EventBombExploded>((e, _) => Observe(() => Note("explode", e.Userid)));
        RegisterEventHandler<EventPlayerTeam>((e, _) => Observe(() =>
        {
            if (e.Team is 0 or 1) Leave(e.Userid);
        }), HookMode.Pre);
        RegisterEventHandler<EventPlayerDisconnect>((e, _) => Observe(() => Leave(e.Userid)), HookMode.Pre);
        RegisterEventHandler<EventPlayerSpawn>((e, _) => Observe(() =>
        {
            if (Participant(e.Userid) is not { Dead: true } row) return;
            row.Dead = false;
            row.Infection?.Respawn();
            row.Metrics["revives"] = row.Metrics.GetValueOrDefault("revives") + 1;
            Note("respawn", e.Userid);
        }));
        RegisterEventHandler<EventRoundMvp>((e, _) => Observe(() =>
        {
            if (Participant(e.Userid) is { } player) player.Metrics["mvp"] = 1;
        }));
        RegisterEventHandler<EventItemPurchase>((e, _) => Observe(() => Participant(e.Userid)?.Purchases.Add(e.Weapon)));
        RegisterEventHandler<EventRoundFreezeEnd>((_, _) => Observe(() =>
        {
            if (_game?.Current is null) return;
            foreach (var player in Utilities.GetPlayers())
                if (Participant(player) is { } line && player.PlayerPawn.Value is { } pawn)
                {
                    line.Equipment = pawn.CurrentEquipmentValue;
                    if (player.InGameMoneyServices is { } money) line.Metrics["cashSpent"] = money.CashSpentThisRound;
                }
        }));
        RegisterListener<Listeners.OnMapEnd>(() => Observe(() => EndHistory(false)));
    }

    private HookResult Observe(Action action)
    {
        try { action(); }
        catch (Exception ex)
        {
            if (_game != null) _game.Gap = true;
            Logger.LogWarning(ex, "战绩事件缺失");
        }
        return HookResult.Continue;
    }

    private void Leave(CCSPlayerController? player)
    {
        if (_game?.Current is not { } round || round.EndSeconds.HasValue || player is not { IsValid: true }) return;
        if (round.Players.TryGetValue(JournalId(player), out var row)) row.Leave(round.Elapsed);
    }

    private static string JournalId(CCSPlayerController player) =>
        player.IsBot ? $"bot:{player.EntityHandle.Raw}" : player.SteamID.ToString();

    private HistoryLine? Participant(CCSPlayerController? p)
    {
        if (_game?.Current is not { } round || p is not { IsValid: true, IsHLTV: false, TeamNum: 2 or 3 }
            || (!p.IsBot && p.SteamID == 0)) return null;
        if (_game.Mode == "infection" && (!round.Assigned || round.EndSeconds.HasValue)) return null;
        var id = JournalId(p);
        if (!round.Players.TryGetValue(id, out var line))
        {
            line = new(id, SafePlayerName(p), _game.Logical(p.TeamNum), p.TeamNum, p.IsBot);
            round.Players.Add(id, line);
        }
        if (p.IsBot && p.HasBeenControlledByPlayerThisRound) line.TakenOver = true;
        if (p.TeamNum != line.Side && _game.Mode != "infection") line.Metrics["changedSide"] = 1;
        if (line.Joined == null)
        {
            line.Joined = round.Elapsed;
            if (_game.Mode == "infection")
            {
                line.Infection ??= new();
                line.Infection.Join(p.TeamNum, line.Joined.Value);
            }
        }
        return line;
    }

    private void RecordTransaction(PointTransaction change)
    {
        if (_game is not { Mode: "unbalanced", Current: { } round }) return;
        round.Add(ProjectTransaction(change, round.Elapsed));
    }

    internal static object ProjectTransaction(PointTransaction change, double at) => new
    {
        change.Kind, at, change.Actor, change.Value, change.Side,
        change.BalanceBefore, change.BalanceAfter, change.MoneyBefore, change.MoneyAfter, change.PauseRequested
    };

    private void RecordAdjustment(string mode, string description)
    {
        if (_game?.Mode != mode) return;
        if (_game.Current is { } round) round.Add(new { kind = "adjustment", description, at = round.Elapsed });
        else if (_game.BetweenRounds.Count < 256) _game.BetweenRounds.Add(description);
        else _game.Gap = true;
    }

    private void RecordObjective(string mode, string actor, string kind, int value)
    {
        if (_game?.Mode != mode || _game.Current is not { } round) return;
        if (mode == "infection" && kind == "分队完成")
        {
            if (round.Assigned) return;
            _game.Current = new(++_game.InfectionRounds, Server.EngineTime) { Assigned = true };
            foreach (var player in Utilities.GetPlayers()) Participant(player);
            return;
        }
        var at = round.Elapsed;
        if (mode == "infection" && round.Players.TryGetValue(actor, out var line))
        {
            if (kind == "被感染") line.Infection?.Convert(at, line.Dead);
            if (kind == "感染") line.Infection?.InfectedOpponent();
            if (kind == "有效击杀") line.Infection?.EffectiveKill();
        }
        round.Add(new { kind, actor, value, at });
    }
    private void Note(string kind, CCSPlayerController? p)
    {
        if (_game?.Current is { } r) r.Add(new { kind, actor = Participant(p)?.Id, at = r.Elapsed });
    }
    private void RecordFinished(string mode)
    {
        if (_game?.Mode == mode) _game.Complete = true;
    }
    private void RecordReview(MatchReview book)
    {
        if (_game?.Mode != book.Mode || _game.Current is not { } r) return;
        r.Review = book.Latest;
        _game.Number = book.Latest.Report.Number;
        _game.Honors = book.Public.SelectMany(seat => seat.Winners.Select(w => w.Actor + " · " + seat.Title)).ToArray();
        _game.Personal = book.Earned.GroupBy(award => award.Actor)
            .ToDictionary(group => group.Key, group => group.Select(award => award.Title).Distinct().ToArray());
        if (book.Mode == "random" && book.Latest.Report.Number == 24) _game.Complete = true;
    }

    private void StartHistory()
    {
        if (CaorenCupPracticeState.IsPracticeActive) return;
        var mode = CaorenCupCoreAccess.TryGet()?.GameModes.State;
        var formal = _matchRuntimeBridge?.Snapshot;
        bool hosted = RuntimeOwnsMatch && formal?.Stage is MatchStage.GoingLive or MatchStage.FirstHalf
            or MatchStage.SecondHalf or MatchStage.Overtime;
        if (!hosted && mode?.Lifecycle != GameModeLifecycleState.Live) return;
        var name = hosted ? _runtimeModeId : mode!.ModeId;
        // A reloaded bridge can see the first round before its next web heartbeat.
        if (hosted && _matchRuntimeBridge?.ModeId == "ability") name = "ability";
        if (name is not ("competitive" or "rush" or "random" or "chaos" or "duel" or "undercover" or "infection" or "unbalanced" or "ability")) return;
        if (!Guid.TryParse(hosted ? formal!.MatchId : mode!.MatchId, out var id)) return;
        var rules = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules").FirstOrDefault()?.GameRules;
        if (rules is not { WarmupPeriod: false }) return;
        if (_game?.Id != id)
        {
            EndHistory(false);
            var halftime = ConVar<bool>.Find("mp_halftime")?.Value == true;
            int limit = ConVar<int>.Find("mp_maxrounds")?.Value ?? 0;
            var settings = mode?.CvarOverrides?.ToDictionary() ?? new Dictionary<string,string>();
            if (hosted && name == "ability")
                settings["赛制"] = "常规赛每半场 12 回合，平分进入加时";
            else
            {
                settings["开局回合上限"] = limit.ToString();
                settings["开局换边"] = halftime ? "是" : "否";
            }
            if (!hosted && mode != null) settings["热身秒数"] = mode.WarmupSeconds.ToString();
            _game = new(id, name, SafeMapName()) { Formal = hosted, Half = halftime ? limit / 2 : 0, Rules = settings };
        }
        var game = _game;
        int next = hosted ? formal!.CompletedRounds + 1 : rules.TotalRoundsPlayed + 1;
        long timeline = hosted ? formal!.RuntimeEpoch : mode!.RoundTimeline;
        if (game.Current != null && game.Number == next && timeline == game.Timeline && game.Current.Winner == null) return;
        if (game.Current?.Winner != null) FlushHistory();
        if (game.Number > 0 && timeline != game.Timeline)
        {
            game.Rewind = next;
            game.Gap = false;
            if (next == 1) game.Mixed = false;
            game.Complete = game.Surrender = false;
            game.Honors = [];
            game.Personal = null;
        }
        if (hosted && _matchRuntimeBridge?.DemoSegments.Count > 0) game.Recording = "recording";
        if (!hosted && _demoRecording && _demoAttemptedMatchId == mode?.MatchId) game.Recording = "recording";
        game.Timeline = timeline;
        game.Number = next;
        if (hosted) game.TeamA = formal!.TeamAEngineSide == EngineSide.Terrorist ? 2 : 3;
        else game.TeamA = game.Half > 0 && next > game.Half ? 3 : 2;
        game.Current = new(next, Server.EngineTime);
        foreach (var description in game.BetweenRounds)
            game.Current.Add(new { kind = "adjustment", description = "回合间：" + description, at = 0d });
        game.BetweenRounds.Clear();
        foreach (var player in Utilities.GetPlayers()) Participant(player);
        if (next == 1 || game.Rewind == next) SendHistory(game, null, "playing");
    }

    private void HistoryDamage(EventPlayerHurt e)
    {
        if (_game?.Current is null || e.DmgHealth <= 0 || e.Attacker?.TeamNum == e.Userid?.TeamNum) return;
        if (Participant(e.Attacker) is not { } from || Participant(e.Userid) is not { } to) return;
        var key = (to.Id, e.Weapon);
        if (IsGrenadeWeapon(e.Weapon) || e.Weapon == "inferno")
            from.Metrics["utilityDamage"] = from.Metrics.GetValueOrDefault("utilityDamage") + e.DmgHealth;
        from.Damage += e.DmgHealth;
        from.Infection?.Damage(e.DmgHealth);
        from.Hits[key] = from.Hits.GetValueOrDefault(key) + e.DmgHealth;
    }

    private void HistoryDeath(EventPlayerDeath e, bool carnival)
    {
        if (_game?.Current is not { } r || Participant(e.Userid) is not { } victim) return;
        var killer = Participant(e.Attacker);
        if (carnival)
        {
            // Keep the replay, but do not count a death, assist, streak or subsequent respawn.
            r.Add(new { kind = "carnivalKill", at = r.Elapsed, actor = killer?.Id,
                target = victim.Id, weapon = e.Weapon, head = e.Headshot });
            return;
        }
        bool enemy = killer != null && e.Attacker?.TeamNum != e.Userid?.TeamNum;
        var helper = enemy ? Participant(e.Assister) : null;
        if (enemy) { killer!.Kills++; killer.Infection?.Kill(); }
        if (helper != null && helper != killer && helper != victim) helper.Assists++;
        victim.Deaths++;
        victim.Infection?.Death();
        victim.Dead = true;
        r.Add(new
        {
            kind = "kill",
            at = r.Elapsed,
            actor = killer?.Id,
            target = victim.Id,
            assist = helper?.Id,
            enemy,
            weapon = e.Weapon,
            head = e.Headshot,
            wall = e.Penetrated > 0,
            flash = e.Assistedflash
        });
    }

    private void CloseHistoryRound(EventRoundEnd e)
    {
        if (_game?.Current is not { } r) return;
        var reason = (RoundEndReason)e.Reason;
        if (reason == RoundEndReason.GameCommencing)
        {
            _game.Current = null;
            return;
        }
        r.EndSeconds = r.Elapsed;
        r.Winner = _game.Logical(e.Winner);
        r.Reason = reason.ToString();
        if (_game.Mode == "ability" && CaorenCupAbilityAccess.TryGet() is IAbilityHistorySource source)
        {
            var snapshot = _game.Formal ? _matchRuntimeBridge?.Snapshot : null;
            if (source.ReadRoundUsage(_game.Formal ? _game.Id.ToString("D") : null, snapshot?.CurrentRoundKey) is { } usage)
                RecordAbilities(r.Players.Values, usage);
        }
        if (r.Reason.Contains("Surrender", StringComparison.OrdinalIgnoreCase)) _game.Surrender = true;
        Server.NextFrame(() =>
        {
            if (_game?.Current == r && !_isUnloading) Observe(FlushHistory);
        });
    }

    private void FlushHistory()
    {
        if (_game?.Current is not { } r) return;
        var game = _game;
        game.Current = null;
        if (game.Mode is "random" or "chaos" && r.Review is null && r.Winner == 0) return;
        if (game.Mode == "infection" && !r.Assigned) return;
        SendHistory(game, ProjectRound(game, r, r.EndSeconds ?? r.Elapsed), "playing");
    }

    internal static IReadOnlyDictionary<string, long> ProjectMetrics(string mode,
        IReadOnlyDictionary<string, long> common, IReadOnlyDictionary<string, long>? specific)
    {
        if (specific == null) return common;
        if (mode != "chaos" || common.Count == 0) return specific;
        // Keep the bridge's side changes, utility damage, MVP and cash spent.
        var result = new Dictionary<string, long>(common);
        foreach (var (key, value) in specific) result.TryAdd(key, value);
        return result;
    }

    private static object ProjectRound(HistoryGame game, HistoryRound r, double seconds)
    {
        var report = r.Review?.Report;
        var lines = new List<object>();
        var reports = report?.Players.ToDictionary(x => x.Id);
        foreach (var p in r.Players.Values)
        {
            p.Leave(seconds);
            if (p.Bot && !p.TakenOver) game.Mixed = true;
            if (p.Infection != null)
                p.Metrics["survivalSeconds"] = (long)p.Infection.Segments.Where(s => s.Side == 3).Sum(s => s.To - s.From);
            foreach (var pair in p.Hits)
                r.Add(new { kind = "damage", at = 0, actor = p.Id, target = pair.Key.Target, weapon = pair.Key.Weapon, value = pair.Value });
            var line = reports?.GetValueOrDefault(p.Id);
            lines.Add(new
            {
                p.Id,
                p.Name,
                p.Side,
                p.Bot,
                p.Equipment,
                p.Purchases,
                p.Seconds,
                segments = p.Infection?.Segments,
                team = line?.Team ?? p.Team,
                kills = line?.Kills ?? p.Kills,
                deaths = line?.Deaths ?? p.Deaths,
                assists = line?.Assists ?? p.Assists,
                damage = line?.Damage ?? p.Damage,
                metrics = ProjectMetrics(game.Mode, p.Metrics, line?.Metrics),
                cards = line?.Cards,
                slots = line?.Slots,
                levels = line?.Levels,
                openingBuild = line?.OpeningBuild,
                openingSlots = line?.OpeningSlots,
                trades = line?.Trades,
                tickets = line?.Tickets,
                economy = line?.Economy,
                detail = line?.Detail ?? p.Ability?.Name
            });
        }
        return new
        {
            number = report?.Number ?? r.Number,
            seconds,
            players = lines,
            events = r.Events,
            winner = report?.WinningTeam ?? r.Winner ?? 0,
            r.Reason,
            partial = r.Gap || r.Winner == null || (game.Mode == "random" && report == null),
            group = report?.Group,
            rules = report?.Rules ?? (game.Mode == "ability" ? AbilityRoundDetails(r.Players.Values) : null),
            ruleVersion = report?.RuleVersion,
            modifierIds = report?.ModifierIds,
            title = report?.Title,
            gameId = report?.GameId,
            objective = report?.Objective,
            modifiers = report?.Modifiers,
            star = report?.Star,
            starReason = report?.StarReason,
            featured = r.Review?.Featured?.Text
        };
    }

    private void SendHistory(HistoryGame game, object? round, string state)
    {
        var (packet, recovery) = ProjectPacket(game, round, state, ModuleVersion);
        if (_journal?.Offer(packet, recovery) != true)
        {
            game.Gap = true;
            Logger.LogWarning("战绩队列已满 {GameId}", game.Id);
        }
    }

    private static (object Packet, object? Recovery) ProjectPacket(
        HistoryGame game, object? round, string state, string version)
    {
        var end = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        object? recovery = state == "playing" ? new
        {
            schema = 1,
            game.Id,
            game.Mode,
            game.Map,
            game.Start,
            game.Timeline,
            game.Rewind,
            game.Mixed,
            partial = true,
            end,
            version,
            state = "aborted"
        } : null;
        return (new
        {
            schema = 1,
            game.Id,
            game.Mode,
            game.Map,
            game.Start,
            game.Timeline,
            game.Rewind,
            game.Rules,
            recording = game.Recording == "recording" && state != "playing" ? "processing" : game.Recording,
            game.Honors,
            personal = state == "playing" ? null : game.Personal,
            game.Mixed,
            partial = game.Gap,
            end,
            finalRounds = game.Mode == "infection" ? game.InfectionRounds : game.Number,
            version,
            round,
            state
        }, recovery);
    }
    private void EndHistory(bool complete)
    {
        if (_game is not { } game) return;
        FlushHistory();
        if (game.Formal && _matchRuntimeBridge?.DemoSegments.Count > 0) game.Recording = "recording";
        SendHistory(game, null, game.Surrender ? "surrender" : complete || game.Complete ? "complete" : "aborted");
        _game = null;
    }
    private void WatchHistory(ActiveGameModeState? mode)
    {
        if (_game is not { } game) return;
        if (game.Formal)
        {
            var stage = _matchRuntimeBridge?.Snapshot.Stage;
            if (stage is MatchStage.Completed or MatchStage.Aborted) EndHistory(stage == MatchStage.Completed);
        }
        else if (game.Complete || mode?.Lifecycle != GameModeLifecycleState.Live) EndHistory(game.Complete);
    }
    private void UnloadJournal()
    {
        if (_journal is null) return;
        MatchJournal.Report -= RecordReview;
        MatchJournal.Finished -= RecordFinished;
        MatchJournal.Objective -= RecordObjective;
        MatchJournal.Transaction -= RecordTransaction;
        MatchJournal.Adjustment -= RecordAdjustment;
        Observe(() => EndHistory(false));
        _journal.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _journal = null;
    }
}
