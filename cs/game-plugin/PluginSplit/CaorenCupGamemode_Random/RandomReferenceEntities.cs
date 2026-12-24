using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class CaorenCupRandomPlugin
{
    private const string ReferenceBlastParticle = "particles/explosions_fx/explosion_hegrenade_brief.vpcf";
    private const string ReferenceWallModel = "models/props/de_dust/hr_dust/dust_crates/dust_crate_style_01_32x32x64.vmdl";
    private sealed record ReferenceConstruct(CHandle<CDynamicProp> Handle, uint Owner, float Until);
    private sealed record ChargeChicken(CHandle<CChicken> Handle, CHandle<CCSPlayerController> Source,
        byte Side, float Until);
    private readonly Dictionary<uint, float> _referenceWallPrepared = [];
    private readonly List<ReferenceConstruct> _referenceWalls = [];
    private readonly List<ChargeChicken> _referenceCharges = [];
    private readonly HashSet<uint> _referenceSummonedChickens = [];
    private readonly HashSet<uint> _referenceCountedChickens = [];
    private readonly Dictionary<int, uint> _referenceChickenIndices = [];
    private readonly List<CHandle<CChicken>> _referenceNeutralChickens = [];
    private float _referenceEntityTick;

    private GameModeResult ActivateReferenceWall(CCSPlayerController owner, int level, double cooldown)
    {
        var raw = owner.PlayerPawn.Raw;
        var now = Server.CurrentTime;
        var usage = _match.Usage(Id(owner), ReferenceBuffs.EarthWall);
        if (now < usage.NextAllowed || usage.Pending != 0) return GameModeResult.Fail("掩体尚未冷却。");
        if (_referenceWallPrepared.GetValueOrDefault(raw) <= now)
        {
            _referenceWallPrepared[raw] = now + 8;
            PreviewWall(owner, now + 8, level);
            return GameModeResult.Ok("掩体已备好，8 秒内再按一次放置。");
        }
        if (!Effect(Id(owner), ReferenceBuffs.EarthWall, int.MaxValue, cooldown, () => PlaceReferenceWall(owner, level)))
        {
            _visuals.End(raw, ReferenceBuffs.EarthWall, VisualChannel.World);
            Status(VisualPlayer.From(owner), ReferenceBuffs.EarthWall, "invalid", _referenceWallPrepared[raw], level);
            return GameModeResult.Fail("此处无法放置完整掩体，未计冷却。");
        }
        _referenceWallPrepared.Remove(raw);
        _visuals.End(raw, ReferenceBuffs.EarthWall);
        Status(VisualPlayer.From(owner), ReferenceBuffs.EarthWall, "placed", _referenceWalls[^1].Until, level);
        return GameModeResult.Ok("掩体已放置。");
    }

    private bool PlaceReferenceWall(CCSPlayerController owner, int level)
    {
        if (owner.PlayerPawn.Value is not { IsValid: true, MoveType: MoveType_t.MOVETYPE_WALK, AbsOrigin: { } origin } pawn)
            return false;
        var degrees = pawn.EyeAngles.Y;
        if (!TryWallFootprint(pawn, origin, degrees, out var proposed)) return false;
        return CreateWall(owner, level, pawn, degrees, proposed);
    }

    // The live preview can show terrain, but must not act as a detector for hidden players.
    internal static TraceOptions WallTrace(bool preview) => preview
        ? new TraceOptions { InteractsWith = Masks.PlayerSolidBrushOnly,
            InteractsExclude = Contents.Player | Contents.Hitbox | Contents.Npc }
        : new TraceOptions { InteractsWith = Masks.PlayerSolid };

    private static bool TryWallFootprint(CCSPlayerPawn pawn, Vector origin, float degrees,
        out List<Vector> proposed, bool preview = false)
    {
        var yaw = degrees * MathF.PI / 180;
        var facingX = MathF.Cos(yaw);
        var facingY = MathF.Sin(yaw);
        var mid = new Vector(origin.X + 112 * facingX, origin.Y + 112 * facingY, origin.Z);
        var collision = WallTrace(preview);
        proposed = new(3);
        for (var i = -1; i <= 1; i++)
        {
            var x = mid.X - i * 32 * facingY;
            var y = mid.Y + i * 32 * facingX;
            var floor = Trace.TraceEndShape(new(x, y, mid.Z + 20), new(x, y, mid.Z - 24), pawn, collision);
            if (floor.IsAllSolid || floor.Fraction >= 1 || floor.Normal.Z < .85f || floor.HitEntity()?.DesignerName == "player")
                return false;
            var z = floor.EndPos.Z;
            var point = new Vector(x, y, z + 1);
            var space = Trace.TraceHullShape(point, new(x, y, z + 2), new(-19, -19, 0), new(19, 19, 66), pawn, collision);
            var route = Trace.TraceEndShape(new(origin.X, origin.Y, origin.Z + 32), new(x, y, z + 32), pawn, collision);
            if (space.IsAllSolid || space.Fraction < .99f || route.IsAllSolid || route.Fraction < .99f) return false;
            proposed.Add(point);
        }

        return true;
    }

    private bool CreateWall(CCSPlayerController owner, int level, CCSPlayerPawn pawn, float degrees, List<Vector> proposed)
    {
        var yaw = degrees * MathF.PI / 180;
        var facingX = MathF.Cos(yaw);
        var facingY = MathF.Sin(yaw);
        var collision = new TraceOptions { InteractsWith = Masks.PlayerSolid };
        var created = new List<CDynamicProp>();
        try
        {
            foreach (var point in proposed)
            {
                var prop = Utilities.CreateEntityByName<CDynamicProp>("prop_dynamic_override");
                if (prop is not { IsValid: true }) return false;
                created.Add(prop);
                using var keys = new CEntityKeyValues();
                keys.SetString("model", ReferenceWallModel);
                keys.SetInt("solid", 6);
                prop.DispatchSpawn(keys);
                prop.Teleport(point, new QAngle(0, degrees, 0), null);
                prop.MaxHealth = prop.Health = RandomReferenceRules.Tier(level, 100, 150, 200);
                prop.TakesDamage = true;
                if (prop.Collision.SolidType == SolidType_t.SOLID_NONE) return false;
                var from = new Vector(point.X - 28 * facingX, point.Y - 28 * facingY, point.Z + 32);
                var to = new Vector(point.X + 28 * facingX, point.Y + 28 * facingY, point.Z + 32);
                var walk = Trace.TraceHullShape(from, to, new(-10, -10, -12), new(10, 10, 12), pawn, collision);
                var bullet = Trace.TraceEndShape(from, to, pawn, new TraceOptions { InteractsWith = Masks.Shot });
                if (walk.HitEntity()?.EntityHandle.Raw != prop.EntityHandle.Raw ||
                    bullet.HitEntity()?.EntityHandle.Raw != prop.EntityHandle.Raw) return false;
            }
            foreach (var prop in created)
                _referenceWalls.Add(new(new(prop.EntityHandle.Raw), owner.PlayerPawn.Raw,
                    Server.CurrentTime + RandomReferenceRules.Tier(level, 5, 7, 9)));
            created.Clear();
            return true;
        }
        catch (Exception error)
        {
            Logger.LogWarning(error, "随机乱斗临时掩体生成失败，未占用冷却");
            return false;
        }
        finally
        {
            foreach (var prop in created)
                if (prop.IsValid) prop.Remove();
        }
    }

    private bool DamageWall(uint raw, float damage)
    {
        if (_referenceWalls.Count == 0 || !float.IsFinite(damage) || damage <= 0) return false;
        foreach (var part in _referenceWalls)
        {
            if (part.Handle.Raw != raw || part.Handle.Value is not { IsValid: true } prop) continue;
            var loss = Math.Max(1, (int)MathF.Ceiling(Math.Min(prop.MaxHealth, damage)));
            prop.Health = Math.Max(0, prop.Health - loss);
            Utilities.SetStateChanged(prop, "CBaseEntity", "m_iHealth");
            if (prop.Health == 0)
            {
                prop.TakesDamage = false;
                prop.AddEntityIOEvent("Kill", delay: 0);
            }
            else
            {
                var shade = 95 + 160 * prop.Health / prop.MaxHealth;
                prop.Render = System.Drawing.Color.FromArgb(255, shade, shade, shade);
                Utilities.SetStateChanged(prop, "CBaseModelEntity", "m_clrRender");
            }
            return true;
        }
        return false;
    }

    private void TrackReferenceChicken(CEntityInstance entity)
    {
        if (entity.DesignerName == "chicken") _referenceChickenIndices[(int)entity.Index] = entity.EntityHandle.Raw;
    }

    private HookResult OnReferenceChickenDeath(EventOtherDeath e, GameEventInfo info)
    {
        if (!IsRunning || !_match.RoundOpen || !string.Equals(e.Othertype, "chicken", StringComparison.OrdinalIgnoreCase))
            return HookResult.Continue;
        if (!_referenceChickenIndices.TryGetValue(e.Otherid, out var raw) ||
            _referenceSummonedChickens.Contains(raw)) return HookResult.Continue;
        // A pet may have been adopted after the round's initial census.
        if (new CHandle<CChicken>(raw).Value is { IsValid: true } chicken && !IsNeutralChicken(chicken))
            return HookResult.Continue;
        if (!_referenceCountedChickens.Add(raw)) return HookResult.Continue;
        var attacker = Utilities.GetPlayerFromUserid(e.Attacker);
        if (Participant(attacker) && attacker!.PawnIsAlive && _match.AddGrowth(Id(attacker), ReferenceBuffs.ChickenGrowth))
        {
            ApplyPawnAttributes(attacker);
            if (Capturing && PlayingHuman(attacker)) _match.RecordChickenLayer(Id(attacker));
        }
        return HookResult.Continue;
    }

    private static Vector? ReferenceChickenLanding(Vector at, CBaseEntity? ignore)
    {
        var down = Trace.TraceEndShape(new(at.X, at.Y, at.Z + 14), new(at.X, at.Y, at.Z - 40), ignore, ChickenCollision);
        if (down.IsAllSolid || down.Fraction is not (> 0 and < 1) || down.Normal.Z < .7f || down.HitEntity()?.DesignerName == "player") return null;
        var floor = down.EndPos;
        var spawn = new Vector(floor.X, floor.Y, floor.Z + 2);
        var room = Trace.TraceHullShape(spawn, new(spawn.X, spawn.Y, spawn.Z + 2), new(-6, -6, 0),
            new(6, 6, 15), ignore, ChickenCollision);
        return !room.IsAllSolid && room.Fraction >= .99f ? spawn : null;
    }

    private CChicken? CreateReferenceChicken(Vector at, bool summoned)
    {
        if (Utilities.CreateEntityByName<CChicken>("chicken") is not { IsValid: true } chicken) return null;
        var raw = chicken.EntityHandle.Raw;
        if (summoned) _referenceSummonedChickens.Add(raw);
        _referenceChickenIndices[(int)chicken.Index] = raw;
        try
        {
            chicken.DispatchSpawn();
            if (summoned)
            {
                chicken.Render = System.Drawing.Color.OrangeRed;
                Utilities.SetStateChanged(chicken, "CBaseModelEntity", "m_clrRender");
            }
            chicken.Teleport(at, null, new Vector(0, 0, 0));
            return chicken;
        }
        catch (Exception error)
        {
            if (chicken.IsValid) chicken.Remove();
            Logger.LogWarning(error, "随机乱斗鸡实体生成失败");
            return null;
        }
    }

    private bool ApplyReferenceChickenCharge(CCSPlayerController owner, int level)
    {
        if (owner.PlayerPawn.Value is not { IsValid: true, AbsOrigin: { } origin } pawn ||
            !Utilities.GetPlayers().Any(other => other.PawnIsAlive && Enemy(owner, other))) return false;
        var result = false;
        var count = RandomReferenceRules.Tier(level, 3, 5, 9);
        for (var i = 0; i < count; i++)
        {
            var angle = i * MathF.Tau / count;
            var at = new Vector(origin.X + 36 * MathF.Cos(angle), origin.Y + 36 * MathF.Sin(angle), origin.Z);
            if (ReferenceChickenLanding(at, pawn) is not { } ground ||
                CreateReferenceChicken(ground, summoned: true) is not { } chicken) continue;
            if (Capturing) _match.Combat(Id(owner), "summons", card: ReferenceBuffs.ChickenCharge);
            _referenceCharges.Add(new(new(chicken.EntityHandle.Raw), new(owner.EntityHandle.Raw),
                owner.TeamNum, Server.CurrentTime + 16));
            result = true;
        }
        return result;
    }

    private void TickReferenceEntities(CCSPlayerController[] players, float now)
    {
        if (now < _referenceEntityTick) return;
        _referenceEntityTick = now + .15f;
        if (_visuals.Round != 0)
        {
            SyncSmokeVisuals(players);
            foreach (var player in players)
            {
                var raw = player.PlayerPawn.Raw;
                if (_referenceWallPrepared.TryGetValue(raw, out var until) && until > now)
                    PreviewWall(player, until, _match.Level(Id(player), ReferenceBuffs.EarthWall));
            }
        }
        for (var i = _referenceWalls.Count - 1; i >= 0; i--)
        {
            var construct = _referenceWalls[i];
            if (now < construct.Until && construct.Handle.Value is { IsValid: true, Health: > 0 } &&
                players.Any(owner => owner.PawnIsAlive && owner.PlayerPawn.Raw == construct.Owner &&
                    _match.Level(Id(owner), ReferenceBuffs.EarthWall) > 0))
                continue;
            if (construct.Handle.Value is { IsValid: true } prop) prop.Remove();
            _referenceWalls.RemoveAt(i);
            if (!_referenceWalls.Any(part => part.Owner == construct.Owner))
                _visuals.End(construct.Owner, ReferenceBuffs.EarthWall);
        }

        for (var i = _referenceCharges.Count - 1; i >= 0; i--)
        {
            var charge = _referenceCharges[i];
            if (charge.Handle.Value is not { IsValid: true, Health: > 0, AbsOrigin: { } at } chicken ||
                charge.Source.Value is not { IsValid: true } owner || now >= charge.Until ||
                owner.TeamNum != charge.Side ||
                _match.Level(Id(owner), ReferenceBuffs.ChickenCharge) == 0)
            {
                if (charge.Handle.Value is { IsValid: true } invalid) invalid.Remove();
                _referenceCharges.RemoveAt(i);
                continue;
            }
            var enemy = players.Where(player => player.PawnIsAlive && Enemy(owner, player))
                .Select(player => player.PlayerPawn.Value).OfType<CCSPlayerPawn>()
                .Where(target => target.IsValid && target.AbsOrigin is not null)
                .MinBy(target => Distance(at, target.AbsOrigin));
            if (enemy?.AbsOrigin is not { } goal) continue;
            if (Distance(at, goal) <= 58)
            {
                var to = new Vector(goal.X, goal.Y, goal.Z + 24);
                var ray = Trace.TraceEndShape(new(at.X, at.Y, at.Z + 12), to, chicken);
                if (!ray.IsAllSolid && (ray.Fraction >= .98f || ray.HitEntity()?.EntityHandle.Raw == enemy.EntityHandle.Raw))
                {
                    _referenceCharges.RemoveAt(i);
                    chicken.Remove();
                    ExplodeReferenceChicken(owner, at, players);
                    continue;
                }
            }
            chicken.Leader.Raw = enemy.EntityHandle.Raw;
            if (chicken.ActiveFollowStartTime <= 0) chicken.ActiveFollowStartTime = now;
            chicken.PathGoal.X = goal.X;
            chicken.PathGoal.Y = goal.Y;
            chicken.PathGoal.Z = goal.Z;
            chicken.DesiredActivity = EChickenActivity.Run;
        }
    }

    private void ExplodeReferenceChicken(CCSPlayerController owner, Vector at, CCSPlayerController[] players)
    {
        if (Capturing) _match.Combat(Id(owner), "blasts", card: ReferenceBuffs.ChickenCharge);
        ShowReferenceBlast(at);
        foreach (var target in players)
        {
            if (!target.PawnIsAlive || !Enemy(owner, target) || target.PlayerPawn.Value is not { AbsOrigin: { } feet } pawn ||
                Distance(at, feet) > 75) continue;
            var trace = Trace.TraceEndShape(new(at.X, at.Y, at.Z + 12), new(feet.X, feet.Y, feet.Z + 24),
                owner.PlayerPawn.Value);
            if (!trace.IsAllSolid && (trace.Fraction >= .98f || trace.HitEntity()?.EntityHandle.Raw == pawn.EntityHandle.Raw))
                DealBuffDamage(owner, pawn, 18, card: ReferenceBuffs.ChickenCharge);
        }
    }

    private void ShowReferenceBlast(Vector at)
    {
        CParticleSystem? particle = null;
        try
        {
            particle = Utilities.CreateEntityByName<CParticleSystem>("info_particle_system");
            if (particle is not { IsValid: true }) return;
            particle.EffectName = ReferenceBlastParticle;
            particle.Teleport(at);
            particle.DispatchSpawn();
            particle.AcceptInput("Start");
            particle.AddEntityIOEvent("Kill", delay: 2);
        }
        catch (Exception error)
        {
            if (particle is { IsValid: true }) particle.Remove();
            Logger.LogDebug(error, "随机乱斗爆炸粒子未生成");
        }
    }

    private void ClearReferenceEntities()
    {
        _referenceWallPrepared.Clear();
        foreach (var item in _referenceWalls)
            if (item.Handle.Value is { IsValid: true } prop) prop.Remove();
        _referenceWalls.Clear();
        foreach (var item in _referenceCharges)
            if (item.Handle.Value is { IsValid: true } chicken) chicken.Remove();
        _referenceCharges.Clear();
        foreach (var handle in _referenceNeutralChickens)
            if (handle.Value is { IsValid: true } chicken) chicken.Remove();
        _referenceNeutralChickens.Clear();
        _referenceSummonedChickens.Clear();
        _referenceChickenIndices.Clear();
        _referenceCountedChickens.Clear();
        _referenceEntityTick = 0;
        _neutralPlan = null;
        _nextChickenCheck = 0;
    }

    internal static string? ReferenceSplitWeapon(string designer) => designer switch
    {
        "hegrenade_projectile" => "weapon_hegrenade",
        "flashbang_projectile" => "weapon_flashbang",
        "smokegrenade_projectile" => "weapon_smokegrenade",
        "decoy_projectile" => "weapon_decoy",
        "molotov_projectile" => "weapon_molotov",
        "incgrenade_projectile" => "weapon_incgrenade",
        _ => null
    };

    private void TrackReferenceProjectile(CEntityInstance entity)
    {
        if (!IsRunning || !_match.RoundOpen || ReferenceSplitWeapon(entity.DesignerName) is not { } weapon) return;
        var handle = new CHandle<CBaseCSGrenadeProjectile>(entity.EntityHandle.Raw);
        var round = _match.RoundId;
        var tick = Server.TickCount;
        Server.NextWorldUpdate(() =>
        {
            if (!IsRunning || !_match.RoundOpen || _match.RoundId != round || _generatedProjectiles.ContainsKey(handle.Raw) ||
                handle.Value is not { IsValid: true } original || Controller(original.Thrower.Value) is not { PawnIsAlive: true } owner)
                return;
            if (weapon == "weapon_molotov" && original.ItemIndex == 48) weapon = "weapon_incgrenade";
            if (!_throws.Contains((owner.PlayerPawn.Raw, weapon, tick)) &&
                !_throws.Contains((owner.PlayerPawn.Raw, weapon, tick - 1)) &&
                !_throws.Contains((owner.PlayerPawn.Raw, weapon, tick + 1))) return;
            var id = Id(owner);
            var level = _match.Level(id, ReferenceBuffs.GrenadeSplit);
            if (level > 0) Effect(id, ReferenceBuffs.GrenadeSplit, 5, 0, () => ApplyReferenceGrenadeSplit(owner, original, weapon, level));
        });
    }

    private bool ApplyReferenceGrenadeSplit(CCSPlayerController owner, CBaseCSGrenadeProjectile original, string weapon, int level)
    {
        if (owner.PlayerPawn.Value is not { IsValid: true } pawn || original.AbsOrigin is not { } position ||
            ReferenceSplitWeapon(original.DesignerName) is null) return false;
        var velocity = original.AbsVelocity;
        var count = RandomReferenceRules.ForkCount(level);
        // All fragments share the single health cost and recovery of the original throw.
        if (weapon == "weapon_hegrenade") BindBloodGrenade(original.As<CHEGrenadeProjectile>());
        var success = false;
        for (var i = 0; i < count; i++)
        {
            var radians = (i % 2 == 0 ? -1 : 1) * ((i / 2 + 1) * 12) * MathF.PI / 180;
            var vector = new Vector(velocity.X * MathF.Cos(radians) - velocity.Y * MathF.Sin(radians),
                velocity.X * MathF.Sin(radians) + velocity.Y * MathF.Cos(radians), velocity.Z);
            if (weapon == "weapon_hegrenade")
            {
                var fork = CreateHe(owner, position, ReferenceBuffs.GrenadeSplit,
                    original.DetonateTime - Server.CurrentTime, 1, 1, vector);
                if (fork is null) continue;
                if (_bloodGrenades.TryGetValue(original.EntityHandle.Raw, out var blood))
                    _bloodGrenades[fork.EntityHandle.Raw] = blood;
                success = true;
            }
            else success |= CreateReferenceFork(owner, pawn, position, vector, weapon, original.DetonateTime);
        }
        return success;
    }

    private bool CreateReferenceFork(CCSPlayerController owner, CCSPlayerPawn pawn, Vector position, Vector velocity,
        string weapon, float detonation, string card = ReferenceBuffs.GrenadeSplit)
    {
        CBaseCSGrenadeProjectile? copy = null;
        var angle = new QAngle(0, 0, 0);
        var spin = new Vector(0, 0, 0);
        try
        {
            if (weapon == "weapon_smokegrenade")
                copy = SmokeFactory.Value.Invoke(position.Handle, angle.Handle, velocity.Handle, spin.Handle, pawn.Handle, 45, owner.TeamNum);
            else if (weapon is "weapon_molotov" or "weapon_incgrenade")
                copy = MolotovFactory.Value.Invoke(position.Handle, angle.Handle, velocity.Handle, spin.Handle,
                    pawn.Handle, weapon == "weapon_molotov" ? 46 : 48);
            else
            {
                copy = weapon == "weapon_flashbang" ? Utilities.CreateEntityByName<CFlashbangProjectile>("flashbang_projectile")
                    : Utilities.CreateEntityByName<CDecoyProjectile>("decoy_projectile");
                if (copy is null) return false;
                MarkProjectile(copy, owner, card);
                copy.ItemIndex = weapon == "weapon_flashbang" ? (ushort)43 : (ushort)47;
                copy.DispatchSpawn();
                copy.Teleport(position, angle, velocity);
                if (detonation > Server.CurrentTime) copy.DetonateTime = detonation;
            }
            if (copy is not { IsValid: true }) return false;
            MarkProjectile(copy, owner, card);
            return true;
        }
        catch (Exception error)
        {
            if (copy is { IsValid: true }) copy.Remove();
            Logger.LogWarning(error, "随机乱斗出手分裂未能生成投掷物");
            return false;
        }
    }
}
