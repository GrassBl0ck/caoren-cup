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
    private readonly Dictionary<uint, (int Step, int Level, uint Mask)> _blindMasks = new();
    private float _previousRoundSeconds = float.PositiveInfinity;
    private float _revealUntil;
    private bool _roundBombPlanted;

    public RandomBlindView? GetBlindView(CCSPlayerController viewer)
    {
        if (!IsRunning || !_match.RoundOpen || !Participant(viewer) || !viewer.PawnIsAlive ||
            Rules() is not { WarmupPeriod: false, FreezePeriod: false } ||
            viewer.PlayerPawn.Value?.AbsOrigin is not { } origin) return null;
        var level = _match.Level(Id(viewer), RandomCatalog.BlindMonk);
        if (level == 0) return null;
        var raw = viewer.PlayerPawn.Raw;
        var step = (int)(Server.CurrentTime / 0.9f);
        if (!_blindMasks.TryGetValue(raw, out var state) || state.Step != step || state.Level != level)
        {
            uint mask;
            do { mask = RandomSecondBatchRules.BlindMask(level, System.Random.Shared); } while (mask == state.Mask);
            _blindMasks[raw] = state = (step, level, mask);
        }
        var nearest = Utilities.GetPlayers().Where(other => Enemy(viewer, other) && other.PawnIsAlive)
            .Select(other => Distance(origin, other.PlayerPawn.Value?.AbsOrigin) / 39.3701f)
            .Where(float.IsFinite).Order().Take(level).Select(distance => $"{distance:F1} 米").ToArray();
        return new(state.Mask, nearest.Length == 0 ? "没有存活敌人" : string.Join("  ·  ", nearest));
    }

    private void TickInsight()
    {
        if (!IsRunning || !_match.RoundOpen || _roundBombPlanted ||
            Rules() is not { WarmupPeriod: false, FreezePeriod: false } rules)
        {
            _revealUntil = 0;
            return;
        }
        var now = Server.CurrentTime;
        var remaining = rules.RoundStartTime + rules.RoundTime - now;
        var threshold = RandomSecondBatchRules.VisionThreshold(_previousRoundSeconds, remaining);
        var justStarted = !float.IsFinite(_previousRoundSeconds);
        _previousRoundSeconds = remaining;
        if (threshold == 0 || justStarted && threshold - remaining > 0.1f) return;

        var players = Utilities.GetPlayers().Where(player => Participant(player) && player.PawnIsAlive).ToArray();
        var owners = players.Where(player => _match.Level(Id(player), RandomCatalog.GlobalInsight) > 0).ToArray();
        if (owners.Length == 0) return;
        var enemies = players.Where(target => owners.Any(viewer => Enemy(viewer, target))).ToArray();
        var needed = enemies.Select(target => target.PlayerPawn.Raw).ToHashSet();
        foreach (var raw in _insightMarkers.Keys.Where(key => !needed.Contains(key)).ToArray()) RemoveInsight(raw);
        foreach (var target in enemies)
            if (target.PlayerPawn.Value is { IsValid: true } pawn && !_insightMarkers.ContainsKey(pawn.EntityHandle.Raw))
                CreateInsightMarker(pawn, target.TeamNum);
        _revealUntil = now + 0.3f;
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
            outline.Render = Color.FromArgb(1, 0, 0, 0);
            outline.Glow.GlowRange = 0;
            outline.Glow.GlowRangeMin = 0;
            outline.Glow.GlowColorOverride = side == 2 ? Color.FromArgb(253, 181, 101) : Color.FromArgb(111, 204, 255);
            outline.Glow.GlowTeam = -1;
            outline.Glow.GlowType = 3;
            relay.AcceptInput("FollowEntity", pawn, relay, "!activator");
            outline.AcceptInput("FollowEntity", relay, outline, "!activator");
            _insightMarkers[pawn.EntityHandle.Raw] = new(new(pawn.EntityHandle.Raw), relay, outline);
        }
        catch (Exception error)
        {
            if (outline is { IsValid: true }) outline.Remove();
            if (relay is { IsValid: true }) relay.Remove();
            Logger.LogError(error, "随机乱斗全局洞察轮廓生成失败");
        }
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
        if (_insightMarkers.Count == 0) return;
        var pulsing = IsRunning && _match.RoundOpen && !_roundBombPlanted && Server.CurrentTime < _revealUntil;
        foreach (var (info, viewer) in list)
        {
            var allowed = pulsing && viewer is { IsValid: true, PawnIsAlive: true } && Participant(viewer) &&
                _match.Level(Id(viewer), RandomCatalog.GlobalInsight) > 0;
            foreach (var marker in _insightMarkers.Values)
            {
                var visible = allowed && marker.Target.Value is { IsValid: true, Health: > 0 } target &&
                    Controller(target) is { IsValid: true } enemy && Enemy(viewer, enemy);
                SetInsightTransmit(info, marker.Relay, visible);
                SetInsightTransmit(info, marker.Outline, visible);
            }
        }
    }

    private static void SetInsightTransmit(CCheckTransmitInfo info, CDynamicProp prop, bool visible)
    {
        if (!prop.IsValid) return;
        if (visible) info.TransmitEntities.Add(prop);
        else info.TransmitEntities.Remove(prop);
    }

    private void RemoveInsight(uint raw)
    {
        if (!_insightMarkers.Remove(raw, out var marker)) return;
        if (marker.Outline.IsValid) marker.Outline.Remove();
        if (marker.Relay.IsValid) marker.Relay.Remove();
    }

    private void ResetSecondBatchVision()
    {
        _revealUntil = 0;
        _previousRoundSeconds = float.PositiveInfinity;
        _roundBombPlanted = false;
        _blindMasks.Clear();
        foreach (var raw in _insightMarkers.Keys.ToArray()) RemoveInsight(raw);
    }
}
