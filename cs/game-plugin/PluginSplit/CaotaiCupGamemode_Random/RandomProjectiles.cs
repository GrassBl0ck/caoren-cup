using System.Runtime.InteropServices;
using CaotaiCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Memory.DynamicFunctions;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;

namespace CaotaiCup.Gamemodes.Random;

public sealed partial class CaotaiCupRandomPlugin
{
    // 引擎工厂的 ABI 与指纹需随服务器更新验证，失败时不消费卡牌额度。
    // ABI 参考 https://github.com/ed0ard/CS2-Bot-NadeSystem 。此处只使用引擎接口信息。
    private static readonly Lazy<MemoryFunctionWithReturn<nint, nint, nint, nint, nint, int, int, CSmokeGrenadeProjectile>> SmokeFactory = new(() => new(
        RuntimeInformation.IsOSPlatform(OSPlatform.Linux)
            ? "55 4C 89 C1 48 89 E5 41 57 41 56 49 89 FE 41 55 45 89 CD 41 54 4D 89 C4"
            : "48 89 5C 24 ? 48 89 6C 24 ? 48 89 74 24 ? 57 41 56 41 57 48 83 EC ? 48 8B B4 24 ? ? ? ? 4D 8B F8"));
    private static readonly Lazy<MemoryFunctionWithReturn<nint, nint, nint, nint, nint, int, CHEGrenadeProjectile>> HeFactory = new(() => new(
        RuntimeInformation.IsOSPlatform(OSPlatform.Linux)
            ? "55 4C 89 C1 48 89 E5 41 57 49 89 FF 41 56 49 89 D6"
            : "48 89 5C 24 ? 48 89 6C 24 ? 48 89 74 24 ? 57 48 83 EC ? 48 8B AC 24 ? ? ? ? 49 8B F8"));

    private sealed record GeneratedProjectile(CHandle<CBaseCSGrenadeProjectile> Handle, int Index, string Owner, string Card,
        int Round);
    private readonly Dictionary<uint, GeneratedProjectile> _generatedProjectiles = new();
    private readonly Dictionary<int, uint> _projectileHandles = new();

    private readonly Dictionary<uint, CHandle<CInferno>> _generatedFires = [];

    private readonly Dictionary<uint, string> _fireProof = [];

    private bool GeneratedFire(CTakeDamageInfo damage)
    {
        if (_generatedFires.ContainsKey(damage.Inflictor.Raw)) return true;
        if (damage.Inflictor.Value is not { IsValid: true, DesignerName: "inferno" } inferno ||
            !_generatedProjectiles.ContainsKey(inferno.OwnerEntity.Raw) &&
            !_generatedProjectiles.ContainsKey(damage.Ability.Raw)) return false;
        // Keep the full serial: a reused inferno entity index is not evidence of a generated fire.
        _generatedFires[inferno.EntityHandle.Raw] = new(inferno.EntityHandle.Raw);
        var source = _generatedProjectiles.GetValueOrDefault(inferno.OwnerEntity.Raw)
            ?? _generatedProjectiles[damage.Ability.Raw];
        _fireProof[inferno.EntityHandle.Raw] = source.Card;
        if (_manualProjectiles.Contains(source.Handle.Raw))
            _manualProjectiles.Add(inferno.EntityHandle.Raw);
        return true;
    }

    private void TrackProjectile(CEntityInstance entity)
    {
        if (entity.DesignerName.EndsWith("_projectile", StringComparison.Ordinal))
            _projectileHandles[(int)entity.Index] = entity.EntityHandle.Raw;
        TrackManualHe(entity);
        TrackManualSmoke(entity);
        TrackPearlProjectile(entity);
        TrackReferenceProjectile(entity);
        TrackReferenceChicken(entity);
    }

    private GeneratedProjectile? GeneratedAt(int index) => _projectileHandles.TryGetValue(index, out var raw)
        ? _generatedProjectiles.GetValueOrDefault(raw) : null;

    private static readonly string[] DeathDropTypes =
        ["weapon_hegrenade", "weapon_flashbang", "weapon_smokegrenade", "weapon_decoy", "weapon_molotov"];

    private bool SpawnGhost(CCSPlayerController player)
    {
        if (player.PlayerPawn.Value is not { AbsOrigin: { } origin } pawn) return false;
        var count = RandomReferenceRules.Tier(_match.Level(Id(player), RandomCatalog.Ghost), 3, 5, 8);
        var center = new Vector(origin.X, origin.Y, origin.Z + 20);
        var any = false;
        for (int i = 0; i < count; i++)
        {
            var weapon = DeathDropTypes[System.Random.Shared.Next(DeathDropTypes.Length)];
            var angle = System.Random.Shared.NextSingle() * MathF.Tau;
            var speed = System.Random.Shared.Next(120, 361);
            var velocity = new Vector(MathF.Cos(angle) * speed, MathF.Sin(angle) * speed, System.Random.Shared.Next(130, 301));
            any |= weapon == "weapon_hegrenade"
                ? CreateHe(player, center, RandomCatalog.Ghost, 1.5f, 1, 1, velocity) is not null
                : CreateReferenceFork(player, pawn, center, velocity, weapon, Server.CurrentTime + 1.5f, RandomCatalog.Ghost);
        }
        return any;
    }

    private CSmokeGrenadeProjectile? CreateSmoke(CCSPlayerController player, Vector position, string card)
    {
        if (player.PlayerPawn.Value is not { IsValid: true } pawn) return null;
        try
        {
            var angles = new QAngle(0, 0, 0);
            var velocity = new Vector(0, 0, 0);
            var smoke = SmokeFactory.Value.Invoke(position.Handle, angles.Handle, velocity.Handle, velocity.Handle,
                pawn.Handle, 45, player.TeamNum);
            if (smoke is not { IsValid: true }) return null;
            MarkProjectile(smoke, player, card);
            return smoke;
        }
        catch (Exception error)
        {
            Logger.LogError(error, "随机乱斗烟雾生成失败，释放本次额度");
            return null;
        }
    }

    private void MarkProjectile(CBaseCSGrenadeProjectile entity, CCSPlayerController player, string card)
    {
        var pawn = player.PlayerPawn.Value!;
        entity.Thrower.Raw = pawn.EntityHandle.Raw;
        entity.OriginalThrower.Raw = pawn.EntityHandle.Raw;
        entity.OwnerEntity.Raw = pawn.EntityHandle.Raw;
        entity.TeamNum = player.TeamNum;
        _projectileHandles[(int)entity.Index] = entity.EntityHandle.Raw;
        if (_battleTesting) _manualProjectiles.Add(entity.EntityHandle.Raw);
        _generatedProjectiles[entity.EntityHandle.Raw] = new(new(entity.EntityHandle.Raw), (int)entity.Index, Id(player), card, _match.Round);
    }

    private CHEGrenadeProjectile? CreateHe(CCSPlayerController player, Vector position, string card,
        float delay, float damageScale, float radiusScale, Vector? initialVelocity = null)
    {
        if (player.PlayerPawn.Value is not { IsValid: true } pawn) return null;
        CHEGrenadeProjectile? he = null;
        try
        {
            var velocity = initialVelocity;
            if (velocity is null)
            {
                var angle = System.Random.Shared.NextDouble() * Math.PI * 2;
                velocity = new Vector((float)Math.Cos(angle) * 140, (float)Math.Sin(angle) * 140, 160);
            }
            var angles = new QAngle(0, 0, 0);
            var spin = new Vector(0, 0, 0);
            he = HeFactory.Value.Invoke(position.Handle, angles.Handle, velocity.Handle, spin.Handle, pawn.Handle, 44);
            if (he is not { IsValid: true }) return null;
            // A resolved factory address alone does not prove that this build armed the projectile.
            if (!float.IsFinite(he.Damage) || !float.IsFinite(he.DmgRadius) || he.Damage <= 0 || he.DmgRadius <= 0)
            {
                he.Remove();
                Logger.LogWarning("随机乱斗子雷未获得有效的引擎伤害或半径：{Card}", card);
                return null;
            }
            he.Damage *= damageScale;
            he.DmgRadius *= radiusScale;
            if (float.IsFinite(delay) && delay > 0) he.DetonateTime = Server.CurrentTime + delay;
            MarkProjectile(he, player, card);
            return he;
        }
        catch (Exception error)
        {
            if (he is { IsValid: true }) he.Remove();
            Logger.LogError(error, "随机乱斗高爆子雷生成失败，释放本次额度");
            return null;
        }
    }

    public GameModeResult Activate(CCSPlayerController player, string key, long revision)
    {
        var result = TryActivate(player, key, revision);
        if (Capturing && result.Success && PlayingHuman(player) && RandomCatalog.Find(key) is { } card &&
            !(card.Key == ReferenceBuffs.EarthWall && _referenceWallPrepared.ContainsKey(player.PlayerPawn.Raw)))
        {
            _match.Combat(Id(player), "casts", card: card.Key);
            if (card.Key == ReferenceBuffs.Overdrive) ActorStats(Id(player)).Boost = Server.CurrentTime;
            if (card.Key == RandomCatalog.BlackHole) ActorStats(Id(player)).HoleKills = 0;
            if (card.Key == ReferenceBuffs.ChickenCharge) ActorStats(Id(player)).ChickenKills = 0;
        }
        if (result.Success && PlayingHuman(player) && RandomCatalog.Find(key) is { } cast)
        {
            if (_battleTesting) _manualCasts.Add((Id(player), cast.Key));
            else _manualCasts.Remove((Id(player), cast.Key));
        }
        RecordHudResult(player, key, result);
        return result;
    }

    private GameModeResult TryActivate(CCSPlayerController player, string key, long revision) => PlayerAction(player, () =>
    {
        var view = _match.View(Id(player), false);
        if (view is null || view.Revision != revision) return GameModeResult.Fail("页面已更新，请重新选择。");
        var card = RandomCatalog.Find(key);
        if (card is null || !card.Active || _match.Level(Id(player), card.Key) == 0)
            return GameModeResult.Fail("尚未拥有这项主动技能。");
        key = card.Key;
        if (!view.ActiveBindings.Any(slot => slot.Card.Key == key))
            return GameModeResult.Fail("你没有该技能的可用槽位或发动权。");
        var id = Id(player);
        var level = _match.Level(id, key);
        if (!player.PawnIsAlive || !_match.RoundOpen || _match.Trading || Rules() is not { WarmupPeriod: false, FreezePeriod: false })
            return GameModeResult.Fail("主动技能需要在正式交战时存活使用。");
        if (ReviveProtected(player)) return GameModeResult.Fail("复活保护期间不能发动技能。");
        if (_blackHoles.ContainsKey(player.PlayerPawn.Raw)) return GameModeResult.Fail("维持黑洞时不能发动其他技能。");
        if (key == RandomCatalog.BlackHole)
            return _match.TryActivateBlackHole(Id(player), () => StartBlackHole(player))
                ? GameModeResult.Ok("末日黑洞已发动，己方本场额度已用完。")
                : GameModeResult.Fail("己方额度已用完，或当前无法发动末日黑洞。");
        var (limit, baseCooldown) = RandomReferenceRules.ActiveUse(key, level);
        var cooldown = RandomReferenceRules.ActiveCooldown(baseCooldown, _match.Level(id, ReferenceBuffs.Cooldown));
        if (key == RandomCatalog.QuickDash)
        {
            if (player.PlayerPawn.Value is not { MoveType: MoveType_t.MOVETYPE_WALK } pawn)
                return GameModeResult.Fail("当前无法突进。");
            var yaw = pawn.EyeAngles.Y * MathF.PI / 180;
            var direction = new Vector(MathF.Cos(yaw), MathF.Sin(yaw), 0);
            var now = Server.CurrentTime;
            if (!_dashBatteries.TryGetValue(id, out var battery)) _dashBatteries[id] = battery = new();
            if (battery.Status(now).ReadyAt > now || !_match.TryReserve(id, key, limit, cooldown, now, out var dash))
                return GameModeResult.Fail("快速突进尚未冷却。");
            var distance = RandomSecondBatchRules.DashDistance(_match.Level(Id(player), key));
            var before = pawn.AbsOrigin == null ? null : SnapshotReferencePosition(pawn.AbsOrigin);
            if (!_match.Complete(dash, () => MoveSafely(pawn, direction, distance, false), now))
                return GameModeResult.Fail("前方没有突进空间。");
            battery.Spend(now);
            if (Capturing && before != null && pawn.AbsOrigin != null)
            {
                var actor = ActorStats(id);
                actor.Dash = now;
                actor.ForcedUntil = now + .5f;
                _match.Combat(id, "travel", (int)Distance(before, pawn.AbsOrigin), key);
            }
            return GameModeResult.Ok($"已突进，剩余 {battery.Status(now).Charges} 次。");
        }
        if (key == ReferenceBuffs.EarthWall)
            return ActivateReferenceWall(player, level, cooldown);
        Func<bool>? reference = key switch
        {
            "lifesteal" => () => ActivateLifesteal(player),
            "arsenal" => () => DeployArsenal(player, level),
            ReferenceBuffs.Insight => () => ApplyReferenceInsight(player, level),
            ReferenceBuffs.Shadow => () => ApplyReferenceCloak(player, level),
            ReferenceBuffs.SilentSteps => () => ApplyReferenceSilence(player, level),
            ReferenceBuffs.Overdrive => () => ApplyReferenceOverdrive(player, level),
            ReferenceBuffs.ChickenCharge => () => ApplyReferenceChickenCharge(player, level),
            _ => null
        };
        if (reference is not null)
            return Effect(id, key, limit, cooldown, reference)
                ? GameModeResult.Ok($"已发动 {card.Name}。") : GameModeResult.Fail("当前无法发动，或冷却、次数未就绪。");
        if (!_match.TryReserve(id, key, limit, cooldown, Server.CurrentTime, out var reservation))
            return GameModeResult.Fail("本回合次数已用完，或技能正在执行。");
        if (key == "smoke_train")
        {
            return _match.Complete(reservation, () => StartSmokeTrain(player), Server.CurrentTime)
                ? GameModeResult.Ok("烟雾列车已启动。") : GameModeResult.Fail("无法生成烟雾，本次额度已释放。");
        }
        if (!ThrowDevice(player, key, reservation))
        {
            _match.Cancel(reservation);
            return GameModeResult.Fail("装置生成失败，本次额度已释放。");
        }
        return GameModeResult.Ok($"已投出 {card.Name}。");
    });

    private bool StartSmokeTrain(CCSPlayerController player)
    {
        if (player.PlayerPawn.Value?.AbsOrigin is not { } at || CreateSmoke(player, at, "smoke_train") is null)
            return false;
        _trains.Add(new Train(player, at, _match.Usage(Id(player), "smoke_train").Generation, Server.CurrentTime));
        return true;
    }

    private bool ThrowDevice(CCSPlayerController player, string key, BuffReservation reservation)
    {
        var pawn = player.PlayerPawn.Value;
        if (pawn?.AbsOrigin is not { } origin) return false;
        var device = Utilities.CreateEntityByName<CDecoyProjectile>("decoy_projectile");
        if (device is null) return false;
        var handle = new CHandle<CDecoyProjectile>(device.EntityHandle.Raw);
        try
        {
            MarkProjectile(device, player, key);
            device.DispatchSpawn();
            device.DetonateTime = float.MaxValue;
            var yaw = pawn.EyeAngles.Y * Math.PI / 180;
            var pitch = pawn.EyeAngles.X * Math.PI / 180;
            device.Teleport(new Vector(origin.X, origin.Y, origin.Z + 48), null,
                new Vector((float)(Math.Cos(yaw) * Math.Cos(pitch) * 500),
                    (float)(Math.Sin(yaw) * Math.Cos(pitch) * 500), (float)(-Math.Sin(pitch) * 500 + 100)));
            WatchDevice(key, handle, reservation, 0);
            return true;
        }
        catch
        {
            if (handle.Value is { IsValid: true } remaining) remaining.Remove();
            _generatedProjectiles.Remove(handle.Raw);
            return false;
        }
    }

    private void WatchDevice(string key, CHandle<CDecoyProjectile> handle,
        BuffReservation reservation, int attempts)
    {
        AddTimer(0.1f, () =>
        {
            var device = handle.Value;
            if (!_match.IsPending(reservation) || device is not { IsValid: true } || attempts >= 100)
            {
                _match.Cancel(reservation);
                if (device is { IsValid: true }) device.Remove();
                return;
            }
            if (device.Bounces == 0)
            { WatchDevice(key, handle, reservation, attempts + 1); return; }
            if (device.AbsOrigin is not { } at)
            {
                _match.Cancel(reservation);
                device.Remove();
                return;
            }
            var center = new Vector(at.X, at.Y, at.Z);
            var round = _match.RoundId;
            var repel = key == "repulsor";
            var ownerTeam = device.TeamNum;
            var source = _generatedProjectiles.GetValueOrDefault(handle.Raw)?.Owner ?? "";
            var generation = _match.Usage(source, key).Generation;
            device.Remove();
            WarnArea(center, repel ? 240 : 220, repel ? 1 : 1.6f,
                repel ? System.Drawing.Color.Red : System.Drawing.Color.Cyan, repel ? 1 : -1);
            AddTimer(1, () =>
            {
                if (!_match.Complete(reservation, () => DetonateDevice(repel, center, ownerTeam, source, handle.Raw), Server.CurrentTime) || repel) return;
                AddTimer(.6f, () =>
                {
                    if (_match.CanRepeatPull(source, round, generation)) DetonateDevice(false, center, ownerTeam, source, handle.Raw);
                }, CounterStrikeSharp.API.Modules.Timers.TimerFlags.STOP_ON_MAPCHANGE);
            }, CounterStrikeSharp.API.Modules.Timers.TimerFlags.STOP_ON_MAPCHANGE);
        }, CounterStrikeSharp.API.Modules.Timers.TimerFlags.STOP_ON_MAPCHANGE);
    }

    private bool DetonateDevice(bool repel, Vector position, byte ownerTeam, string source, uint cast)
    {
        foreach (var player in Utilities.GetPlayers().Where(Participant).Where(player => player.PawnIsAlive))
        {
            var pawn = player.PlayerPawn.Value!;
            if (player.TeamNum == ownerTeam && _blackHoles.ContainsKey(pawn.EntityHandle.Raw)) continue;
            var origin = pawn.AbsOrigin;
            if (origin is null) continue;
            var dx = origin.X - position.X;
            var dy = origin.Y - position.Y;
            var dz = origin.Z - position.Z;
            var distance = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
            var length = RandomOrdnance.DeviceForce(repel, distance);
            if (length == 0) continue;
            var ray = Trace.TraceEndShape(new(position.X, position.Y, position.Z + 8), new(origin.X, origin.Y, origin.Z + 32), pawn);
            if (ray.IsAllSolid || ray.Fraction < .98f) continue;
            var target = new Vector(origin.X + dx / distance * length,
                origin.Y + dy / distance * length, origin.Z);
            var hull = Trace.TraceHullShape(origin, target, new(-16, -16, 0), new(16, 16, 72), pawn);
            if (!hull.IsAllSolid && hull.Fraction > 0)
            {
                var before = BeforePush(source, pawn, cast);
                pawn.Teleport(hull.EndPos, null, null);
                AfterPush(before, pawn, repel ? "repulsor" : "attractor");
            }
        }
        return true;
    }
}
