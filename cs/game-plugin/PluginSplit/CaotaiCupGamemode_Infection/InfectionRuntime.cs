namespace CaotaiCup.Gamemodes.Infection;

internal readonly record struct InfectionPlayer(uint Id, InfectionSide Side, uint? AlivePawn, bool IsUnassigned = false);
internal readonly record struct InfectionSpawn(uint Player, uint Pawn, InfectionSide Side);

// The token is minted only for a real, admitted round. This is the same reference for all consumers.
internal sealed class InfectionRoundId(double deadline)
{
    internal double StartedAt { get; } = deadline - InfectionRound.DurationSeconds;
    internal double Deadline { get; private set; } = deadline;
    internal void ReduceTimeForKill() => Deadline -= 0.5;
}

internal readonly record struct InfectionRoundState(InfectionRoundId Identity, bool Settling,
    int InitialGuards, int LivingGuards, int Kills)
{
    internal double Deadline => Identity.Deadline;
    internal bool Accepting => !Settling;
    internal bool IsOpenAt(double now) => Accepting && now < Deadline;
    internal float GuardReloadDurationFactor => (10 - Math.Clamp(InitialGuards - LivingGuards, 0, 3)) / 10f;
}

internal interface IInfectionRoundHost
{
    IReadOnlyList<InfectionPlayer> Players();
    InfectionPlayer? Find(uint id);
    void SetSide(uint id, InfectionSide side);
    void BeginNativeRound();
    void EndNativeRound(InfectionResult result, int kills);
    void Announce(string message);
}

// The host always performs the original map respawn. Optional effects may relocate only repeat T spawns.
internal interface IInfectionRespawn { void Spawn(uint player, InfectionSide side); }
internal interface IInfectionLoadout { void Equip(InfectionSpawn spawn); }
internal interface IInfectionRoundEffects
{
    void Open(double now);
    void Pulse(double now, IReadOnlyList<InfectionPlayer> live);
    void Spawned(InfectionPlayer entry, bool repeat, double now, Func<IReadOnlyList<InfectionPlayer>> live);
    void PlayerLeft(uint player);
    void Close();
}

internal sealed class InfectionRuntime(IInfectionRoundHost host, IInfectionRespawn respawn,
    IInfectionLoadout loadout, InfectionTuning tuning, Action<uint[]> shuffle, IInfectionRoundEffects? effects = null)
{
    private sealed class Session(InfectionRound rules, int initialGuards)
    {
        internal InfectionRound Rules { get; } = rules;
        internal InfectionRoundId Identity => Rules.Identity;
        internal int InitialGuards { get; } = initialGuards;
        internal Dictionary<uint, double> Respawns { get; } = [];
        internal Dictionary<uint, InfectionSpawn> Equipment { get; } = [];
        internal HashSet<uint> Reconcile { get; } = [];
        internal HashSet<uint> Conversions { get; } = [];
    }

    private Session? _round;
    private int? _roundStartTick;
    private double? _awaitingNativeRoundUntil;
    private bool _nativeBootstrapAttempted;
    private double _nextRosterCheck;
    internal bool Active { get; private set; }
    internal bool TeamsLocked => _round is not null;
    private bool _closing;
    internal Func<bool>? WaitingForFirstGuide { get; init; }
    private bool _guideCompleted;
    internal Action<InfectionRoundState>? RoundOpened { get; init; }
    internal Action? RoundClosing { get; init; }
    internal Action<uint>? PlayerExited { get; init; }
    internal Action? Assigned { get; init; }
    internal Action<uint,uint?>? Converted { get; init; }
    internal Action<uint>? EffectiveKill { get; init; }
    internal InfectionRoundState? Round => _round is { } r ? new(r.Identity, _closing || !r.Rules.CanRespawn,
        r.InitialGuards, r.Rules.LivingGuards, r.Rules.Kills) : null;
    internal int Kills => Round?.Kills ?? 0;
    internal double? Deadline => Round?.Deadline;
    internal InfectionSide Side(uint id) => _round?.Rules.Side(id) ?? InfectionSide.Observer;

    internal void Start() => Active = true;

    internal void Stop()
    {
        Active = false;
        _guideCompleted = false;
        _awaitingNativeRoundUntil = null;
        _nativeBootstrapAttempted = false;
        _nextRosterCheck = 0;
        ClearRound();
    }

    private void ClearRound()
    {
        if (_closing) return;
        _closing = true;
        try
        {
            if (_round is not null) RoundClosing?.Invoke(); // Equipment may need the old side for exact return.
        }
        finally
        {
            _round = null; // Invalidate conversion, spawn and equipment work even on a cleanup exception.
            _roundStartTick = null;
            try { effects?.Close(); }
            finally { _closing = false; }
        }
    }

    internal void NativeRoundEnded(double now)
    {
        if (!Active) return;
        ClearRound();
        _awaitingNativeRoundUntil ??= now + 8;
    }

    internal void NativeRoundStarted(int tick)
    {
        if (!Active) return;
        ClearRound();
        _awaitingNativeRoundUntil = null;
        _nativeBootstrapAttempted = false;
        _roundStartTick = tick;
    }

    internal void Death(int tick, double now, uint victim, uint? attacker, InfectionKillCause cause)
    {
        if (_closing || _round is not { } round) return;
        round.Rules.Advance(tick, now);
        var previousKills = round.Rules.Kills;
        var wasGuard = round.Rules.Side(victim) == InfectionSide.Guard;
        if (!round.Rules.Death(victim, attacker, cause)) return;
        round.Equipment.Remove(victim);
        effects?.PlayerLeft(victim);
        if (wasGuard)
        {
            round.Conversions.Add(victim);
            Converted?.Invoke(victim, cause == InfectionKillCause.Combat ? attacker : null);
        }
        round.Respawns[victim] = now + tuning.RespawnSeconds;
        PlayerExited?.Invoke(victim);
        if (round.Rules.Kills > previousKills && attacker is uint killer) EffectiveKill?.Invoke(killer);
    }

    internal void Disconnected(int tick, double now, uint player)
    {
        if (_round is not { } round) return;
        round.Rules.Advance(tick, now);
        round.Rules.Disconnect(player);
        effects?.PlayerLeft(player);
        round.Respawns.Remove(player);
        round.Equipment.Remove(player);
        round.Reconcile.Remove(player);
        round.Conversions.Remove(player);
        PlayerExited?.Invoke(player);
    }

    internal void TeamChanged(uint player)
    {
        if (_round is not { } round) return;
        round.Reconcile.Add(player);
    }

    internal void RefreshLoadout(uint id)
    {
        if (_round is { } round && !round.Rules.IsDead(id) && round.Rules.Side(id) is var side &&
            side != InfectionSide.Observer && host.Find(id) is { AlivePawn: uint pawn, Side: var team } && team == side)
            round.Equipment[id] = new(id, pawn, side);
    }

    internal void Pulse(int tick, double now)
    {
        if (!Active || _closing) return;
        if (!_guideCompleted)
        {
            if (WaitingForFirstGuide?.Invoke() == true)
            {
                // Native round events during reading are not playable rounds or bootstrap timeouts.
                _roundStartTick = null;
                _awaitingNativeRoundUntil = null;
                return;
            }
            _guideCompleted = true;
        }
        if (_round is not { } round)
        {
            if (_roundStartTick is int startTick)
            {
                if (tick == startTick) return; // Let native spawns and normal team switches complete first.
                _roundStartTick = null;
                OpenRound(now);
            }
            else if (_awaitingNativeRoundUntil is double limit)
            {
                if (now < limit) return;
                if (host.Players().Count(p => p.Side != InfectionSide.Observer) < 3)
                    _awaitingNativeRoundUntil = null; // Under quorum: stay selectable.
                else if (!_nativeBootstrapAttempted)
                    BeginNativeRound(now);
                else
                    throw new InvalidOperationException("原生回合未能开始。");
            }
            else if (now >= _nextRosterCheck)
            {
                _nextRosterCheck = now + .25;
                if (host.Players().Count(p => p.Side != InfectionSide.Observer) >= 3) BeginNativeRound(now);
            }
            return;
        }

        round.Rules.Advance(tick, now);
        // A conversion affects the team even when this is the final death; only the later
        // spawn/equipment is suppressed by settlement. Dropped connections are removed above.
        foreach (var id in round.Conversions.ToArray())
        {
            if (_round != round) return;
            if (!round.Conversions.Remove(id)) continue;
            if (host.Find(id) is { Side: not InfectionSide.Infected }) host.SetSide(id, InfectionSide.Infected);
        }
        if (_round != round) return;
        if (round.Rules.Result is { } result)
        {
            ClearRound(); // Unlock before the host raises round_end, even if it fires synchronously.
            _awaitingNativeRoundUntil = now + 8;
            _nativeBootstrapAttempted = false;
            host.EndNativeRound(result, round.Rules.Kills);
            return;
        }
        if (!round.Rules.CanRespawn) return;

        foreach (var id in round.Reconcile.ToArray())
        {
            if (!StillPlaying(round)) return;
            if (!round.Reconcile.Remove(id)) continue;
            var side = round.Rules.Side(id);
            if (host.Find(id) is { } p && (p.Side != side || p.IsUnassigned)) host.SetSide(id, side);
        }
        foreach (var spawn in round.Equipment.Values.ToArray())
        {
            if (!StillPlaying(round)) return;
            if (round.Equipment.GetValueOrDefault(spawn.Player) != spawn) continue;
            round.Equipment.Remove(spawn.Player);
            if (host.Find(spawn.Player) is { } p && p.Side == spawn.Side && p.AlivePawn == spawn.Pawn &&
                !round.Rules.IsDead(p.Id) && round.Rules.Side(p.Id) == spawn.Side)
                loadout.Equip(spawn);
        }
        foreach (var (id, due) in round.Respawns.ToArray())
        {
            // Native writes can synchronously disconnect another player or close this round.
            if (!StillPlaying(round)) return;
            if (due > now || !round.Respawns.Remove(id)) continue;
            if (host.Find(id) is null) continue;
            respawn.Spawn(id, InfectionSide.Infected);
            if (!StillPlaying(round)) return;
            if (round.Rules.Side(id) != InfectionSide.Infected) continue;
            if (host.Find(id) is not { Side: InfectionSide.Infected, AlivePawn: not null } entry)
                throw new InvalidOperationException("感染者未能在原生 T 点复活。");
            round.Rules.Respawned(id);
            effects?.Spawned(entry, repeat: true, now, Live);
            if (!StillPlaying(round)) return;
            RefreshLoadout(id);
        }
        if (effects is not null && StillPlaying(round)) effects.Pulse(now, Live());
    }

    private bool StillPlaying(Session round) => _round == round && round.Rules.CanRespawn;

    internal bool IsLivePawn(uint player, uint pawn, out InfectionPlayer entry)
    {
        entry = default;
        if ((!Active && !_closing) || _round is not { } round || round.Rules.IsDead(player) ||
            host.Find(player) is not { } current || current.AlivePawn != pawn || current.Side == InfectionSide.Observer ||
            current.Side != round.Rules.Side(player)) return false;
        entry = current;
        return true;
    }

    private void BeginNativeRound(double now)
    {
        _nativeBootstrapAttempted = true;
        _awaitingNativeRoundUntil = now + 15;
        host.BeginNativeRound();
    }

    internal IReadOnlyList<InfectionPlayer> Live() => _round is { } round
        ? host.Players().Where(p => p.AlivePawn.HasValue && p.Side != InfectionSide.Observer &&
            p.Side == round.Rules.Side(p.Id) && !round.Rules.IsDead(p.Id)).ToArray()
        : [];

    private void OpenRound(double now)
    {
        var roster = host.Players().Where(p => p.Side != InfectionSide.Observer).ToArray();
        if (roster.Length < 3)
        {
            host.Announce("生化首测：至少 3 名玩家选择队伍后才开打。");
            return;
        }
        var order = roster.Select(p => p.Id).ToArray();
        shuffle(order);
        int guardCount = tuning.GuardCount(order.Length);
        var round = new Session(new(order[..guardCount], order[guardCount..], now), guardCount);
        _round = round;
        RoundOpened?.Invoke(Round!.Value);
        foreach (var player in roster)
        {
            if (!StillPlaying(round)) return;
            var side = round.Rules.Side(player.Id);
            if (side == InfectionSide.Observer || round.Rules.IsDead(player.Id)) continue;
            if (player.Side != side || player.AlivePawn is null)
            {
                respawn.Spawn(player.Id, side);
                if (!StillPlaying(round)) return;
                if (round.Rules.Side(player.Id) != side || round.Rules.IsDead(player.Id)) continue;
            }
            if (host.Find(player.Id) is not { AlivePawn: not null } p || p.Side != side)
                throw new InvalidOperationException("无法让全部参赛者在原生出生点就位。");
            RefreshLoadout(player.Id);
        }
        if (effects is not null)
        {
            effects.Open(now);
            if (!StillPlaying(round)) return;
            foreach (var player in Live())
            {
                if (!StillPlaying(round)) return;
                if (player.AlivePawn is uint pawn && IsLivePawn(player.Id, pawn, out var current))
                    effects.Spawned(current, repeat: false, now, Live);
            }
            if (!StillPlaying(round)) return;
            effects.Pulse(now, Live());
        }
        if (!StillPlaying(round)) return;
        Assigned?.Invoke();
        if (!StillPlaying(round)) return;
        host.Announce($"生化首测：{guardCount} 名 CT 守卫对 {order.Length - guardCount} 名 T 感染者；初始 5 分钟，每次有效击杀减 0.5 秒，倒计时结束时仍有守卫存活即获胜。");
    }
}
