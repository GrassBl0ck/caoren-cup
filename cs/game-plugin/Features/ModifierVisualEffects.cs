using System.Drawing;
using Vector3 = System.Numerics.Vector3;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Features;

internal static class ModifierVisualEffects
{
    internal const string ArmorSpark = "particles/impact_fx/impact_armor_ricochet.vpcf";
    internal const string Explosion = "particles/explosions_fx/explosion_hegrenade_brief.vpcf";

    private static long _nextDiagnostic;

    public static void Precache(BasePlugin plugin) =>
        plugin.RegisterListener<Listeners.OnServerPrecacheResources>(manifest =>
        {
            manifest.AddResource(ArmorSpark);
            manifest.AddResource(Explosion);
        });

    public static void Flash(string effect, Vector position) =>
        Spawn<CParticleSystem>("info_particle_system", 2f, particle =>
        {
            particle.EffectName = effect;
            particle.Teleport(position);
            particle.DispatchSpawn();
            particle.AcceptInput("Start");
        });

    public static void Blade(Vector origin, Vector forward, float yaw, bool heavy)
    {
        var (start, middle, end) = SlashPoints(new(origin.X, origin.Y, origin.Z),
            new(forward.X, forward.Y, forward.Z), yaw, heavy);
        Beam(start, middle, 2.5f, 3.5f);
        Beam(middle, end, 3.5f, 0.4f);
    }

    internal static (Vector3 Start, Vector3 Middle, Vector3 End) SlashPoints(
        Vector3 origin, Vector3 forward, float yaw, bool heavy)
    {
        // The streak shows the direction of the swing, not an enemy's position.
        var side = new Vector3(-MathF.Sin(yaw), MathF.Cos(yaw), 0);
        var start = origin + forward * 18f - side * 10f;
        var middle = origin + forward * (heavy ? 76f : 58f) + side * 2f + Vector3.UnitZ * 6f;
        var end = origin + forward * (heavy ? 136f : 96f) + side * (heavy ? 6f : 18f);
        return (start, middle, end);
    }

    private static void Beam(Vector3 start, Vector3 end, float width, float endWidth) =>
        Spawn<CBeam>("beam", 0.15f, beam =>
        {
            beam.Render = Color.FromArgb(230, 120, 225, 255);
            beam.Width = width;
            beam.EndWidth = endWidth;
            beam.Teleport(new Vector(start.X, start.Y, start.Z));
            beam.EndPos.X = end.X;
            beam.EndPos.Y = end.Y;
            beam.EndPos.Z = end.Z;
            beam.DispatchSpawn();
        });

    private static void Spawn<T>(string name, float seconds, Action<T> configure) where T : CBaseEntity
    {
        T? entity = null;
        try
        {
            entity = Utilities.CreateEntityByName<T>(name);
            if (entity is not { IsValid: true }) return;
            configure(entity);
            entity.AddEntityIOEvent("Kill", delay: seconds);
        }
        catch (Exception error)
        {
            // A missing visual must not cancel damage, invulnerability or a later death callback.
            try { if (entity is { IsValid: true }) entity.Remove(); }
            catch (InvalidOperationException) { /* Map or entity already gone. */ }
            long now = Environment.TickCount64;
            if (now < _nextDiagnostic) return;
            _nextDiagnostic = now + 30000;
            Console.Error.WriteLine($"[草台杯] 创建特效 {name} 失败：{error.Message}");
        }
    }
}
