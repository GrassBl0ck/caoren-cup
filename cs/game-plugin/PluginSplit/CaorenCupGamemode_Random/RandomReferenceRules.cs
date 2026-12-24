using System.Buffers.Binary;
using System.Text;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("CaorenCup.GamePlugin.Tests")]

namespace CaorenCup.Gamemodes.Random;

internal static class ReferenceBuffs
{
    internal const string Shadow = "shadow_cloak";
    internal const string EarthWall = "earth_wall";
    internal const string SilentSteps = "silent_steps";
    internal const string ChickenCharge = "chicken_charge";
    internal const string Insight = "combat_insight";
    internal const string Overdrive = "combat_overdrive";
    internal const string ToxicSmoke = "toxic_smoke";
    internal const string Rewind = "damage_rewind";
    internal const string KillHeal = "field_repair";
    internal const string DeathBlast = "death_bombs";
    internal const string Medic = "friendly_medic";
    internal const string TimedGrenade = "timed_grenade";
    internal const string GrenadeSplit = "grenade_split";
    internal const string ExtraTrajectories = "extra_trajectories";
    internal const string StableArmor = "stable_armor";
    internal const string Salary = "round_salary";
    internal const string Cooldown = "active_cooldown";
    internal const string DeathHeal = "death_heal";
    internal const string Swap = "hit_swap";
    internal const string HeadOnly = "head_only";
    internal const string ChickenGrowth = "chicken_growth";
    internal const string Respawn = "death_return";
    internal const string FlashImmune = "flash_immunity";
    internal const string Rocket = "incendiary_immunity";
    internal const string Bleed = "gun_bleed";
    internal const string LegHit = "leg_hit";
    internal const string Scavenge = "weapon_scavenge";
    internal const string Reserve = "purchase_reserve";
}

internal static class RandomReferenceRules
{
    internal static int Tier(int level, int first, int second, int third) => level switch
    {
        1 => first,
        2 => second,
        >= 3 => third,
        _ => 0
    };

    internal static int ForkCount(int level) => Tier(level, 1, 2, 4);

    internal static int LogicalWeaponTeam(int side, int round) => round <= 12 ? side : 5 - side;

    internal static int Salary(int level) => Tier(level, 1500, 2000, 3000);
    internal static int KillHealAmount(int level) => Tier(level, 50, 100, 150);
    internal static int ShieldCapacity(int level) => Tier(level, 50, 100, 150);
    internal const int BleedTicks = 6;
    internal const double SwapCooldownSeconds = 3;

    internal static (int Damage, int Carry) BleedPulse(int level, int maxHealth, int carry)
    {
        var hundredths = (long)Math.Max(0, maxHealth) * Tier(level, 3, 5, 8) + carry;
        return ((int)(hundredths / 100), (int)(hundredths % 100));
    }
    internal static float LegMultiplier(int level, int hitGroup) =>
        hitGroup is 6 or 7 ? Tier(level, 150, 250, 400) / 100f : hitGroup == 1 && level > 0 ? -0.9f : 0;

    internal static bool BlocksNonHead(int level, RandomDamageSourceKind source, bool originalGun, int hitGroup) =>
        level > 0 && source == RandomDamageSourceKind.Enemy && originalGun && hitGroup != 1;

    internal static double ActiveCooldown(double seconds, int level) =>
        seconds <= 0 ? 0 : Math.Max(Math.Min(seconds, 1.5), seconds * (1 - Tier(level, 15, 25, 35) / 100d));

    internal static (int Limit, double Cooldown) ActiveUse(string key, int level) => key switch
    {
        RandomCatalog.QuickDash => (int.MaxValue, 0.25),
        ReferenceBuffs.EarthWall => (int.MaxValue, Tier(level, 35, 25, 20)),
        ReferenceBuffs.Insight => (1, 0),
        _ => (1, 0)
    };

    internal static bool IsIncendiary(string source) => source is
        "inferno" or "molotov_projectile" or "incgrenade_projectile";

    // SOS event names use the same Source 2 event token as the PlaySound backend.
    internal static uint SoundEventHash(string name)
    {
        var bytes = Encoding.UTF8.GetBytes(name).AsSpan();
        const uint mix = 0x5bd1e995;
        unchecked
        {
            var hash = 0x53524332u ^ (uint)bytes.Length;
            while (bytes.Length >= 4)
            {
                var word = BinaryPrimitives.ReadUInt32LittleEndian(bytes) * mix;
                hash = (hash * mix) ^ ((word ^ (word >> 24)) * mix);
                bytes = bytes[4..];
            }
            if (bytes.Length >= 3) hash ^= (uint)bytes[2] << 16;
            if (bytes.Length >= 2) hash ^= (uint)bytes[1] << 8;
            if (bytes.Length >= 1) hash = (hash ^ bytes[0]) * mix;
            hash = (hash ^ (hash >> 13)) * mix;
            return hash ^ (hash >> 15);
        }
    }

    internal static int ReserveBonus(int standard, int level) =>
        (int)Math.Clamp((long)Math.Max(standard, 0) * Math.Clamp(level, 0, 3) / 3, 0, short.MaxValue);
}
