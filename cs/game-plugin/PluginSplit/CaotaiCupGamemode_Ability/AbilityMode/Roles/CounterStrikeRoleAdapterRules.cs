using CaotaiCup.Contracts;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using System.Numerics;

namespace Caoren.AbilityMode;

public static class CounterStrikeRoleAdapterRules
{
    internal static bool CanScore(bool engineWarmup, GameModeLifecycleState? localStage, int? reason = null) =>
        !engineWarmup && localStage is null or GameModeLifecycleState.Live
        && reason != (int)RoundEndReason.GameCommencing;

    internal static bool MatchesFirearm(string fired, string entityName, ushort itemDefinition)
    {
        // Several weapons share a base entity, but weapon_fire reports the actual item.
        var active = itemDefinition switch
        {
            23 => "weapon_mp5sd",
            60 => "weapon_m4a1_silencer",
            61 => "weapon_usp_silencer",
            63 => "weapon_cz75a",
            64 => "weapon_revolver",
            _ => entityName
        };
        var name = fired.StartsWith("weapon_", StringComparison.Ordinal) ? fired : "weapon_" + fired;
        if (name is "weapon_usp_silencer_off" or "weapon_m4a1_silencer_off")
            name = name[..^4];
        return name == active && CaotaiCupDamageSources.IsGun(name);
    }

    internal static int ScaleFireDelay(int shotTick, int nextAttackTick, double rate)
    {
        var delay = nextAttackTick - shotTick;
        if (rate <= 1 || delay is <= 1 or > 256) return nextAttackTick;
        return shotTick + Math.Max(1, (int)Math.Round(delay / rate));
    }

    public static RoleDamageKind ClassifyDamage(string designerName)
    {
        var name = designerName.ToLowerInvariant();
        if (name.Contains("inferno") || name.Contains("burn")) return RoleDamageKind.DamageOverTime;
        if (name.Contains("knife") || name.Contains("bayonet")) return RoleDamageKind.Knife;
        if (name.Contains("grenade") || name.Contains("molotov") || name.Contains("incendiary")
            || name.Contains("flashbang") || name.Contains("smoke") || name.Contains("decoy"))
            return RoleDamageKind.Grenade;
        if (name.Contains("weapon_") && !name.Contains("taser")) return RoleDamageKind.Firearm;
        return RoleDamageKind.Other;
    }

    public static double CalculateFrontAngle(Vector2 victimPosition, double victimYawDegrees, Vector2 attackerPosition)
    {
        var offset = attackerPosition - victimPosition;
        var length = offset.Length();
        if (length <= 0.001f) return 0;
        var yaw = victimYawDegrees * Math.PI / 180d;
        var dot = (Math.Cos(yaw) * offset.X + Math.Sin(yaw) * offset.Y) / length;
        return Math.Acos(Math.Clamp(dot, -1, 1)) * 180d / Math.PI;
    }

    public static int ApplyValidEntities<T>(
        IEnumerable<T> entities,
        Func<T, bool> isValid,
        Action<T> apply)
    {
        var applied = 0;
        foreach (var entity in entities)
        {
            if (!isValid(entity)) continue;
            try
            {
                apply(entity);
                applied++;
            }
            catch
            {
                // 单个实体在更新期间失效时继续处理其余玩家。
            }
        }
        return applied;
    }
}
