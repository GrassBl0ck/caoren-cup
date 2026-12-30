using CaotaiCup.Contracts;
using CaotaiCup.Features;
using CaotaiCup.Contracts.MatchRuntime;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;
using System.Numerics;

namespace Caoren.AbilityMode;

public sealed partial class CounterStrikeAbilityRuntimeAdapter
{
    private readonly AbilityRewindClock _istaruClock = new();
    private readonly AbilityRewindHistory _istaruHistory = new();
    private readonly IstaruRoundTimeLease _istaruRoundTime = new(ReadIstaruCvar, WriteIstaruCvar);
    private CCSGameRulesProxy? _gameRulesProxy;
    private long _istaruSampleAfter;
    private long _istaruGameplayTime;

    private CCSGameRules? ReadGameRules()
    {
        if (_gameRulesProxy is not { IsValid: true })
            _gameRulesProxy = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
                .FirstOrDefault(proxy => proxy.IsValid);
        return _gameRulesProxy?.GameRules;
    }

    private static AbilityRewindRound? IstaruRound(AbilityMatchState? state) =>
        IsCurrentRoundOngoing(state) && state?.CurrentRoundKey is { } key
            ? new(state.MatchId, state.Revision, state.RuntimeEpoch, key) : null;

    private static MatchRuntimeSnapshot? ReadFormalAbilitySnapshot(AbilityMatchState state)
    {
        var formal = (CaotaiCupCoreAccess.TryGet() as ICaotaiCupFormalMatch)?.FormalMatch.Snapshot;
        return formal?.MatchId == state.MatchId ? formal : null;
    }

    private void TickIstaruCapture()
    {
        var state = Controller.Runtime.State;
        if (!_roleRegistry.IsEnabled("istaru") || IstaruRound(state) is not { } round
            || !state!.Seats.Values.Any(seat => seat.AbilityId == "istaru") || ReadGameRules() is not { } rules) return;
        var formal = ReadFormalAbilitySnapshot(state);
        var active = !rules.WarmupPeriod && !rules.FreezePeriod && !rules.GamePaused && !rules.MatchWaitingForResume
            && rules.RoundWinStatus == 0 && (formal is null || (formal.PauseState == MatchPauseState.Running && !formal.SideSwapPending));
        var clock = _istaruClock.Observe(round, Server.TickCount, Server.TickInterval, active, rules.RoundTime);
        if (clock.NewTimeline)
        {
            _istaruHistory.Clear();
            _istaruSampleAfter = 0;
        }
        _istaruGameplayTime = clock.Milliseconds;
        if (!active || clock.Milliseconds < _istaruSampleAfter) return;
        _istaruSampleAfter = clock.Milliseconds + 250;
        if (CaptureIstaruFrame(state, round, rules, clock.Milliseconds) is { } frame)
            _istaruHistory.Record(frame);
    }

    private AbilityRewindFrame? CaptureIstaruFrame(AbilityMatchState state, AbilityRewindRound round, CCSGameRules rules, long milliseconds)
    {
        try { return ReadIstaruFrame(state, round, rules, milliseconds); }
        catch (Exception error)
        {
            _plugin.Logger.LogDebug(error, "本次异能回溯快照不完整。");
            return null;
        }
    }

    private AbilityRewindFrame? ReadIstaruFrame(AbilityMatchState state, AbilityRewindRound round, CCSGameRules rules, long milliseconds)
    {
        if (rules.RoundTime <= 0 || !float.IsFinite(rules.RoundStartTime)) return null;
        var players = new List<AbilityRewindPlayer>(state.Seats.Count);
        var weapons = new List<AbilityRewindWeapon>();
        var online = Utilities.GetPlayers().Where(player => TryParticipant(player, out _)).ToLookup(AbilityIdentity.KeyFor);
        var now = DateTimeOffset.UtcNow;
        foreach (var seat in state.Seats.Values)
        {
            var candidates = online[seat.CurrentSteamId].ToArray();
            if (candidates.Length != 1 || candidates[0] is not { PlayerPawn.Value: { IsValid: true } pawn } player
                || pawn.AbsOrigin is not { } origin || pawn.EyeAngles is not { } angles || player.InGameMoneyServices is not { } money)
                return null; // An incomplete sample is not equivalent to a snapshot of the whole match.
            var alive = player.PawnIsAlive;
            var gear = pawn.ItemServices?.As<CCSPlayer_ItemServices>();
            if (alive && (gear is null || pawn.WeaponServices is null || pawn.Health <= 0)) return null;
            uint? activeWeapon = null;
            if (alive && pawn.WeaponServices is { } inventory)
            {
                var grenadeAmmo = CaotaiCupGrenadeSupply.Inventory(pawn);
                foreach (var handle in inventory.MyWeapons)
                {
                    if (handle.Value is not { IsValid: true } weapon || weapon.OwnerEntity.Raw != pawn.EntityHandle.Raw) continue;
                    var snapshot = CaptureIstaruWeapon(weapon, seat.SeatId, grenadeAmmo);
                    weapons.Add(snapshot);
                    if (inventory.ActiveWeapon.Raw == snapshot.EntityId) activeWeapon = snapshot.EntityId;
                }
            }
            var role = new AbilityRewindRole(seat.Charge, seat.ChargePurchasedThisRound, seat.AbilityUsedThisRound,
                seat.LifeSequence, seat.CurrentLifeKey, seat.CrossRoundState, seat.RoundTemporaryState,
                seat.RecoverableUntil.ToDictionary(entry => entry.Key, entry => entry.Value - now, StringComparer.Ordinal),
                seat.PurchaseCount);
            players.Add(new(seat.SeatId, seat.AbilityId, alive, FromEngineVector(origin), new(angles.X, angles.Y, angles.Z),
                FromEngineVector(pawn.AbsVelocity), alive ? pawn.Health : 0, pawn.ArmorValue,
                gear?.HasHelmet ?? false, gear?.HasDefuser ?? false, money.Account, role, activeWeapon,
                ReadIstaruPawn(pawn), seat.CurrentSteamId));
        }
        AbilityRewindWeapon? looseBomb = null;
        if (!rules.BombPlanted && !weapons.Any(weapon => weapon.IsC4))
        {
            var bombs = Utilities.FindAllEntitiesByDesignerName<CBasePlayerWeapon>("weapon_c4")
                .Where(entity => entity.IsValid).ToArray();
            if (bombs.Length > 1) return null;
            if (bombs.Length == 1)
            {
                var entity = bombs[0];
                if (entity.OwnerEntity.Value is { IsValid: true } || entity.AbsOrigin is not { } position
                    || entity.AbsRotation is not { } angles) return null;
                looseBomb = CaptureIstaruWeapon(entity, owner: null) with
                {
                    LoosePosition = FromEngineVector(position),
                    LooseAngles = new(angles.X, angles.Y, angles.Z),
                    LooseVelocity = FromEngineVector(entity.AbsVelocity),
                };
            }
        }
        var secondsLeft = Math.Clamp((double)rules.RoundStartTime + rules.RoundTime - Server.CurrentTime, 0, rules.RoundTime);
        var lifePrefix = round.RoundKey + ":";
        return new(round, milliseconds, secondsLeft, players, weapons,
            state.SettledLives.Where(life => life.StartsWith(lifePrefix, StringComparison.Ordinal)).ToArray(),
            CapturedAt: now, LooseBomb: looseBomb, SnowKicks: _roles.SnowGolem.CaptureRewindKicks(now));
    }

    private static AbilityRewindPawn ReadIstaruPawn(CCSPlayerPawn pawn) =>
        new(pawn.MaxHealth, pawn.LifeState, (int)pawn.PlayerState, (int)pawn.MoveType,
            (int)pawn.ActualMoveType, (int)pawn.Collision.SolidType, pawn.TakesDamage, (int)pawn.RenderMode);

    private static AbilityRewindWeapon CaptureIstaruWeapon(CBasePlayerWeapon weapon, string? owner,
        IReadOnlyDictionary<string, int>? grenadeAmmo = null)
    {
        int? grenade = grenadeAmmo is not null && grenadeAmmo.TryGetValue(weapon.DesignerName, out var count) ? count : null;
        var reserve = weapon.ReserveAmmo.ToArray();
        return new(weapon.EntityHandle.Raw, weapon.DesignerName, owner, weapon.Clip1, reserve.Length == 0 ? 0 : reserve[0],
            weapon.DesignerName == "weapon_c4", weapon.Clip2, reserve, grenade);
    }

    private AbilityEffectResult PrepareIstaruRewind(AbilitySeatState caster, int charge)
    {
        if (charge < caster.Definition.ChargeCap) return AbilityEffectResult.Failed("INSUFFICIENT_CHARGE", "伊斯塔露需要充满才能回溯。");
        if (IstaruRound(Controller.Runtime.State) is not { } round || Controller.Runtime.State is not { } state
            || ReadGameRules() is not { FreezePeriod: false, WarmupPeriod: false, GamePaused: false,
                MatchWaitingForResume: false, RoundWinStatus: 0 } rules
            || ReadFormalAbilitySnapshot(state) is { PauseState: not MatchPauseState.Running } or { SideSwapPending: true })
            return AbilityEffectResult.Failed("INVALID_PHASE", "只能在当前正式回合的进行时间内回溯。");
        if (_istaruClock.InitialRoundSeconds is not { } initialRoundSeconds
            || _istaruHistory.Find(round, _istaruGameplayTime) is not { } saved)
            return AbilityEffectResult.Failed("REWIND_HISTORY_INCOMPLETE", "本回合尚未取得完整的 15 秒前快照。");
        if (CaptureIstaruFrame(state, round, rules, _istaruGameplayTime) is not { } live)
            return AbilityEffectResult.Failed("REWIND_ROSTER_UNAVAILABLE", "当前比赛席位无法完整读取，未改动对局。");

        var weapons = live.InventoryAndBomb().ToList();
        var currentIds = weapons.Select(weapon => weapon.EntityId).ToHashSet();
        foreach (var weapon in saved.InventoryAndBomb())
        {
            if (currentIds.Contains(weapon.EntityId) || (weapon.IsC4 && rules.BombPlanted)) continue;
            if (new CHandle<CBasePlayerWeapon>(weapon.EntityId).Value is not { IsValid: true } entity) continue;
            if (entity.OwnerEntity.Value is { IsValid: true, DesignerName: "player" })
                return AbilityEffectResult.Failed("REWIND_WEAPON_OWNER_UNKNOWN", "存在不在本场名单中的武器持有者，未改动对局。");
            weapons.Add(CaptureIstaruWeapon(entity, owner: null));
        }
        if (AbilityRewindPlanner.Build(round, saved, caster.SeatId, live.Players, weapons,
                rules.BombPlanted, initialRoundSeconds, GetMaximumMoney(), DateTimeOffset.UtcNow) is not { } plan)
            return AbilityEffectResult.Failed("REWIND_PLAN_REJECTED", "无法安全构造完整回溯，未改动对局。");

        return ApplyIstaruRewind(state, rules, live, weapons, plan);
    }

    private void ApplyIstaruRoundClock()
    {
        if (!_roleRegistry.IsEnabled("istaru") || Controller.Runtime.State is not { Lifecycle: not AbilityRuntimeLifecycle.Stopped } state
            || ReadGameRules() is not { WarmupPeriod: false } rules || state.Seats.Values.FirstOrDefault(seat => seat.AbilityId == "istaru") is not { } caster)
        {
            ReleaseIstaruRoundClock();
            return;
        }
        var formal = ReadFormalAbilitySnapshot(state);
        var formalPlay = formal is { SideSwapPending: false, Stage: MatchStage.GoingLive or MatchStage.FirstHalf or MatchStage.SecondHalf or MatchStage.Overtime };
        if (formal is not null ? !formalPlay : !IsRunning())
        {
            ReleaseIstaruRoundClock();
            return;
        }
        bool? formalTeamA = formalPlay && formal is not null
            ? formal.TeamAEngineSide == EngineSide.CounterTerrorist : null;
        var observed = Utilities.GetPlayers().Where(player => TryParticipant(player, out _)
            && player.Team is CsTeam.CounterTerrorist or CsTeam.Terrorist)
            .Select(player => (Seat: FindSeat(player), player.TeamNum)).Where(player => player.Seat is not null)
            .Select(player => (player.Seat!.RosterTeam, player.TeamNum == (byte)CsTeam.CounterTerrorist));
        var switchObservedSides = rules.SwitchingTeamsAtRoundReset || rules.SwapTeamsOnRestart;
        if (AbilityRewindRules.ResolveRosterSide(caster.RosterTeam, observed, formalTeamA, switchObservedSides) is not { } ct
            || !_istaruRoundTime.TryApply(ct))
        {
            ReleaseIstaruRoundClock();
            _plugin.Logger.LogWarning("伊斯塔露未能确认本回合阵营或计时设置。");
        }
    }

    private void ClearIstaruHistory()
    {
        _istaruHistory.Clear();
        _istaruClock.Clear();
        _gameRulesProxy = null;
        _istaruSampleAfter = 0;
        _istaruGameplayTime = 0;
    }

    private void ReleaseIstaruRoundClock()
    {
        if (!_istaruRoundTime.Release()) _plugin.Logger.LogWarning("未能恢复伊斯塔露修改的回合计时参数。");
    }

    private static float? ReadIstaruCvar(string name)
    {
        var cvar = ManagedCvarScope.FindVariable(name);
        return cvar?.Type switch
        {
            ConVarType.Int32 => cvar.As<int>().Value,
            ConVarType.Float32 => cvar.As<float>().Value,
            _ => null,
        };
    }

    private static void WriteIstaruCvar(string name, float value)
    {
        var cvar = ManagedCvarScope.FindVariable(name) ?? throw new InvalidOperationException($"缺少 {name}。");
        if (cvar.Type == ConVarType.Float32) cvar.As<float>().Value = value;
        else if (cvar.Type == ConVarType.Int32 && value == MathF.Truncate(value)) cvar.As<int>().Value = (int)value;
        else throw new InvalidOperationException($"不支持 {name} 的参数类型。");
    }
}
