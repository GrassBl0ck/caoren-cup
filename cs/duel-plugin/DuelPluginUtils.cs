using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenDuel;

/// <summary>
/// 从桥接插件复制的小工具（单挑插件内独立副本，不跨插件共享）。
/// </summary>
internal static class DuelPluginUtils
{
    internal static bool ShouldProcessPluginContinuation(bool isUnloading) => !isUnloading;

    internal static bool IsEnemySideKill(string? attackerTeam, string? victimTeam) =>
        (attackerTeam == "CT" || attackerTeam == "T") &&
        (victimTeam == "CT" || victimTeam == "T") &&
        attackerTeam != victimTeam;

    internal static bool IsSamePlayableSide(string? attackerTeam, string? victimTeam) =>
        (attackerTeam == "CT" || attackerTeam == "T") &&
        attackerTeam == victimTeam;

    internal static string SafePlayerName(CCSPlayerController? player)
    {
        if (player == null) return string.Empty;
        try
        {
            return player.PlayerName ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    internal static bool IsRealPlayer(CCSPlayerController? player)
    {
        try
        {
            return player is { IsValid: true, IsBot: false, IsHLTV: false };
        }
        catch
        {
            return false;
        }
    }

    internal static string? TeamName(int teamNum)
    {
        return (CsTeam)teamNum switch
        {
            CsTeam.CounterTerrorist => "CT",
            CsTeam.Terrorist => "T",
            _ => null
        };
    }

    internal static string TeamLabel(CsTeam team)
    {
        return team == CsTeam.CounterTerrorist ? "CT" : team == CsTeam.Terrorist ? "T" : team.ToString();
    }

    internal static string SafeMapName()
    {
        try { return Server.MapName ?? string.Empty; }
        catch { return string.Empty; }
    }

    internal static CCSPlayerController? ReadControllerProperty(object source, params string[] names)
    {
        foreach (var name in names)
        {
            try
            {
                var value = source.GetType().GetProperty(name)?.GetValue(source);
                if (value is CCSPlayerController controller) return controller;
            }
            catch { }
        }
        return null;
    }

    internal static float ReadFloatProperty(object source, params string[] names)
    {
        foreach (var name in names)
        {
            try
            {
                var value = source.GetType().GetProperty(name)?.GetValue(source);
                if (value == null) continue;
                return Convert.ToSingle(value);
            }
            catch { }
        }
        return 0f;
    }

    internal static string ReadStringProperty(object source, params string[] names)
    {
        foreach (var name in names)
        {
            try
            {
                var value = source.GetType().GetProperty(name)?.GetValue(source);
                if (value != null) return value.ToString() ?? string.Empty;
            }
            catch { }
        }
        return string.Empty;
    }

    internal static string ActiveWeaponName(CCSPlayerController? player) =>
        player?.PlayerPawn?.Value?.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? string.Empty;

    internal static string[] WeaponNames(CCSPlayerController player)
    {
        try
        {
            return player.PlayerPawn?.Value?.WeaponServices?.MyWeapons
                .Select(handle => handle.Value?.DesignerName ?? string.Empty)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .ToArray() ?? [];
        }
        catch
        {
            var active = ActiveWeaponName(player);
            return active.Length == 0 ? [] : [active];
        }
    }

    internal static string StripChatTag(string message) =>
        message.Replace("[草人杯 Notice]", "Notice", StringComparison.Ordinal)
            .Replace("[草人杯]", string.Empty, StringComparison.Ordinal)
            .Trim();

    internal static string FormatPrivateChatMessage(string message) =>
        CaorenCup.Contracts.CaorenCupChat.FormatPrivateMessage(StripChatTag(message));

    internal static string FormatGlobalChatMessage(string message) =>
        CaorenCup.Contracts.CaorenCupChat.FormatGlobalMessage(StripChatTag(message));

    internal static void PrintToAllPlayers(string message) =>
        CaorenCup.Contracts.CaorenCupChat.PrintToChatAll(StripChatTag(message));
}
