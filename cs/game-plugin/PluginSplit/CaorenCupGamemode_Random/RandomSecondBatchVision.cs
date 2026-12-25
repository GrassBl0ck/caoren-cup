using System.Drawing;
using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class CaorenCupRandomPlugin
{
    private sealed record InsightMarker(CHandle<CCSPlayerPawn> Target, CDynamicProp Relay, CDynamicProp Outline);
    private readonly Dictionary<uint, InsightMarker> _insightMarkers = new();
    private sealed record Echo(CDynamicProp Prop, byte Team, uint Viewer, float Until);
    internal sealed record Scan(byte Team, int Remaining, float Next, float Lifetime)
    {
        public string Owner { get; init; } = "";
        internal static Scan Begin(byte team, int level, float now) => new(team, level + 1, now + 1, .5f * (level + 1));
        internal Scan? Advance() => Remaining == 1 ? null : this with { Remaining = Remaining - 1, Next = Next + 2 };
    }
    private readonly List<Echo> _echoes = [];
    private readonly List<Scan> _scans = [];
    private readonly Dictionary<(uint Viewer, uint Actor), float> _hearing = [];
    private float _nextRevealUpdate;
    private readonly List<CHandle<CCSPlayerController>> _listeners = [];

    private void RefreshListeners()
    {
        _listeners.Clear();
        foreach (var player in Utilities.GetPlayers())
            if (Participant(player) && _match.Level(Id(player), RandomCatalog.BlindMonk) > 0)
                _listeners.Add(new(player.EntityHandle.Raw));
    }

    public RandomBlindView? GetBlindView(CCSPlayerController viewer) =>
        IsRunning && _match.RoundOpen && Participant(viewer) && viewer.PawnIsAlive &&
        Rules() is { WarmupPeriod: false, FreezePeriod: false } &&
        _match.Level(Id(viewer), RandomCatalog.BlindMonk) > 0
            ? new(RandomSecondBatchRules.HearingMask, "") : null;

    private void HearEnemy(CCSPlayerController actor)
    {
        if (_listeners.Count == 0 || !IsRunning || !_match.RoundOpen || !actor.PawnIsAlive || !Participant(actor) ||
            Rules() is not { FreezePeriod: false, WarmupPeriod: false } ||
            actor.PlayerPawn.Value?.AbsOrigin is not { } at || ReferenceCloaked(actor)) return;
        var now = Server.CurrentTime;
        foreach (var handle in _listeners)
        {
            if (handle.Value is not { IsValid: true, PawnIsAlive: true } viewer || !Enemy(viewer, actor) || _match.Level(Id(viewer), RandomCatalog.BlindMonk) == 0 ||
                Distance(at, viewer.PlayerPawn.Value?.AbsOrigin) > 800) continue;
            var key = (viewer.PlayerPawn.Raw, actor.PlayerPawn.Raw);
            if (_hearing.GetValueOrDefault(key) > now) continue;
            if (CreateEcho(actor, viewer.TeamNum, viewer.PlayerPawn.Raw, .6f))
            {
                _hearing[key] = now + 1.5f;
                RecordCardFact(Id(viewer), RandomCatalog.BlindMonk, "soundEchoes");
            }
        }
    }

    private void ShowDuelEcho(CCSPlayerController viewer, CCSPlayerController target) =>
        CreateEcho(target, viewer.TeamNum, viewer.PlayerPawn.Raw, 1);

    // Never parent an echo to a pawn: a snapshot cannot reveal subsequent movement.
    private bool CreateEcho(CCSPlayerController target, byte team, uint viewer, float lifetime)
    {
        if (ReferenceCloaked(target) || target.PlayerPawn.Value is not { IsValid: true, AbsOrigin: { } at } pawn ||
            pawn.CBodyComponent?.SceneNode?.GetSkeletonInstance().ModelState.ModelName is not { Length: > 0 } model)
            return false;
        CDynamicProp? prop = null;
        try
        {
            prop = NewInsightProp(model);
            if (prop == null) return false;
            prop.Teleport(at, new QAngle(0, pawn.EyeAngles.Y, 0), null);
            ApplyGlow(prop, target.TeamNum);
            _echoes.Add(new(prop, team, viewer, Server.CurrentTime + lifetime));
            return true;
        }
        catch (Exception error)
        {
            if (prop is { IsValid: true }) prop.Remove();
            Logger.LogWarning(error, "随机乱斗位置残影生成失败");
            return false;
        }
    }

    private void TickInsight()
    {
        if (!IsRunning || !_match.RoundOpen) return;
        float now = Server.CurrentTime;
        for (int i = _echoes.Count - 1; i >= 0; i--)
        {
            var echo = _echoes[i];
            if (now < echo.Until && echo.Prop.IsValid) continue;
            if (echo.Prop.IsValid) echo.Prop.Remove();
            _echoes.RemoveAt(i);
        }
        for (int i = _scans.Count - 1; i >= 0; i--)
        {
            var scan = _scans[i];
            if (now < scan.Next) continue;
            if (scan.Advance() is { } next) _scans[i] = next;
            else _scans.RemoveAt(i);
            foreach (var target in Utilities.GetPlayers())
                if (target.PawnIsAlive && Participant(target) && target.TeamNum != scan.Team &&
                    CreateEcho(target, scan.Team, 0, scan.Lifetime) && Capturing && scan.Owner.Length > 0 && PlayingHuman(target))
                {
                    _match.Combat(scan.Owner, "scanned");
                    _match.Combat(scan.Owner, "scans", card: ReferenceBuffs.Insight);
                    var actor = ActorStats(scan.Owner);
                    actor.Scanned.Add(Id(target));
                    _match.MaxCombat(scan.Owner, "scannedDistinct", actor.Scanned.Count);
                }
        }

        if (now < _nextRevealUpdate) return;
        _nextRevealUpdate = now + .1f;
        foreach (var (raw, window) in _referenceOverdrive)
            if (now >= window.PenaltyUntil) _referenceOverdrive.Remove(raw);
        foreach (var (raw, cloak) in _referenceCloak)
            if (now >= cloak.Until) _referenceCloak.Remove(raw);
        foreach (var expired in _wagers.Expire(now)) _match.ExpireWager(expired);
        if (!_wagers.Any && _referenceOverdrive.Count == 0 && _insightMarkers.Count == 0) return;
        if (_wagers.Any || _referenceOverdrive.Count != 0)
            EnsureInsightMarkers(Utilities.GetPlayers().Where(p => Participant(p) && p.PawnIsAlive &&
                (_wagers.Open(Id(p), now) || ReferenceOverdrivePhase(p) < 0)));
        foreach (var pair in _insightMarkers.ToArray())
            if (pair.Value.Target.Value is not { IsValid: true, Health: > 0 } pawn ||
                Controller(pawn) is not { IsValid: true } actor ||
                !_wagers.Open(Id(actor), now) && ReferenceOverdrivePhase(actor) >= 0)
                RemoveInsight(pair.Key);
    }

    private bool ApplyReferenceInsight(CCSPlayerController viewer, int level)
    {
        var enemies = Utilities.GetPlayers().Where(p => Participant(p) && Enemy(viewer, p)).ToArray();
        if (!enemies.Any(p => p.PawnIsAlive)) return false;
        CaorenCupChat.PrintToGroup(enemies, "敌方将在 1 秒后发动全队雷达扫描。");
        _scans.Add(Scan.Begin(viewer.TeamNum, level, Server.CurrentTime) with { Owner = Capturing ? Id(viewer) : "" });
        return true;
    }

    private bool ForceRevealed(CCSPlayerController viewer, CCSPlayerController actor)
    {
        if (viewer.Slot == actor.Slot || !viewer.PawnIsAlive || viewer.PlayerPawn.Value?.AbsOrigin is not { } at)
            return false;
        return RandomSecondBatchRules.Exposed(_wagers.Open(Id(actor), Server.CurrentTime),
            ReferenceOverdrivePhase(actor) < 0, Enemy(viewer, actor), Distance(at, actor.PlayerPawn.Value?.AbsOrigin));
    }

    private void EnsureInsightMarkers(IEnumerable<CCSPlayerController> players)
    {
        foreach (var target in players)
        {
            if (target.PlayerPawn.Value is not { IsValid: true } pawn) continue;
            var raw = pawn.EntityHandle.Raw;
            if (!_insightMarkers.ContainsKey(raw)) CreateInsightMarker(pawn, target.TeamNum);
        }
    }

    private void CreateInsightMarker(CCSPlayerPawn pawn, byte side)
    {
        var name = pawn.CBodyComponent?.SceneNode?.GetSkeletonInstance().ModelState.ModelName;
        if (string.IsNullOrEmpty(name)) return;
        CDynamicProp? relay = null, outline = null;
        try
        {
            relay = NewInsightProp(name);
            outline = NewInsightProp(name);
            if (relay is null || outline is null)
            {
                relay?.Remove();
                outline?.Remove();
                return;
            }
            relay.RenderMode = RenderMode_t.kRenderNone;
            ApplyGlow(outline, side);
            if (Controller(pawn) is { } owner && _wagers.Open(Id(owner), Server.CurrentTime))
            {
                outline.Glow.GlowColorOverride = Color.Gold;
                // The translucent gold layer has no glow and obeys ordinary occlusion.
                relay.RenderMode = RenderMode_t.kRenderTransAlpha;
                relay.Render = Color.FromArgb(95, Color.Gold);
            }
            relay.AcceptInput("FollowEntity", pawn, relay, "!activator");
            outline.AcceptInput("FollowEntity", relay, outline, "!activator");
            _insightMarkers[pawn.EntityHandle.Raw] = new(new(pawn.EntityHandle.Raw), relay, outline);
        }
        catch (Exception error)
        {
            if (outline is { IsValid: true }) outline.Remove();
            if (relay is { IsValid: true }) relay.Remove();
            Logger.LogError(error, "随机乱斗暴露轮廓生成失败");
        }
    }

    private static void ApplyGlow(CDynamicProp outline, byte side)
    {
        outline.Render = Color.FromArgb(1, 0, 0, 0);
        outline.Glow.GlowRange = 0;
        outline.Glow.GlowRangeMin = 0;
        outline.Glow.GlowColorOverride = side == 2 ? Color.FromArgb(253, 181, 101) : Color.FromArgb(111, 204, 255);
        outline.Glow.GlowTeam = -1;
        outline.Glow.GlowType = 3;
    }

    private static CDynamicProp? NewInsightProp(string model)
    {
        var prop = Utilities.CreateEntityByName<CDynamicProp>("prop_dynamic");
        if (prop is null) return null;
        try
        {
            using var keys = new CEntityKeyValues();
            keys.SetString("model", model);
            keys.SetInt("solid", 0);
            keys.SetUInt("spawnflags", 256);
            prop.DispatchSpawn(keys);
            return prop;
        }
        catch
        {
            if (prop.IsValid) prop.Remove();
            throw;
        }
    }

    private void FilterInsightTransmit(CCheckTransmitInfoList list)
    {
        FilterReferenceCloak(list);
        if (_insightMarkers.Count == 0 && _echoes.Count == 0) return;
        foreach (var (info, viewer) in list)
        {
            var allowed = IsRunning && _match.RoundOpen && viewer is { IsValid: true, PawnIsAlive: true } &&
                Participant(viewer);
            foreach (var echo in _echoes)
            {
                var visible = allowed && viewer!.TeamNum == echo.Team && Server.CurrentTime < echo.Until &&
                    (echo.Viewer == 0 || viewer.PlayerPawn.Raw == echo.Viewer);
                SetInsightTransmit(info, echo.Prop, visible);
            }
            foreach (var marker in _insightMarkers.Values)
            {
                bool outline = false, highlight = false;
                if (allowed && marker.Target.Value is { IsValid: true, Health: > 0 } target &&
                    Controller(target) is { IsValid: true } actor && actor.Slot != viewer!.Slot)
                {
                    outline = ForceRevealed(viewer, actor);
                    highlight = !ReferenceCloaked(actor) && info.TransmitEntities.Contains(target) &&
                        _wagers.Open(Id(actor), Server.CurrentTime);
                }
                SetInsightTransmit(info, marker.Relay, outline || highlight);
                SetInsightTransmit(info, marker.Outline, outline);
            }
        }
    }

    private static void SetInsightTransmit(CCheckTransmitInfo info, CDynamicProp prop, bool visible)
    {
        if (!prop.IsValid) return;
        if (visible) info.TransmitEntities.Add(prop);
        else
        {
            info.TransmitEntities.Remove(prop);
            if (!info.TransmitAlways.Equals(default(CFixedBitVecBase))) info.TransmitAlways.Remove(prop);
        }
    }

    private void RemoveInsight(uint raw)
    {
        if (!_insightMarkers.Remove(raw, out var marker)) return;
        if (marker.Outline.IsValid) marker.Outline.Remove();
        if (marker.Relay.IsValid) marker.Relay.Remove();
    }

    private void ResetSecondBatchVision()
    {
        _nextRevealUpdate = 0;
        _scans.Clear();
        _hearing.Clear();
        _listeners.Clear();
        foreach (var echo in _echoes)
            if (echo.Prop.IsValid) echo.Prop.Remove();
        _echoes.Clear();
        foreach (var raw in _insightMarkers.Keys.ToArray()) RemoveInsight(raw);
    }
}
