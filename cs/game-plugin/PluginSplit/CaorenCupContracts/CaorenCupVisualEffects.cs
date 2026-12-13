using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;

namespace CaorenCup.Contracts;

public enum VisualPhase { Start, Refresh, End, Pulse }
public enum VisualAudience { Self, Affected, Attacker, Team, Scene }
public enum VisualChannel { Hud, World }

/// <summary>Raw handles include serial numbers. Pawn=0 only for a private respawn wait.</summary>
public readonly record struct VisualPlayer(int Slot, uint Controller, uint Pawn)
{
    public static VisualPlayer From(CCSPlayerController player) =>
        new(player.Slot, player.EntityHandle.Raw, player.PlayerPawn.Raw);
}

public readonly record struct VisualPoint(float X, float Y, float Z);

/// <summary>
/// Main thread, after settlement. ExpiresAt is absolute Server.CurrentTime in seconds.
/// Player identifies the recipient (Team: team reference; Scene: private fallback).
/// Only non-sensitive, independently visible objects may opt into PublicWorld.
/// </summary>
public sealed record VisualEffect(
    string Mode, long Round, string Key, string State, string Instance,
    VisualPhase Phase, VisualAudience Audience, float ExpiresAt,
    VisualPlayer? Player = null, VisualChannel Channel = VisualChannel.Hud,
    uint Entity = 0, VisualPoint? Position = null, VisualPoint? Direction = null,
    float Value = 0, int Level = 0, bool PublicWorld = false, bool VisibilityConfirmed = false,
    bool Critical = false);

public interface ICaorenCupVisualEffects
{
    long BeginRound(string mode);
    long CurrentRound(string mode);
    void EndRound(string mode, long round);
    bool Emit(VisualEffect effect);
    IReadOnlyList<VisualEffect> Snapshot(VisualPlayer viewer);
}

/// <summary>Optional service. Never gate settlement on a visual result.</summary>
public static class CaorenCupVisualEffects
{
    private static readonly PluginCapability<ICaorenCupVisualEffects?> Capability = new("caorencup:visual-effects:v1");
    private static ICaorenCupVisualEffects? _current;
    private static bool _registered;

    public static void Publish(ICaorenCupVisualEffects service)
    {
        if (!_registered)
        {
            Capabilities.RegisterPluginCapability(Capability, () => _current);
            _registered = true;
        }
        _current = service;
    }

    public static void Withdraw(ICaorenCupVisualEffects service)
    {
        if (ReferenceEquals(_current, service)) _current = null;
    }

    public static ICaorenCupVisualEffects? TryGet() => _current;

    public static long BeginRound(string mode)
    {
        try { return _current?.BeginRound(mode) ?? 0; }
        catch (Exception) { return 0; }
    }

    public static long CurrentRound(string mode)
    {
        try { return _current?.CurrentRound(mode) ?? 0; }
        catch (Exception) { return 0; }
    }

    public static void EndRound(string mode, long round)
    {
        try { _current?.EndRound(mode, round); }
        catch (Exception) { }
    }

    public static bool Emit(VisualEffect effect)
    {
        try { return _current?.Emit(effect) ?? false; }
        catch (Exception) { return false; }
    }

    public static IReadOnlyList<VisualEffect> Snapshot(VisualPlayer viewer)
    {
        try { return _current?.Snapshot(viewer) ?? []; }
        catch (Exception) { return []; }
    }

    /// <summary>Slot invalidation only. Read a fresh identity-checked snapshot, including after End.</summary>
    public static event Action<int>? HudChanged;

    public static void NotifyHudChanged(int slot)
    {
        if (HudChanged is not { } handlers) return;
        foreach (Action<int> notify in Delegate.EnumerateInvocationList(handlers))
        {
            try { notify(slot); }
            catch (Exception) { /* Isolate HUD failures from other listeners and settlement. */ }
        }
    }
}
