using System.Globalization;
using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using Microsoft.Extensions.Logging;

namespace CS2_SimpleAdmin_FunCommands;

public partial class CS2_SimpleAdmin_FunCommands
{
    private readonly Dictionary<int, Action> _adminThaws = [];

    private void God(CCSPlayerController? caller, CCSPlayerController player)
    {
        if (!caller.CanTarget(player)) return;

        var callerName = caller?.PlayerName ?? "Console";

        // Toggle god mode for the player (like in main plugin)
        if (!GodPlayers.Add(player.Slot))
        {
            GodPlayers.Remove(player.Slot);
        }

        // Show admin activity using module's own localizer with per-player language support
        var activityArgs = new object[] { "CALLER", player.PlayerName };
        if (caller == null || !_sharedApi!.IsAdminSilent(caller))
        {
            if (Localizer != null)
            {
                _sharedApi!.ShowAdminActivityLocalized(Localizer, "fun_admin_god_message", callerName, false,
                    activityArgs);
            }
            else
            {
                _sharedApi!.ShowAdminActivity("fun_admin_god_message", callerName, false, activityArgs);
            }
        }

        // Log command using API
        _sharedApi!.LogCommand(caller,
            $"css_god {(string.IsNullOrEmpty(player.PlayerName) ? player.SteamID.ToString() : player.PlayerName)}");
    }

    private void NoClip(CCSPlayerController? caller, CCSPlayerController player)
    {
        if (!player.IsValid) return;
        if (!caller.CanTarget(player)) return;

        var callerName = caller?.PlayerName ?? "Console";

        AdminPlayerFreeze.Cancel(player.Slot);
        MiniGameMovementAccess.CloseForMovementChange(player.Slot);
        _adminThaws.Remove(player.Slot);
        player.Pawn.Value?.ToggleNoclip();

        // Show admin activity using module's own localizer with per-player language support
        var activityArgs = new object[] { "CALLER", player.PlayerName };
        if (caller == null || !_sharedApi!.IsAdminSilent(caller))
        {
            if (Localizer != null)
            {
                _sharedApi!.ShowAdminActivityLocalized(Localizer, "fun_admin_noclip_message", callerName, false,
                    activityArgs);
            }
            else
            {
                _sharedApi!.ShowAdminActivity("fun_admin_noclip_message", callerName, false, activityArgs);
            }
        }

        // Log command using API
        _sharedApi!.LogCommand(caller,
            $"css_noclip {(string.IsNullOrEmpty(player.PlayerName) ? player.SteamID.ToString() : player.PlayerName)}");
    }

    private void Freeze(CCSPlayerController? caller, CCSPlayerController player, int time)
    {
        if (!player.IsValid) return;
        if (!caller.CanTarget(player)) return;

        var callerName = caller?.PlayerName ?? "Console";

        if (AdminPlayerFreeze.Acquire(player) is not { } thaw) return;
        var slot = player.Slot;
        _adminThaws[slot] = thaw;

        // Show admin activity using module's own localizer with per-player language support
        var activityArgs = new object[] { "CALLER", player.PlayerName };
        if (caller == null || !_sharedApi!.IsAdminSilent(caller))
        {
            if (Localizer != null)
            {
                _sharedApi!.ShowAdminActivityLocalized(Localizer, "fun_admin_freeze_message", callerName, false,
                    activityArgs);
            }
            else
            {
                _sharedApi!.ShowAdminActivity("fun_admin_freeze_message", callerName, false, activityArgs);
            }
        }

        // Auto-unfreeze after duration
        if (time > 0)
        {
            AddTimer(time, () =>
            {
                if (!_adminThaws.TryGetValue(slot, out var active) || !ReferenceEquals(active, thaw)) return;
                _adminThaws.Remove(slot);
                thaw();
            }, CounterStrikeSharp.API.Modules.Timers.TimerFlags.STOP_ON_MAPCHANGE);
        }

        // Log command using API
        _sharedApi!.LogCommand(caller,
            $"css_freeze {(string.IsNullOrEmpty(player.PlayerName) ? player.SteamID.ToString() : player.PlayerName)} {time}");
    }

    private void Unfreeze(CCSPlayerController? caller, CCSPlayerController player)
    {
        if (!player.IsValid) return;
        if (!caller.CanTarget(player)) return;

        var callerName = caller?.PlayerName ?? "Console";

        AdminPlayerFreeze.Cancel(player.Slot);
        MiniGameMovementAccess.CloseForMovementChange(player.Slot);
        _adminThaws.Remove(player.Slot);
        player.Pawn.Value?.Unfreeze();

        // Show admin activity using module's own localizer with per-player language support
        var activityArgs = new object[] { "CALLER", player.PlayerName };
        if (caller == null || !_sharedApi!.IsAdminSilent(caller))
        {
            if (Localizer != null)
            {
                _sharedApi!.ShowAdminActivityLocalized(Localizer, "fun_admin_unfreeze_message", callerName, false,
                    activityArgs);
            }
            else
            {
                _sharedApi!.ShowAdminActivity("fun_admin_unfreeze_message", callerName, false, activityArgs);
            }
        }

        // Log command using API
        _sharedApi!.LogCommand(caller,
            $"css_unfreeze {(string.IsNullOrEmpty(player.PlayerName) ? player.SteamID.ToString() : player.PlayerName)}");
    }

    /// <summary>
    /// Respawns a player and teleports them to their last death position if available.
    /// This demonstrates using the GetPlayerInfo API to access player data.
    /// </summary>
    private void Respawn(CCSPlayerController? caller, CCSPlayerController player)
    {
        if (!player.IsValid) return;
        if (!caller.CanTarget(player)) return;

        var callerName = caller?.PlayerName ?? "Console";

        // Respawn the player
        player.Respawn();

        // Get death position from API and teleport player to it
        // BEST PRACTICE: Use API to access player data like death position
        if (_sharedApi != null && player.UserId.HasValue)
        {
            try
            {
                var playerInfo = _sharedApi.GetPlayerInfo(player);

                // Teleport to death position if available
                if (playerInfo?.DiePosition != null && player.PlayerPawn?.Value != null)
                {
                    player.PlayerPawn.Value.Teleport(
                        playerInfo.DiePosition.Position,
                        playerInfo.DiePosition.Angle);
                }
            }
            catch (Exception ex)
            {
                Logger.LogWarning($"Failed to get player info for respawn: {ex.Message}");
            }
        }

        // Show admin activity using module's own localizer with per-player language support
        var activityArgs = new object[] { "CALLER", player.PlayerName };
        if (caller == null || !_sharedApi!.IsAdminSilent(caller))
        {
            if (Localizer != null)
            {
                _sharedApi!.ShowAdminActivityLocalized(Localizer, "fun_admin_respawn_message", callerName, false,
                    activityArgs);
            }
            else
            {
                _sharedApi!.ShowAdminActivity("fun_admin_respawn_message", callerName, false, activityArgs);
            }
        }

        // Log command using API
        _sharedApi!.LogCommand(caller,
            $"css_respawn {(string.IsNullOrEmpty(player.PlayerName) ? player.SteamID.ToString() : player.PlayerName)}");
    }

    /// <summary>
    /// Resizes a player's model to the specified scale.
    /// </summary>
    private void Resize(CCSPlayerController? caller, CCSPlayerController player, float size)
    {
        if (!player.IsValid) return;
        if (!caller.CanTarget(player)) return;

        var callerName = caller?.PlayerName ?? "Console";

        if (player.PlayerPawn.Value is not { IsValid: true } pawn ||
            !CaorenCupBodyScale.TryApplyManual(pawn, size))
        {
            CaorenCupChat.Reply(caller, "未修改体型：玩家当前无法调整，或本局玩法正在管理体型。");
            return;
        }

        // Show admin activity using module's own localizer with per-player language support
        var activityArgs = new object[] { "CALLER", player.PlayerName, size.ToString(CultureInfo.InvariantCulture) };
        if (caller == null || !_sharedApi!.IsAdminSilent(caller))
        {
            if (Localizer != null)
            {
                _sharedApi!.ShowAdminActivityLocalized(Localizer, "fun_admin_resize_message", callerName, false,
                    activityArgs);
            }
            else
            {
                _sharedApi!.ShowAdminActivity("fun_admin_resize_message", callerName, false, activityArgs);
            }
        }

        // Log command using API
        _sharedApi!.LogCommand(caller,
            $"css_resize {(string.IsNullOrEmpty(player.PlayerName) ? player.SteamID.ToString() : player.PlayerName)} {size}");
    }
}