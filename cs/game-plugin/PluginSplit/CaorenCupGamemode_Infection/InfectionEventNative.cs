using System.Drawing;
using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;

namespace CaorenCup.Gamemodes.Infection;

internal sealed class InfectionEventNative(Func<uint, uint, InfectionSide> liveSide, InfectionC4Map map, ILogger logger) : IInfectionEventEffects
{
    // The stock C4 model is culled from both dynamic prop classes. Use the same neutral beam
    // entity as territory instead: the marker has no C4/objective I/O or player ownership.
    private const string ChargeMarker = "airdrop";
    private sealed record Marker(InfectionEventPlayer Target, uint Relay, uint Outline);
    private readonly InfectionObjectBeams _chargeMarker = new((id, ex) =>
        logger.LogWarning(ex, "{Tag} 天降 C4 道具 {Marker} 操作失败", CaorenCupChat.Tag, id));

    private readonly HashSet<uint> _props = [];
    private readonly HashSet<uint> _privateProps = []; // Also hides removed props until UTIL_Remove takes effect.
    private readonly Dictionary<uint, Marker> _markers = [];
    private readonly InfectionEventScale _scale = new(BindScale);
    internal InfectionNativeC4 C4 { get; } = new(map, logger);

    internal static bool IsPaused()
    {
        if (NativeAPI.IsServerPaused()) return true;
        var rules = InfectionNative.Rules();
        return rules.FreezePeriod || rules.WarmupPeriod || rules.CTTimeOutActive || rules.TerroristTimeOutActive ||
            rules.TechnicalTimeOut || rules.MatchWaitingForResume;
    }

    private static InfectionEventScaleAccess BindScale()
    {
        var cvar = ConVar.Find("host_timescale");
        if (cvar is not { Type: ConVarType.Float32 })
            throw new InvalidOperationException("没有可用的 host_timescale Float32 绑定。");
        return new(() => cvar.GetPrimitiveValue<float>(), v => cvar.SetValue(v));
    }

    public void Start(InfectionEventCue cue, Func<bool> isCurrent)
    {
        switch (cue.Kind)
        {
            case InfectionEventKind.C4:
            {
                if (cue.Site is not { } label) throw new InvalidOperationException("天降 C4 没有 A/B 点。");
                var site = C4.Prepare(label);
                _chargeMarker.Set(ChargeMarker, InfectionWorldMarker.Box(site.Floor, 14, 14, Color.FromArgb(235, 255, 157, 58)));
                if (!HasWarningMarker()) throw new InvalidOperationException("天降 C4 未启动：没有可用的预告标记。");
                if (isCurrent()) CaorenCupChat.PrintToChatAll($"天降 C4：{label}点，{InfectionEventDirector.C4Seconds} 秒");
                break;
            }
            case InfectionEventKind.Insight:
                ReconcileMarkers();
                if (isCurrent()) CaorenCupChat.PrintToChatAll("洞察全局：双方存活参赛者轮廓已开启，10 秒。");
                break;
            case InfectionEventKind.Timescale:
                _scale.Begin();
                if (isCurrent()) CaorenCupChat.PrintToChatAll("时间加速：1.75 倍，10 秒。");
                break;
        }
    }

    public bool Maintain(InfectionEventCue cue)
    {
        if (cue.Kind == InfectionEventKind.Insight) ReconcileMarkers();
        if (cue.Kind == InfectionEventKind.C4 && !HasWarningMarker())
            throw new InvalidOperationException("天降 C4 预告标记提前消失，已取消。");
        return cue.Kind != InfectionEventKind.Timescale || _scale.Observe();
    }

    private static string? Model(CBaseEntity entity) =>
        entity.CBodyComponent?.SceneNode?.GetSkeletonInstance().ModelState.ModelName;

    private static InfectionSide ReadTeam(CCSPlayerController player) => player.Team switch
    {
        CsTeam.CounterTerrorist => InfectionSide.Guard,
        CsTeam.Terrorist => InfectionSide.Infected,
        _ => InfectionSide.Observer,
    };

    private InfectionEventPlayer? Participant(CCSPlayerController? player)
    {
        if (player is not { IsValid: true, IsBot: false, IsHLTV: false, PawnIsAlive: true } ||
            player.Connected != PlayerConnectedState.Connected ||
            player.PlayerPawn.Value is not { IsValid: true, Health: > 0 } pawn) return null;
        var id = player.EntityHandle.Raw;
        return InfectionEventPlayer.Admit(id, pawn.EntityHandle.Raw, liveSide(id, pawn.EntityHandle.Raw), ReadTeam(player));
    }

    private static T? Entity<T>(uint raw) where T : CEntityInstance =>
        new CHandle<T>(raw).Value is { IsValid: true } entity ? entity : null;

    private bool HasWarningMarker() => _chargeMarker.FirstLive(ChargeMarker) is { TeamNum: 0 } beam &&
        beam.OwnerEntity.Value is not { IsValid: true };

    public bool Blast(Func<bool> isCurrent, Func<double> elapsed)
    {
        if (!C4.HasEntity && !HasWarningMarker())
            throw new InvalidOperationException("天降 C4 预告标记提前消失，已取消。");
        return C4.Blast(isCurrent, elapsed);
    }

    private CDynamicProp NewOutlineProp(string model)
    {
        if (Utilities.CreateEntityByName<CDynamicProp>("prop_dynamic") is not { IsValid: true } prop)
            throw new InvalidOperationException("创建事件模型失败。");
        var raw = prop.EntityHandle.Raw;
        _props.Add(raw);
        _privateProps.Add(raw); // Default-deny before entering native Spawn/FollowEntity.
        using var keys = new CEntityKeyValues();
        keys.SetString("model", model);
        keys.SetInt("solid", 0);
        keys.SetUInt("spawnflags", 256); // Request no collision at spawn.
        prop.DispatchSpawn(keys);
        if (!prop.IsValid || Model(prop) != model || prop.Collision is not { } collision)
            throw new InvalidOperationException("事件轮廓模型未按预期载入。");

        // Player models can recreate VPhysics during DispatchSpawn despite the spawn parameters.
        // Make both owned props non-solid before parent binding or transmit eligibility.
        collision.SolidType = SolidType_t.SOLID_NONE;
        collision.EnablePhysics = 0;
        if (!CollisionDisabled(prop))
            throw new InvalidOperationException("事件轮廓未能关闭碰撞。");
        prop.TakesDamage = false;

        return prop;
    }

    private static bool CollisionDisabled(CDynamicProp prop) => prop.IsValid &&
        prop.Collision is { SolidType: SolidType_t.SOLID_NONE, EnablePhysics: 0 };

    private void ReconcileMarkers()
    {
        var players = Utilities.GetPlayers().Select(Participant).OfType<InfectionEventPlayer>()
            .ToDictionary(p => p.Pawn);
        foreach (var (pawn, marker) in _markers.ToArray())
        {
            if (players.TryGetValue(pawn, out var target) && target == marker.Target &&
                Entity<CDynamicProp>(marker.Relay) is not null && Entity<CDynamicProp>(marker.Outline) is not null) continue;
            _markers.Remove(pawn); // Stop transmitting this pair before removing either native entity.
            RemoveProp(marker.Outline);
            RemoveProp(marker.Relay);
        }
        foreach (var target in players.Values)
        {
            if (_markers.ContainsKey(target.Pawn) || Entity<CCSPlayerPawn>(target.Pawn) is not { } pawn ||
                Model(pawn) is not { Length: > 0 } model) continue;
            var relay = NewOutlineProp(model);
            var outline = NewOutlineProp(model);
            relay.RenderMode = RenderMode_t.kRenderNone;
            outline.Render = Color.FromArgb(1, 0, 0, 0);
            outline.Glow.GlowRange = 0;
            outline.Glow.GlowRangeMin = 0;
            outline.Glow.GlowColorOverride = target.Side == InfectionSide.Infected ?
                Color.FromArgb(253, 181, 101) : Color.FromArgb(111, 204, 255);
            outline.Glow.GlowTeam = -1;
            outline.Glow.GlowType = 3;
            relay.AcceptInput("FollowEntity", pawn, relay, "!activator");
            outline.AcceptInput("FollowEntity", relay, outline, "!activator");
            if (!CollisionDisabled(relay) || !CollisionDisabled(outline))
                throw new InvalidOperationException("事件轮廓绑定后碰撞状态异常。");
            _markers.Add(target.Pawn, new(target, relay.EntityHandle.Raw, outline.EntityHandle.Raw));
        }
    }

    internal void FilterTransmit(CCheckTransmitInfoList list, bool revealing)
    {
        if (_privateProps.Count == 0) return;
        _privateProps.RemoveWhere(raw => Entity<CDynamicProp>(raw) is null);
        if (_privateProps.Count == 0) return;
        var owned = _privateProps.Select(raw => new CHandle<CDynamicProp>(raw).Index).ToArray();
        foreach (var (info, _) in list)
        {
            // In normal clients only TransmitEntities is used; TransmitAlways may be absent.
            var always = !info.TransmitAlways.Equals(default(CFixedBitVecBase));
            foreach (uint index in owned)
            {
                info.TransmitEntities.Remove(index);
                if (always) info.TransmitAlways.Remove(index);
            }
        }
        if (!revealing) return;
        // Recheck current pawns/rosters. A death, spectate or slot change between Tick and
        // CheckTransmit must not leak a stale outline to or of that client.
        var visible = _markers.Values.Where(m => Participant(Entity<CCSPlayerController>(m.Target.Id)) == m.Target).ToArray();
        foreach (var (info, player) in list)
        {
            if (Participant(player) is not { } viewer) continue;
            foreach (var marker in visible)
            {
                if (!InfectionEventPlayer.CanSee(viewer, marker.Target) ||
                    Entity<CDynamicProp>(marker.Relay) is not { } relay ||
                    Entity<CDynamicProp>(marker.Outline) is not { } outline) continue;
                info.TransmitEntities.Add(relay);
                info.TransmitEntities.Add(outline);
            }
        }
    }

    private void RemoveProp(uint raw)
    {
        if (Entity<CDynamicProp>(raw) is { } prop)
        {
            prop.Glow.GlowType = 0;
            prop.RenderMode = RenderMode_t.kRenderNone;
            prop.Remove();
        }
        _props.Remove(raw);
    }

    public void Clean()
    {
        _markers.Clear();
        var errors = new List<Exception>();
        try { C4.Clean(); }
        catch (Exception ex) { errors.Add(ex); }
        try { _chargeMarker.ClearAll(); }
        catch (Exception ex) { errors.Add(ex); }
        try { _scale.Restore(); }
        catch (Exception ex) { errors.Add(ex); }
        foreach (var raw in _props.ToArray())
        {
            try { RemoveProp(raw); }
            catch (Exception ex) { errors.Add(ex); }
        }
        if (errors.Count != 0) throw new AggregateException("回合事件尚未完整清理。", errors);
    }
}
