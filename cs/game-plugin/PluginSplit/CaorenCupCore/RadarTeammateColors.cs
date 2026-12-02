using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API.Modules.Utils;
using System.Runtime.InteropServices;

namespace CaorenCup.Core;

public sealed partial class CaorenCupCorePlugin
{
    private const string SchemaClass = "CCSPlayerController";
    private const string ColorField = "m_iCompTeammateColor";
    private static readonly int[] ColorOrder = { 0, 1, 2, 3, 4 };

    private readonly Dictionary<string, int?> _schemaOffsetCache = new();
    private bool _warnedSchemaUnavailable;

    private void RegisterRadarTeammateColors()
    {
        RegisterEventHandler<EventRoundStart>(ApplyRadarColorsOnRoundStart, HookMode.Post);
        RegisterEventHandler<EventPlayerSpawn>(ApplyRadarColorsOnPlayerSpawn, HookMode.Post);
        AddTimer(1.0f, ApplyAllRadarColors);
    }

    private HookResult ApplyRadarColorsOnRoundStart(EventRoundStart @event, GameEventInfo info)
    {
        ApplyAllRadarColors();

        return HookResult.Continue;
    }

    private HookResult ApplyRadarColorsOnPlayerSpawn(EventPlayerSpawn @event, GameEventInfo info)
    {
        ApplyAllRadarColors();

        return HookResult.Continue;
    }

    private void ApplyAllRadarColors()
    {
        ApplyTeamColors((byte)CsTeam.CounterTerrorist);
        ApplyTeamColors((byte)CsTeam.Terrorist);
    }

    private void ApplyTeamColors(byte teamNum)
    {
        var players = Utilities.GetPlayers()
            .Where(IsValidGamePlayer)
            .Where(player => player.TeamNum == teamNum)
            .OrderBy(player => player.Slot)
            .ThenBy(player => player.Index)
            .ToList();

        for (int i = 0; i < players.Count; i++)
        {
            int color = ColorOrder[i % ColorOrder.Length];
            SetRadarColor(players[i], color);
        }
    }

    private static bool IsValidGamePlayer(CCSPlayerController? player)
    {
        return player != null
            && player.IsValid
            && !player.IsBot
            && !player.IsHLTV
            && player.TeamNum >= (byte)CsTeam.Terrorist;
    }

    private void SetRadarColor(CCSPlayerController player, int color)
    {
        if (!TryWriteInt(player, SchemaClass, ColorField, color))
        {
            WarnSchemaUnavailable();
            return;
        }

        try
        {
            Utilities.SetStateChanged(player, SchemaClass, ColorField);
        }
        catch
        {
        }
    }

    private bool TryWriteInt(CEntityInstance entity, string className, string fieldName, int value)
    {
        if (!TryGetSchemaOffset(className, fieldName, out int offset))
            return false;

        try
        {
            IntPtr ptr = IntPtr.Add(entity.Handle, offset);
            Marshal.WriteInt32(ptr, value);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private bool TryGetSchemaOffset(string className, string fieldName, out int offset)
    {
        offset = 0;
        string key = $"{className}:{fieldName}";

        if (_schemaOffsetCache.TryGetValue(key, out int? cached))
        {
            if (!cached.HasValue)
                return false;

            offset = cached.Value;
            return true;
        }

        try
        {
            offset = Schema.GetSchemaOffset(className, fieldName);
            _schemaOffsetCache[key] = offset;
            return true;
        }
        catch
        {
            _schemaOffsetCache[key] = null;
            return false;
        }
    }

    private void WarnSchemaUnavailable()
    {
        if (_warnedSchemaUnavailable) return;
        _warnedSchemaUnavailable = true;
        Console.WriteLine($"[草人杯] RadarColor: schema field {SchemaClass}.{ColorField} is unavailable; teammate colors were not changed.");
    }
}
