using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Effects;

public sealed class CaorenCupEffectsPlugin : BasePlugin
{
    public override string ModuleName => "Caotai Cup Effects";
    public override string ModuleVersion => "2.10.0";
    public override string ModuleAuthor => "Graslock + AI";

    private readonly ParticleWorld _world = new();
    private EffectsDispatcher _effects = null!;

    public override void Load(bool hotReload)
    {
        _effects = new EffectsDispatcher(() => Server.CurrentTime,
            slot => ParticipantFor(Utilities.GetPlayerFromSlot(slot)), _world, CaorenCupVisualEffects.NotifyHudChanged);
        RegisterListener<Listeners.OnServerPrecacheResources>(manifest =>
        {
            foreach (var name in EffectAssets.All)
            {
                try
                {
                    manifest.AddResource(EffectAssets.Path(name));
                    _world.Prepared.Add(name);
                }
                catch (Exception error)
                {
                    Console.Error.WriteLine($"[草台杯] 特效预加载 {name} 失败：{error.Message}");
                }
            }
        });
        RegisterListener<Listeners.OnTick>(() =>
        {
            _world.RetryRemovals();
            _effects.Tick();
        });
        RegisterListener<Listeners.CheckTransmit>(list => _world.Filter(list, _effects));
        RegisterListener<Listeners.OnClientDisconnect>(_effects.Disconnect);
        RegisterListener<Listeners.OnMapEnd>(Clear);
        RegisterEventHandler<EventPlayerDeath>((e, _) =>
        {
            if (e.Userid is { IsValid: true } player) _effects.Died(player.Slot);
            return HookResult.Continue;
        }, HookMode.Pre);
        RegisterEventHandler<EventPlayerTeam>((e, _) =>
        {
            if (e.Oldteam != e.Team && e.Userid is { IsValid: true } player) _effects.Disconnect(player.Slot);
            return HookResult.Continue;
        }, HookMode.Pre);
        RegisterEventHandler<EventRoundEnd>((_, _) =>
        {
            _effects.Reset();
            return HookResult.Continue;
        });
        RegisterEventHandler<EventPlayerSpawn>((e, _) =>
        {
            if (e.Userid is { IsValid: true } player) _effects.ViewerChanged(player.Slot);
            return HookResult.Continue;
        });
        CaorenCupVisualEffects.Publish(_effects);
    }

    internal static Participant? ParticipantFor(CCSPlayerController? player)
    {
        if (player is not { IsValid: true, IsHLTV: false, Connected: PlayerConnectedState.Connected,
            TeamNum: 2 or 3 }) return null;
        return new(VisualPlayer.From(player), player.TeamNum, player.PawnIsAlive);
    }

    private void Clear()
    {
        _effects.Reset();
        _world.RetryRemovals();
        _world.Prepared.Clear();
    }

    public override void Unload(bool hotReload)
    {
        CaorenCupVisualEffects.Withdraw(_effects);
        Clear();
    }
}

internal sealed class ParticleWorld : IEffectsWorld
{
    private sealed class Particle(CBaseEntity entity)
    {
        public CBaseEntity Entity { get; } = entity;
        public VisualPoint? Position;
        public bool Retired;
        public bool RemovalRequested;
    }

    internal readonly HashSet<string> Prepared = [];
    private readonly Dictionary<uint, Particle> _owned = [];
    private readonly Dictionary<uint, Permission> _allowed = [];
    private readonly List<(uint Index, Permission Permission)> _transmit = [];
    private int _retired;

    public uint Create(VisualEffect effect, string asset)
    {
        if (!Prepared.Contains(asset)) return 0;
        var entity = Utilities.CreateEntityByName<CParticleSystem>("info_particle_system");
        if (entity is not { IsValid: true }) return 0;
        uint handle = entity.EntityHandle.Raw;
        _owned.Add(handle, new(entity));
        try
        {
            entity.EffectName = EffectAssets.Path(asset);
            if (!Update(handle, effect))
            {
                Remove(handle);
                return 0;
            }
            entity.DispatchSpawn();
            entity.AcceptInput("Start");
            return handle;
        }
        catch
        {
            Remove(handle);
            throw;
        }
    }

    private static bool Exists(uint handle, Particle particle) =>
        particle.Entity.IsValid && particle.Entity.EntityHandle.Raw == handle;

    // Only torso-level effects use the current hull. Foot effects stay independent of yaw and pose.
    internal static float TorsoHeight(float height) =>
        float.IsFinite(height) && height > 0 ? height * .46f : 30f;

    public bool Update(uint handle, VisualEffect effect)
    {
        if (!_owned.TryGetValue(handle, out var particle) || particle.Retired || !Exists(handle, particle))
            return false;
        var point = effect.Position;
        if (effect.Entity != 0)
        {
            var anchor = new CHandle<CBaseEntity>(effect.Entity).Value;
            if (anchor is not { IsValid: true, AbsOrigin: { } position } ||
                anchor.EntityHandle.Raw != effect.Entity ||
                effect.PublicWorld && anchor.DesignerName is "player" or "cs_player_controller") return false;
            var z = position.Z;
            if (effect.State is "shield" or "surge" or "drain" && effect.Player?.Pawn == effect.Entity &&
                anchor.DesignerName == "player")
                z += TorsoHeight(anchor.Collision?.Maxs.Z ?? 0f);
            point = new VisualPoint(position.X, position.Y, z);
        }
        if (point is not { } p) return false;
        if (particle.Position == p) return true;
        particle.Entity.Teleport(new Vector(p.X, p.Y, p.Z), null, null);
        particle.Position = p;
        return true;
    }

    public void Remove(uint handle)
    {
        if (!_owned.TryGetValue(handle, out var particle) || particle.Retired) return;
        particle.Retired = true;
        _retired++;
        TryRemove(handle, particle);
    }

    // UTIL_Remove can be deferred. Keep denying transmission until the exact serial disappears.
    private void TryRemove(uint handle, Particle particle)
    {
        if (!Exists(handle, particle))
        {
            _owned.Remove(handle);
            _retired--;
            return;
        }
        if (particle.RemovalRequested) return;
        try { if (particle.Entity is CParticleSystem system) system.AcceptInput("StopDestroyImmediately"); }
        catch (Exception) { /* Still remove the entity. */ }
        try
        {
            particle.Entity.Remove();
            particle.RemovalRequested = true;
        }
        catch (Exception) { /* Remain hidden; retry on the next tick. */ }
    }

    internal void RetryRemovals()
    {
        if (_retired == 0) return;
        foreach (var (handle, particle) in _owned)
            if (particle.Retired) TryRemove(handle, particle);
    }

    // Only narrow the engine's transmit set. A hit on a wall (including glass),
    // missing smoke query or a stale actor handle is not evidence of visibility.
    private static bool CanSeeActor(CCSPlayerController observer, VisualPlayer subject,
        CCheckTransmitInfo info, bool random)
    {
        try
        {
            if (observer.PlayerPawn.Value is not { IsValid: true, AbsOrigin: { } from } viewer ||
                viewer.BlindUntilTime > Server.CurrentTime ||
                Utilities.GetPlayerFromSlot(subject.Slot) is not { IsValid: true, PawnIsAlive: true } actor ||
                VisualPlayer.From(actor) != subject ||
                actor.PlayerPawn.Value is not { IsValid: true, AbsOrigin: { } at } target ||
                !info.TransmitEntities.Contains(target)) return false;
            var dx = at.X - from.X;
            var dy = at.Y - from.Y;
            var dz = at.Z - from.Z;
            if (dx * dx + dy * dy + dz * dz > 1152f * 1152f) return false;
            if (random && CaorenCupRandomAccess.TryGet()?.AllowsActorCue(observer, actor) != true)
                return false;

            var eye = new Vector(from.X, from.Y, from.Z + viewer.ViewOffset.Z);
            var chest = new Vector(at.X, at.Y, at.Z + target.ViewOffset.Z * .65f);
            var trace = Trace.TraceEndShape(eye, chest, viewer, new TraceOptions { InteractsWith = Masks.Shot });
            return !trace.IsAllSolid && trace.HitEntity()?.EntityHandle.Raw == subject.Pawn &&
                   !CaorenCupSmokeCoverage.Obscures(eye, chest);
        }
        catch (Exception) { return false; }
    }

    internal void Filter(CCheckTransmitInfoList list, EffectsDispatcher dispatcher)
    {
        if (_owned.Count == 0) return;
        dispatcher.CollectPermissions(_allowed);
        // Inspect native handles once per batch, not once per viewer. No permission
        // (including a deferred removal) leaves the default deny-all value.
        _transmit.Clear();
        foreach (var (handle, particle) in _owned)
        {
            if (!Exists(handle, particle)) continue;
            var permission = particle.Retired ? default : _allowed.GetValueOrDefault(handle);
            _transmit.Add((particle.Entity.Index, permission));
        }
        var random = dispatcher.CurrentRound("random") != 0;
        foreach (var (info, observer) in list)
        {
            Participant? viewer;
            try { viewer = CaorenCupEffectsPlugin.ParticipantFor(observer); }
            catch (Exception) { viewer = null; }
            bool always = !info.TransmitAlways.Equals(default(CFixedBitVecBase));
            // A shield and a vortex on the same pawn share one query for this viewer only.
            ulong queried = 0, visible = 0;
            foreach (var (index, permission) in _transmit)
            {
                if (viewer is { } player && permission.Allows(player)) continue;
                if (permission.CheckSight && permission.Owner is { } owner &&
                    viewer is { Alive: true } live && observer != null && info.TransmitEntities.Contains(index))
                {
                    var bit = 1UL << owner.Slot;
                    if ((queried & bit) == 0)
                    {
                        queried |= bit;
                        if (CanSeeActor(observer, owner, info, random)) visible |= bit;
                    }
                    if (permission.Allows(live, (visible & bit) != 0)) continue;
                }
                info.TransmitEntities.Remove(index);
                if (always) info.TransmitAlways.Remove(index);
            }
        }
    }
}
