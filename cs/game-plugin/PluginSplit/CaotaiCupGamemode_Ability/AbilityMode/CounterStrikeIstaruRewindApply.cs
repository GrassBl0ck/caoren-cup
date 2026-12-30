using System.Reflection;
using System.Runtime.CompilerServices;
using CaotaiCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;
using System.Numerics;
using Vector = CounterStrikeSharp.API.Modules.Utils.Vector;

namespace Caoren.AbilityMode;

public sealed partial class CounterStrikeAbilityRuntimeAdapter
{
    private CounterStrikeIstaruNative? _istaruNative;
    private bool _istaruRollbackFailed;

    private sealed record IstaruObserver(int DesiredMode, uint DesiredTarget, byte Mode, uint Target);
    private sealed record IstaruLife(CCSPlayerController Controller, CCSPlayerPawn Pawn,
        CBasePlayerPawn? Observer, IstaruObserver Camera, AbilitySeatState Seat,
        AbilityRewindPlayer Before, AbilityRewindPlayerPlan Restore, Vector3 Destination,
        ushort[]? InventoryAmmo, int? Kills, int? Deaths);
    private sealed record IstaruLoosePose(Vector Position, QAngle Angles, Vector Velocity);

    private sealed class IstaruItem(AbilityRewindWeapon? before, AbilityRewindWeapon? restore,
        CBasePlayerWeapon? entity, IstaruLoosePose? loosePose)
    {
        public AbilityRewindWeapon? Before { get; } = before;
        public AbilityRewindWeapon? Restore { get; } = restore;
        public CBasePlayerWeapon? Entity { get; set; } = entity;
        public IstaruLoosePose? LoosePose { get; } = loosePose;
        public CBasePlayerWeapon Weapon => Entity is { IsValid: true } weapon ? weapon
            : throw new InvalidOperationException("回溯中的武器实体已失效。");
    }

    private readonly CancellationTokenSource _rewindWarmup = new();
    private IstaruWarmup? _istaruPreparation;

    // Only compile managed method bodies. Do not call engine code, issue a test
    // cast or read match state on the worker.
    internal static void PrepareRewindMethods(CancellationToken token, Action<RuntimeMethodHandle> compile)
    {
        const BindingFlags flags = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static
            | BindingFlags.Public | BindingFlags.NonPublic;
        Type[] roots = [typeof(CounterStrikeAbilityRuntimeAdapter), typeof(AbilityRewindPlanner),
            typeof(AbilityRewindHistory), typeof(AbilityRewindRoleClock), typeof(AbilityLandingSearch), typeof(IstaruRewindTransaction),
            typeof(CounterStrikeIstaruNative), typeof(AbilityCommandService), typeof(AbilityRoleCoordinator),
            typeof(AbilityCommandResult), typeof(AbilityEffectResult), typeof(ChargeService)];
        foreach (var root in roots)
        foreach (var owner in root.GetNestedTypes(BindingFlags.NonPublic).Prepend(root))
        foreach (var method in owner.GetMethods(flags).Cast<MethodBase>().Concat(owner.GetConstructors(flags)))
        {
            if (token.IsCancellationRequested) return;
            if (root == typeof(CounterStrikeAbilityRuntimeAdapter)
                && !owner.Name.StartsWith("Istaru", StringComparison.Ordinal)
                && !method.Name.Contains("Istaru", StringComparison.Ordinal)
                && !method.Name.Contains(nameof(UseUltimate), StringComparison.Ordinal)
                && method.Name is not (nameof(CreateBoundUltimateContext) or nameof(ToEngineVector))) continue;
            if (root == typeof(AbilityRoleCoordinator)
                && !method.Name.Contains("BuildActiveHandlers", StringComparison.Ordinal)
                && method.Name != nameof(IAbilityEffectHandler.TryCreateEffect)) continue;
            if (root == typeof(AbilityCommandResult) && method.Name != nameof(AbilityCommandResult.Success)) continue;
            if (root == typeof(AbilityEffectResult) && method.Name != nameof(AbilityEffectResult.Succeeded)) continue;
            if (root == typeof(ChargeService) && method.Name != nameof(ChargeService.TrySpend)) continue;
            if (method.IsAbstract || method.ContainsGenericParameters || method.GetMethodBody() is null) continue;
            compile(method.MethodHandle);
        }
    }

    // Prepare the managed wrappers seen on the cold path without constructing
    // engine objects, allocating native handles or calling into the server.
    internal static void PrepareIstaruWrappers(CancellationToken token, Action<RuntimeMethodHandle> compile)
    {
        const BindingFlags flags = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static
            | BindingFlags.Public | BindingFlags.NonPublic;
        Type[] types = [typeof(Vector), typeof(QAngle), typeof(NativeAPI), typeof(CCSPlayerController),
            typeof(CBasePlayerPawn), typeof(CPlayer_ObserverServices), typeof(CPlayer_WeaponServices)];
        foreach (var type in types)
        foreach (var method in type.GetMethods(flags))
        {
            if (token.IsCancellationRequested) return;
            if (method.Name is not ("EnsureNativeHandle" or "TraceHullShape" or "get_ObserverPawn"
                or "get_DesiredObserverTarget" or "get_DesiredObserverMode" or "get_ObserverServices"
                or "get_ObserverTarget" or "get_ObserverMode" or "get_Ammo")) continue;
            if (!method.ContainsGenericParameters && method.GetMethodBody() is not null) compile(method.MethodHandle);
        }
    }

    private void RegisterIstaruNative()
    {
        if (!_roleRegistry.IsEnabled("istaru")) return;
        try { _istaruNative = CounterStrikeIstaruNative.TryBind(); }
        catch (Exception error) { _plugin.Logger.LogWarning(error, "伊斯塔露无法确认回溯引擎入口。"); }
        if (_istaruNative is null) return;
        _istaruPreparation = new IstaruWarmup();
        var token = _rewindWarmup.Token;
        _ = Task.Run(() =>
        {
            try
            {
                PrepareRewindMethods(token, RuntimeHelpers.PrepareMethod);
                PrepareIstaruWrappers(token, RuntimeHelpers.PrepareMethod);
            }
            catch (Exception error) { Console.Error.WriteLine($"[草台杯] 回溯预热未完成：{error.Message}"); }
        }, token);
    }

    private AbilityEffectResult ApplyIstaruRewind(AbilityMatchState state, CCSGameRules rules, AbilityRewindFrame live,
        IReadOnlyList<AbilityRewindWeapon> liveWeapons, AbilityRewindPlan plan)
    {
        if (_istaruRollbackFailed)
            return AbilityEffectResult.Failed("REWIND_RECOVERY_REQUIRED", "之前的回溯未完整撤回，请管理员检查本场状态。");
        if (_istaruNative is not { } native)
            return AbilityEffectResult.Failed("REWIND_ENGINE_UNSUPPORTED", "当前专用服版本尚未验证完整回溯。");

        var transaction = new IstaruRewindTransaction();
        var startTick = Server.TickCount;
        var now = DateTimeOffset.UtcNow;
        var beforeRoundTime = rules.RoundTime;
        var planted = rules.BombPlanted;
        var wasBombDropped = rules.BombDropped;
        var unplantedBomb = plan.Weapons.FirstOrDefault(weapon => weapon.Desired.IsC4);
        var expectedBombDropped = !planted && unplantedBomb is not null
            ? unplantedBomb.Desired.OwnerSeatId is null : wasBombDropped;
        var liveBombs = planted ? Utilities.FindAllEntitiesByDesignerName<CPlantedC4>("planted_c4")
            .Where(bomb => bomb.IsValid && bomb.BombTicking).ToArray() : [];
        if (planted && liveBombs.Length != 1)
            return AbilityEffectResult.Failed("REWIND_BOMB_UNAVAILABLE", "无法确认已安放 C4 的引信，未改动对局。");
        var activeBomb = liveBombs.SingleOrDefault();
        var fuse = activeBomb?.C4Blow;

        Dictionary<string, IstaruLife> lives;
        Dictionary<uint, IstaruItem> items;
        try
        {
            lives = ResolveIstaruLives(state, live, plan);
            items = ResolveIstaruItems(lives, liveWeapons, plan);
        }
        catch (Exception reason)
        {
            _plugin.Logger.LogDebug(reason, "伊斯塔露未通过引擎回溯预检。");
            return AbilityEffectResult.Failed("REWIND_ENGINE_PREFLIGHT", "有玩家或装备尚不能安全恢复，未改动对局。");
        }

        try
        {
            foreach (var item in items.Values.Where(item => item.Before?.OwnerSeatId is not null
                && item.Before.OwnerSeatId != item.Restore?.OwnerSeatId))
            {
                var source = lives[item.Before!.OwnerSeatId!];
                transaction.Apply($"drop:{item.Before.EntityId}", () => DropIstaruWeapon(native, source, item.Weapon),
                    () => PickIstaruWeapon(native, source, item.Weapon));
            }

            foreach (var life in lives.Values.Where(life => !life.Before.Alive && life.Restore.Desired.Alive))
            {
                transaction.Apply($"revive:{life.Seat.SeatId}",
                    () => SetIstaruLife(native, life, life.Restore.Desired, cameraTarget: null),
                    () => RestoreIstaruLife(native, life));
            }

            foreach (var life in lives.Values)
            {
                transaction.Apply($"player:{life.Seat.SeatId}",
                    () => WriteIstaruPlayer(native, life, life.Restore.Desired, life.Destination),
                    () => WriteIstaruPlayer(native, life, life.Before, life.Before.Position));
            }

            foreach (var (id, item) in items)
            {
                if (item.Restore is not { } desired) continue;
                if (item.Entity is null)
                {
                    var receiver = desired.OwnerSeatId is { } slot ? lives[slot]
                        : lives.Values.First(life => life.Restore.Desired.Alive && life.Controller.Team == CsTeam.Terrorist);
                    transaction.Apply($"recreate:{id}:{desired.Item}",
                        () => RecreateIstaruWeapon(native, item, desired, receiver),
                        () => UndoIstaruWeaponCreation(native, item, receiver));
                }

                if (item.Before is { } original && desired.OwnerSeatId is { } owner && owner != original.OwnerSeatId)
                {
                    var receiver = lives[owner];
                    var previousOwner = original.OwnerSeatId ?? "ground";
                    transaction.Apply($"pickup:{id}:{previousOwner}->{owner}", () => PickIstaruWeapon(native, receiver, item.Weapon), () =>
                    {
                        DropIstaruWeapon(native, receiver, item.Weapon);
                        RestoreIstaruLoosePose(item);
                    });
                }
                else if (desired.LoosePosition is { } loose)
                {
                    transaction.Apply($"loose-bomb:{id}", () => item.Weapon.Teleport(ToEngineVector(loose),
                            desired.LooseAngles is { } angles ? new QAngle(angles.X, angles.Y, angles.Z) : null,
                            ToEngineVector(desired.LooseVelocity ?? Vector3.Zero)),
                        () => RestoreIstaruLoosePose(item));
                }

                transaction.Apply($"weapon-ammo:{id}", () => WriteIstaruWeaponAmmo(item.Weapon, desired),
                    () => { if (item.Before is { } before) WriteIstaruWeaponAmmo(item.Weapon, before); });
            }

            foreach (var life in lives.Values.Where(life => life.Restore.Desired.Alive))
                SelectIstaruWeapon(native, life, life.Restore.Desired.ActiveWeapon, items);

            // Position and equip the new set of living players before choosing a spectator target.
            foreach (var life in lives.Values.Where(life => life.Before.Alive && !life.Restore.Desired.Alive))
            {
                var target = FindIstaruCameraTarget(life, lives);
                transaction.Apply($"death:{life.Seat.SeatId}",
                    () => SetIstaruLife(native, life, life.Restore.Desired, target),
                    () => RestoreIstaruLife(native, life));
            }

            // Direct native equip changes the C4 entity's owner but can leave the map's
            // dropped-bomb flag stale. Keep both representations of the unplanted bomb in sync.
            if (!planted && unplantedBomb is not null) rules.BombDropped = expectedBombDropped;
            transaction.Apply("round-clock", () => native.SetRoundRemaining(rules, (float)plan.RoundSecondsLeft),
                () => rules.RoundTime = beforeRoundTime);
            VerifyIstaruWorld(rules, lives, items, plan, startTick, activeBomb, fuse, expectedBombDropped);

            transaction.Apply("role-ledger", () => ApplyIstaruLedger(state, lives.Values, plan, now),
                () => RestoreIstaruLedger(state, live, lives.Values, now));
        }
        catch (Exception reason)
        {
            var failedStep = transaction.StepInProgress ?? "world-check";
            var errors = transaction.Rollback().ToList();
            foreach (var item in items.Values.Where(item => item.Before is not null))
            {
                try { WriteIstaruWeaponAmmo(item.Weapon, item.Before!); }
                catch (Exception error) { errors.Add(error); }
            }
            foreach (var life in lives.Values)
            {
                try
                {
                    if (life.InventoryAmmo is { } ammo && life.Pawn.WeaponServices is { } services)
                        ammo.AsSpan().CopyTo(services.Ammo);
                    if (life.Before.Alive) SelectIstaruWeapon(native, life, life.Before.ActiveWeapon, items: null);
                }
                catch (Exception error) { errors.Add(error); }
            }
            if (!planted) rules.BombDropped = wasBombDropped;
            if (lives.Values.Any(life => !IstaruMatchStatisticsIntact(life) || !IstaruPlayerMatches(life, life.Before, life.Before.Position))
                || items.Values.Any(item => item.Before is { } before && !IstaruItemMatches(item, before, lives))
                || rules.RoundWinStatus != 0 || rules.RoundTime != beforeRoundTime || rules.BombPlanted != planted
                || rules.BombDropped != wasBombDropped || (fuse is not null && activeBomb?.C4Blow != fuse))
                errors.Add(new InvalidOperationException("撤回后生死、统计或回合计时与原状态不同。"));
            if (errors.Count != 0)
            {
                _istaruRollbackFailed = true;
                _plugin.Logger.LogCritical(new AggregateException(errors.Prepend(reason)),
                    "伊斯塔露在 {Step} 失败且未能完整撤回；此插件会话禁用再次施放。", failedStep);
                return AbilityEffectResult.Failed("REWIND_RECOVERY_REQUIRED", "回溯未完整撤回，未消耗充能，请管理员检查本场状态。");
            }
            _plugin.Logger.LogWarning(reason, "伊斯塔露在 {Step} 失败；本 tick 已撤回。", failedStep);
            return AbilityEffectResult.Failed("REWIND_ROLLED_BACK", "无法恢复完整回溯，已撤回且未消耗充能。");
        }

        transaction.Commit();
        // Irreversible destruction happens only after every origin, owner, deadline and role ledger has been checked.
        foreach (var item in items.Values.Where(item => item.Restore is null))
            RemoveIstaruSurplus(item.Entity);
        _callbackGeneration++;
        _pendingDamage.Clear();
        _lastDamageByVictim.Clear();
        _candidateEnvironmentHits.Clear();
        _candidateSnowScoreCredits.Clear();
        _roles.SnowGolem.RestoreRewindKicks(plan.SnowKicks, now);
        _istaruHistory.Clear();
        return AbilityEffectResult.Succeeded();
    }

    private void RemoveIstaruSurplus(CBasePlayerWeapon? item)
    {
        if (item is not { IsValid: true } || item.OwnerEntity.Value is { IsValid: true }) return;
        var handle = new CHandle<CBasePlayerWeapon>(item.EntityHandle.Raw);
        try { item.Remove(); }
        catch (Exception error)
        {
            // The cast is already committed. Never skip its charge consumption because of deferred cleanup.
            _plugin.Logger.LogWarning(error, "伊斯塔露多余武器将于下一帧再次清理。");
            Server.NextFrame(() =>
            {
                if (handle.Value is not { IsValid: true } loose || loose.OwnerEntity.Value is { IsValid: true }) return;
                try { loose.Remove(); }
                catch (Exception retry) { _plugin.Logger.LogError(retry, "伊斯塔露多余武器清理未完成。"); }
            });
        }
    }

    private Dictionary<string, IstaruLife> ResolveIstaruLives(AbilityMatchState state, AbilityRewindFrame live, AbilityRewindPlan plan)
    {
        var result = new Dictionary<string, IstaruLife>(StringComparer.Ordinal);
        var current = live.Players.ToDictionary(player => player.SeatId, StringComparer.Ordinal);
        var bySteam = Utilities.GetPlayers().Where(player => player.IsValid && !player.IsHLTV
            && player.Team is CsTeam.CounterTerrorist or CsTeam.Terrorist).ToLookup(AbilityIdentity.KeyFor);
        var reservations = ReserveIstaruLandings(plan, current);
        foreach (var target in plan.Players)
        {
            var desired = target.Desired;
            var seat = state.Seats[desired.SeatId];
            var before = current[seat.SeatId];
            var controller = bySteam[seat.CurrentSteamId].Single();
            if (controller.PlayerPawn.Value is not { IsValid: true } pawn || controller.InGameMoneyServices is null
                || controller.PawnIsAlive != before.Alive || before.Pawn is not { MaximumHealth: > 0 }
                || desired.Pawn is not { MaximumHealth: > 0 }
                || ((before.Alive || desired.Alive) && (pawn.ItemServices is null || pawn.WeaponServices is null)))
                throw new InvalidOperationException($"席位 {seat.SeatId} 原玩家实体或状态不可读取。");

            var observer = controller.ObserverPawn.Value;
            var camera = observer?.ObserverServices;
            if (before.Alive != desired.Alive
                && (observer is not { IsValid: true } || camera is null
                    || controller.Pawn.Raw != (before.Alive ? pawn.EntityHandle.Raw : observer.EntityHandle.Raw)))
                throw new InvalidOperationException($"席位 {seat.SeatId} 正处于引擎生死切换中。");

            var landing = desired.Position;
            if (desired.Alive)
            {
                reservations.Remove(seat.SeatId);
                landing = AbilityLandingSearch.Find(desired.Position, point => VerifyIstaruLanding(pawn, point, reservations.Values))
                    ?? before.Position;
                reservations.Add(seat.SeatId, landing);
            }
            var stats = controller.ActionTrackingServices?.MatchStats;
            result.Add(seat.SeatId, new(controller, pawn, observer,
                new(controller.DesiredObserverMode, controller.DesiredObserverTarget.Raw, camera?.ObserverMode ?? 0,
                    camera?.ObserverTarget.Raw ?? uint.MaxValue), seat, before, target, landing,
                pawn.WeaponServices?.Ammo.ToArray(), stats?.Kills, stats?.Deaths));
        }
        return result;
    }

    internal static Dictionary<string, Vector3> ReserveIstaruLandings(AbilityRewindPlan plan,
        IReadOnlyDictionary<string, AbilityRewindPlayer> current) =>
        plan.Players.Where(player => player.Desired.Alive)
            .ToDictionary(player => player.Desired.SeatId, player => current[player.Desired.SeatId].Position, StringComparer.Ordinal);

    private static Vector3? VerifyIstaruLanding(CCSPlayerPawn pawn, Vector3 point, IEnumerable<Vector3> reservations)
    {
        if (reservations.Any(reserved => IntersectsIstaruPlayer(reserved, point))) return null;
        var room = Trace.TraceHullShape(ToEngineVector(point), ToEngineVector(point + new Vector3(0, 0, 0.5f)),
            new(-16, -16, 0), new(16, 16, 72), pawn);
        return !room.IsAllSolid && !room.DidHit() && room.Fraction >= 1 ? point : null;
    }

    internal static bool IntersectsIstaruPlayer(Vector3 left, Vector3 right)
    {
        var difference = left - right;
        return Math.Abs(difference.X) < 32 && Math.Abs(difference.Y) < 32 && Math.Abs(difference.Z) < 72;
    }

    internal static Dictionary<uint, AbilityRewindWeapon> IndexIstaruWeapons(IReadOnlyList<AbilityRewindWeapon> weapons) =>
        weapons.ToDictionary(weapon => weapon.EntityId);

    private static Dictionary<uint, IstaruItem> ResolveIstaruItems(IReadOnlyDictionary<string, IstaruLife> lives,
        IReadOnlyList<AbilityRewindWeapon> liveWeapons, AbilityRewindPlan plan)
    {
        var result = new Dictionary<uint, IstaruItem>();
        var before = IndexIstaruWeapons(liveWeapons);
        foreach (var restore in plan.Weapons)
            AddItem(restore.Desired.EntityId, restore.Desired, restore.Recreate);
        foreach (var remove in plan.RemoveWeapons)
            AddItem(remove, null, recreate: false);
        return result;

        void AddItem(uint id, AbilityRewindWeapon? desired, bool recreate)
        {
            var snapshot = before.GetValueOrDefault(id);
            var entity = new CHandle<CBasePlayerWeapon>(id).Value;
            if (recreate)
            {
                if (entity is { IsValid: true } || desired is null || !desired.Item.StartsWith("weapon_", StringComparison.Ordinal))
                    throw new InvalidOperationException($"无法补建武器 {id}。");
                if (desired.OwnerSeatId is null
                    && !lives.Values.Any(life => life.Restore.Desired.Alive && life.Controller.Team == CsTeam.Terrorist))
                    throw new InvalidOperationException("没有可补建已丢失 C4 的存活 T 席位。");
                result.Add(id, new(null, desired, null, null));
                return;
            }
            if (snapshot is null || entity is not { IsValid: true } || entity.DesignerName != snapshot.Item)
                throw new InvalidOperationException($"武器 {id} 无法确认原实体。");
            if (snapshot.OwnerSeatId is { } owner)
            {
                if (!HasIstaruWeapon(lives[owner], entity))
                    throw new InvalidOperationException($"武器 {id} 的原持有人已变化。");
                result.Add(id, new(snapshot, desired, entity, null));
                return;
            }
            if (entity.OwnerEntity.Value is { IsValid: true } || entity.AbsOrigin is not { } origin || entity.AbsRotation is not { } angles)
                throw new InvalidOperationException($"武器 {id} 不在可取回的掉落状态。");
            var velocity = entity.AbsVelocity;
            result.Add(id, new(snapshot, desired, entity, new(new(origin.X, origin.Y, origin.Z),
                new(angles.X, angles.Y, angles.Z), new(velocity.X, velocity.Y, velocity.Z))));
        }
    }

    private static bool HasIstaruWeapon(IstaruLife life, CBasePlayerWeapon weapon) =>
        weapon.OwnerEntity.Raw == life.Pawn.EntityHandle.Raw
        && life.Pawn.WeaponServices is { } services
        && services.MyWeapons.Any(handle => handle.Raw == weapon.EntityHandle.Raw);

    private static void DropIstaruWeapon(CounterStrikeIstaruNative native, IstaruLife life, CBasePlayerWeapon weapon)
    {
        if (weapon.OwnerEntity.Value is not { IsValid: true }) return;
        if (!HasIstaruWeapon(life, weapon) || life.Pawn.WeaponServices is not { } services)
            throw new InvalidOperationException("放下武器前持有人已变化。");
        native.Drop(services, weapon);
        if (!weapon.IsValid || weapon.OwnerEntity.Value is { IsValid: true })
            throw new InvalidOperationException("引擎未释放原武器。");
    }

    private static void PickIstaruWeapon(CounterStrikeIstaruNative native, IstaruLife life, CBasePlayerWeapon weapon)
    {
        if (HasIstaruWeapon(life, weapon)) return;
        if (weapon.OwnerEntity.Value is { IsValid: true } || life.Pawn.WeaponServices is not { } services
            || life.Pawn.AbsOrigin is not { } position || !life.Controller.PawnIsAlive)
            throw new InvalidOperationException("拾取武器前持有人不是可用的存活席位。");
        weapon.Teleport(new Vector(position.X, position.Y, position.Z + 20), null, new Vector());
        var accepted = native.Pickup(services, weapon);
        // Ordinary pickup can refuse a settled C4 even for its previous T owner.
        // The rewind already validated the recipient and can use the native attach directly.
        if (!accepted && weapon is { IsValid: true, DesignerName: "weapon_c4" }
            && life.Controller.Team == CsTeam.Terrorist && weapon.OwnerEntity.Value is not { IsValid: true }
            && !services.MyWeapons.Any(handle => handle.Value is { IsValid: true, DesignerName: "weapon_c4" }))
        {
            native.Equip(services, weapon);
            accepted = HasIstaruWeapon(life, weapon);
        }
        if (!accepted || !HasIstaruWeapon(life, weapon))
            throw new InvalidOperationException($"引擎未把 {weapon.DesignerName}#{weapon.EntityHandle.Raw} 交回席位 {life.Seat.SeatId}"
                + $" (team={life.Controller.TeamNum}, accepted={accepted}, owner={weapon.OwnerEntity.Raw})。");
    }

    private static void RestoreIstaruLoosePose(IstaruItem item)
    {
        if (item.LoosePose is { } pose)
            item.Weapon.Teleport(pose.Position, pose.Angles, pose.Velocity);
    }

    private static void RecreateIstaruWeapon(CounterStrikeIstaruNative native, IstaruItem item,
        AbilityRewindWeapon desired, IstaruLife receiver)
    {
        // Stock named-item creation initializes weapon data and inventory attachments together.
        // Raw DispatchSpawn is not valid for every stock weapon class.
        var services = receiver.Pawn.WeaponServices!;
        var existing = services.MyWeapons.Select(handle => handle.Raw).ToHashSet();
        item.Entity = receiver.Controller.GiveNamedItem<CBasePlayerWeapon>(desired.Item);
        if (item.Entity is not { IsValid: true })
            item.Entity = services.MyWeapons.Where(handle => !existing.Contains(handle.Raw)).Select(handle => handle.Value)
                .SingleOrDefault(entity => entity is { IsValid: true } && entity.DesignerName == desired.Item);
        if (item.Entity is not { IsValid: true } weapon || existing.Contains(weapon.EntityHandle.Raw)
            || weapon.DesignerName != desired.Item || !HasIstaruWeapon(receiver, weapon))
        {
            if (item.Entity is { IsValid: true } existingWeapon && existing.Contains(existingWeapon.EntityHandle.Raw))
                item.Entity = null;
            throw new InvalidOperationException($"引擎未补建 {desired.Item}。");
        }
        if (desired.OwnerSeatId is null) DropIstaruWeapon(native, receiver, weapon);
    }

    private static void UndoIstaruWeaponCreation(CounterStrikeIstaruNative native, IstaruItem item, IstaruLife receiver)
    {
        if (item.Entity is not { IsValid: true } weapon) return;
        DropIstaruWeapon(native, receiver, weapon);
        weapon.Remove();
    }

    private static void WriteIstaruWeaponAmmo(CBasePlayerWeapon weapon, AbilityRewindWeapon snapshot)
    {
        if (weapon.Clip1 != snapshot.Clip)
        {
            weapon.Clip1 = snapshot.Clip;
            Utilities.SetStateChanged(weapon, "CBasePlayerWeapon", "m_iClip1");
        }
        if (weapon.Clip2 != snapshot.SecondaryClip)
        {
            weapon.Clip2 = snapshot.SecondaryClip;
            Utilities.SetStateChanged(weapon, "CBasePlayerWeapon", "m_iClip2");
        }
        var ammoChanged = false;
        if (snapshot.Reserves is { } reserves)
        {
            if (reserves.Count != weapon.ReserveAmmo.Length)
                throw new InvalidOperationException("武器备用弹药布局不一致。");
            for (var i = 0; i < reserves.Count; i++)
            {
                if (weapon.ReserveAmmo[i] == reserves[i]) continue;
                weapon.ReserveAmmo[i] = reserves[i];
                ammoChanged = true;
            }
        }
        else if (weapon.ReserveAmmo.Length > 0 && weapon.ReserveAmmo[0] != snapshot.Reserve)
        {
            weapon.ReserveAmmo[0] = snapshot.Reserve;
            ammoChanged = true;
        }
        if (ammoChanged) Utilities.SetStateChanged(weapon, "CBasePlayerWeapon", "m_pReserveAmmo");
        if (snapshot.GrenadeUnits is not { } units || weapon.OwnerEntity.Value is not { IsValid: true } pawn) return;
        var services = pawn.As<CCSPlayerPawn>().WeaponServices;
        var index = weapon.As<CCSWeaponBase>().VData?.PrimaryAmmoType;
        if (services is null || index is null || index.Value >= services.Ammo.Length || units is < 1 or > ushort.MaxValue)
            throw new InvalidOperationException("投掷物数量无法恢复。");
        services.Ammo[index.Value] = checked((ushort)units);
    }

    private static void SelectIstaruWeapon(CounterStrikeIstaruNative native, IstaruLife life, uint? original,
        IReadOnlyDictionary<uint, IstaruItem>? items)
    {
        var inventory = life.Pawn.WeaponServices!;
        // With no usable selection in the snapshot the engine chooses the active slot.
        if (original is not { } id) return;
        var weapon = items is null ? new CHandle<CBasePlayerWeapon>(id).Value : items[id].Weapon;
        if (weapon is not { IsValid: true } || !HasIstaruWeapon(life, weapon))
            throw new InvalidOperationException("回溯中的活动武器无效。");
        if (inventory.ActiveWeapon.Raw != weapon.EntityHandle.Raw
            && (!native.Select(inventory, weapon) || inventory.ActiveWeapon.Raw != weapon.EntityHandle.Raw))
            throw new InvalidOperationException("引擎未切回原活动武器。");
    }

    private static void WriteIstaruPlayer(CounterStrikeIstaruNative native, IstaruLife life, AbilityRewindPlayer state,
        Vector3 destination)
    {
        var pawn = life.Pawn;
        if (state.Alive)
        {
            var angles = new QAngle(state.Angles.X, state.Angles.Y, state.Angles.Z);
            pawn.Teleport(ToEngineVector(destination), angles, ToEngineVector(state.Velocity));
            // Teleport rotates the body, not the player's networked view.
            native.SetEyeAngles(pawn, angles);
            var eye = pawn.EyeAngles;
            if (!SameIstaruAngles(eye, state.Angles))
            {
                eye.X = angles.X;
                eye.Y = angles.Y;
                eye.Z = angles.Z;
                Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_angEyeAngles");
            }
        }
        // Life transitions own the change to zero HP. A living pawn must remain usable until its equipment is detached.
        if (life.Controller.PawnIsAlive == state.Alive)
            WriteRoleHealth(pawn, state.Pawn!.MaximumHealth, state.Health);
        if (pawn.ArmorValue != state.Armor)
        {
            pawn.ArmorValue = state.Armor;
            Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_ArmorValue");
        }
        if (pawn.ItemServices?.As<CCSPlayer_ItemServices>() is { } gear)
        {
            gear.HasHelmet = state.Helmet;
            gear.HasDefuser = state.DefuseKit;
        }
        var money = life.Controller.InGameMoneyServices!;
        if (money.Account != state.Money)
        {
            money.Account = state.Money;
            Utilities.SetStateChanged(life.Controller, "CCSPlayerController", "m_pInGameMoneyServices");
        }
    }

    private static CCSPlayerPawn? FindIstaruCameraTarget(IstaruLife dead, IReadOnlyDictionary<string, IstaruLife> roster) =>
        roster.Values.FirstOrDefault(life => life.Restore.Desired.Alive && life.Seat.RosterTeam == dead.Seat.RosterTeam)?.Pawn;

    private static void SetIstaruLife(CounterStrikeIstaruNative native, IstaruLife life, AbilityRewindPlayer state,
        CCSPlayerPawn? cameraTarget)
    {
        if (state.Alive)
        {
            WriteIstaruPawn(life.Pawn, state.Pawn!, state.Health);
            life.Controller.DesiredObserverMode = (int)ObserverMode_t.OBS_MODE_NONE;
            life.Controller.DesiredObserverTarget.Raw = uint.MaxValue;
            native.BindPawn(life.Controller, life.Pawn);
        }
        else
        {
            // The normal stable death fields, without a kill, spawn, round end or score event.
            var nativeState = state.Pawn! with
            {
                LifeState = (byte)LifeState_t.LIFE_DEAD, PlayerState = (int)CSPlayerState.STATE_DORMANT,
                Movement = (int)MoveType_t.MOVETYPE_NONE, ActualMovement = (int)MoveType_t.MOVETYPE_NONE,
                Solidity = (int)SolidType_t.SOLID_BBOX, TakesDamage = true, RenderMode = (int)RenderMode_t.kRenderNormal,
            };
            WriteIstaruPawn(life.Pawn, nativeState, 0);
            var mode = cameraTarget is null ? ObserverMode_t.OBS_MODE_FIXED : ObserverMode_t.OBS_MODE_IN_EYE;
            var target = cameraTarget?.EntityHandle.Raw ?? uint.MaxValue;
            WriteIstaruCamera(life, new((int)mode, target, (byte)mode, target));
            native.BindPawn(life.Controller, life.Observer!);
        }
        if (life.Controller.PawnIsAlive != state.Alive)
            throw new InvalidOperationException($"引擎未切换席位 {life.Seat.SeatId} 的存活状态。");
    }

    private static void RestoreIstaruLife(CounterStrikeIstaruNative native, IstaruLife life)
    {
        WriteIstaruPawn(life.Pawn, life.Before.Pawn!, life.Before.Health);
        WriteIstaruCamera(life, life.Camera);
        var correct = life.Before.Alive ? life.Pawn : life.Observer!;
        if (life.Controller.Pawn.Raw != correct.EntityHandle.Raw) native.BindPawn(life.Controller, correct);
    }

    private static void WriteIstaruCamera(IstaruLife life, IstaruObserver snapshot)
    {
        life.Controller.DesiredObserverMode = snapshot.DesiredMode;
        life.Controller.DesiredObserverTarget.Raw = snapshot.DesiredTarget;
        if (life.Observer?.ObserverServices is not { } camera) return;
        camera.ObserverMode = snapshot.Mode;
        camera.ObserverTarget.Raw = snapshot.Target;
    }

    private static void WriteIstaruPawn(CCSPlayerPawn pawn, AbilityRewindPawn state, int health)
    {
        WriteRoleHealth(pawn, state.MaximumHealth, health);
        pawn.LifeState = state.LifeState;
        pawn.PlayerState = (CSPlayerState)state.PlayerState;
        pawn.MoveType = (MoveType_t)state.Movement;
        pawn.ActualMoveType = (MoveType_t)state.ActualMovement;
        pawn.Collision.SolidType = (SolidType_t)state.Solidity;
        pawn.TakesDamage = state.TakesDamage;
        pawn.RenderMode = (RenderMode_t)state.RenderMode;
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_lifeState");
    }

    private static bool IstaruMatchStatisticsIntact(IstaruLife life)
    {
        var stats = life.Controller.ActionTrackingServices?.MatchStats;
        return stats?.Kills == life.Kills && stats?.Deaths == life.Deaths;
    }

    private static bool IstaruPlayerMatches(IstaruLife life, AbilityRewindPlayer desired, Vector3 position)
    {
        if (life.Controller.PawnIsAlive != desired.Alive || life.Controller.InGameMoneyServices?.Account != desired.Money
            || life.Pawn.Health != desired.Health || life.Pawn.ArmorValue != desired.Armor
            || life.Pawn.MaxHealth != desired.Pawn?.MaximumHealth) return false;
        if (!desired.Alive) return true;
        var angles = life.Pawn.EyeAngles;
        return life.Pawn.AbsOrigin is { } actual && Vector3.DistanceSquared(FromEngineVector(actual), position) <= 1
            && Vector3.DistanceSquared(FromEngineVector(life.Pawn.AbsVelocity), desired.Velocity) <= 1
            && SameIstaruAngles(angles, desired.Angles)
            && life.Pawn.ItemServices?.As<CCSPlayer_ItemServices>() is { } gear
            && gear.HasHelmet == desired.Helmet && gear.HasDefuser == desired.DefuseKit;
    }

    private static bool SameIstaruAngles(QAngle actual, Vector3 expected)
    {
        return SameAngle(actual.X, expected.X) && SameAngle(actual.Y, expected.Y) && SameAngle(actual.Z, expected.Z);
        static bool SameAngle(float actual, float expected) => MathF.Abs(MathF.IEEERemainder(actual - expected, 360f)) <= 0.1f;
    }

    private static bool IstaruItemMatches(IstaruItem item, AbilityRewindWeapon desired,
        IReadOnlyDictionary<string, IstaruLife> lives)
    {
        if (item.Entity is not { IsValid: true } weapon || weapon.Clip1 != desired.Clip || weapon.Clip2 != desired.SecondaryClip
            || (desired.Reserves is { } reserves && !weapon.ReserveAmmo.SequenceEqual(reserves.ToArray()))) return false;
        if (desired.OwnerSeatId is { } id)
            return HasIstaruWeapon(lives[id], weapon) && (desired.GrenadeUnits is not { } units
                || CaotaiCupGrenadeSupply.Inventory(lives[id].Pawn).GetValueOrDefault(desired.Item) == units);
        return weapon.OwnerEntity.Value is not { IsValid: true } && (desired.LoosePosition is not { } position
            || (weapon.AbsOrigin is { } actual && Vector3.DistanceSquared(FromEngineVector(actual), position) <= 1));
    }

    private static void VerifyIstaruWorld(CCSGameRules rules, IReadOnlyDictionary<string, IstaruLife> lives,
        IReadOnlyDictionary<uint, IstaruItem> items, AbilityRewindPlan plan, int startTick, CPlantedC4? activeBomb, float? fuse,
        bool expectedBombDropped)
    {
        if (Server.TickCount != startTick || rules.RoundWinStatus != 0 || rules.BombPlanted != (activeBomb is not null)
            || rules.BombDropped != expectedBombDropped || (fuse is not null && activeBomb?.C4Blow != fuse))
            throw new InvalidOperationException("回溯改变了回合结果或 C4 状态。");
        var remaining = rules.RoundStartTime + rules.RoundTime - Server.CurrentTime;
        if (Math.Abs(remaining - plan.RoundSecondsLeft) > 1.05)
            throw new InvalidOperationException("引擎未恢复回合倒计时。");
        foreach (var life in lives.Values)
        {
            var desired = life.Restore.Desired;
            if (!IstaruMatchStatisticsIntact(life) || !IstaruPlayerMatches(life, desired, life.Destination))
                throw new InvalidOperationException($"席位 {life.Seat.SeatId} 的生死、战绩或属性读回不一致。");
        }
        foreach (var entry in items.Values)
        {
            var weapon = entry.Weapon;
            if (entry.Restore is not { } desired)
            {
                if (weapon.OwnerEntity.Value is { IsValid: true }) throw new InvalidOperationException("多余武器未释放。");
                continue;
            }
            if (!IstaruItemMatches(entry, desired, lives))
                throw new InvalidOperationException("武器回溯后的归属或弹匣不正确。");
        }
    }

    private void ApplyIstaruLedger(AbilityMatchState state, IEnumerable<IstaruLife> lives, AbilityRewindPlan plan, DateTimeOffset now)
    {
        ReplaceIstaruSettledLives(state, plan.Round, plan.SettledLives);
        foreach (var life in lives)
            RestoreIstaruRole(life, life.Restore.Desired, now, life.Restore.Protection);
    }

    private void RestoreIstaruLedger(AbilityMatchState state, AbilityRewindFrame frame, IEnumerable<IstaruLife> lives, DateTimeOffset now)
    {
        ReplaceIstaruSettledLives(state, frame.Round, frame.SettledLives ?? []);
        foreach (var life in lives)
            RestoreIstaruRole(life, life.Before, frame.CapturedAt ?? now, TimeSpan.Zero);
    }

    private static void ReplaceIstaruSettledLives(AbilityMatchState state, AbilityRewindRound round, IEnumerable<string> lives)
    {
        var prefix = round.RoundKey + ":";
        state.SettledLives.RemoveWhere(life => life.StartsWith(prefix, StringComparison.Ordinal));
        state.SettledLives.UnionWith(lives.Where(life => life.StartsWith(prefix, StringComparison.Ordinal)));
    }

    private void RestoreIstaruRole(IstaruLife life, AbilityRewindPlayer player, DateTimeOffset now, TimeSpan protection)
    {
        var position = life.Pawn.AbsOrigin is { } origin ? FromEngineVector(origin) : player.Position;
        var multiplier = RestoreIstaruRoleState(_roles, life.Seat, player, position, now, protection);
        UpdatePoisonMovement(life.Controller, life.Seat, multiplier);
    }

    internal static double RestoreIstaruRoleState(AbilityRoleCoordinator roles, AbilitySeatState seat,
        AbilityRewindPlayer player, Vector3 position, DateTimeOffset now, TimeSpan protection)
    {
        var role = player.Role;
        seat.SetCharge(role.Charge);
        seat.RestorePerRoundFlags(role.Used, role.Purchased);
        seat.RestorePurchaseCount(role.PurchaseCount);
        seat.IsAlive = player.Alive;
        seat.LifeSequence = role.LifeSequence;
        seat.CurrentLifeKey = role.LifeKey;
        Copy(role.CrossRound, seat.CrossRoundState);
        Copy(role.Temporary, seat.RoundTemporaryState);
        seat.RecoverableUntil.Clear();
        foreach (var (effect, remaining) in role.RemainingEffects)
            seat.RecoverableUntil[effect] = AbilityRewindRoleClock.Shift(now, remaining);
        if (protection > TimeSpan.Zero)
            seat.RecoverableUntil[AbilityRewindRules.ProtectionKey] = now + protection;

        if (roles.GetPlayer(seat.SeatId) is { } model)
        {
            model.BoundLifeKey = seat.CurrentLifeKey;
            model.IsAlive = player.Alive;
            model.BaseHealth = player.Health;
            model.RoleMaxHealth = player.Pawn!.MaximumHealth;
            model.Position = position;
            model.Money = player.Money;
            model.TemporaryHealth = 0;
            roles.Balance.RestoreTemporaryHealth(model);
        }
        roles.Movement.Remove(seat.SeatId, MedicRoleHandler.MovementSource);
        roles.Movement.Remove(seat.SeatId, TankRoleHandler.MovementSource);
        if (!player.Alive) return 1;
        roles.Medic.RestoreSpeed(roles.Movement, seat, now);
        if (!roles.Tank.IsUltimateActive(seat, now)) roles.Tank.ApplyPassiveMovement(seat, roles.Movement);
        return roles.Witch.GetMovementMultiplier(seat, now);

        static void Copy(IReadOnlyDictionary<string, string> source, Dictionary<string, string> destination)
        {
            destination.Clear();
            foreach (var (key, value) in source) destination.Add(key, value);
        }
    }
}
