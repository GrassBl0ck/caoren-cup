using System.Drawing;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Vec = System.Numerics.Vector3;

namespace CaorenCup.Gamemodes.Chaos;

public sealed partial class ChaosPlugin
{
    private sealed partial class Festival
    {
        private sealed record IceShell(uint Pawn, Color Render, Color GlowColor, int Team, int Type, int Range);
        private readonly Dictionary<uint, IceShell> ice = [];
        private static readonly Color Frost = Color.FromArgb(110, 209, 255);

        private static void UpdateIce(CCSPlayerPawn pawn)
        {
            Utilities.SetStateChanged(pawn, "CBaseModelEntity", "m_clrRender");
            // The glow container has no network field of its own. Mark its
            // individual serialized members, not the base offset of the struct.
            foreach (var field in new[] { "m_iGlowTeam", "m_iGlowType", "m_nGlowRange", "m_glowColorOverride" })
                Utilities.SetStateChanged(pawn, "CBaseModelEntity", "m_Glow",
                    Schema.GetSchemaOffset("CGlowProperty", field));
        }

        private void FreezeBody(CCSPlayerController p, CCSPlayerPawn pawn)
        {
            uint key = p.EntityHandle.Raw;
            var glow = pawn.Glow;
            ice[key] = new(pawn.EntityHandle.Raw, pawn.Render, glow.GlowColorOverride,
                glow.GlowTeam, glow.GlowType, glow.GlowRange);
            inventory.Frozen.Add(key);
            pawn.Render = Frost;
            glow.GlowColorOverride = Frost;
            glow.GlowTeam = p.TeamNum;
            glow.GlowType = 3;
            glow.GlowRange = 0;
            UpdateIce(pawn);

            // The pawn is stationary. Draw the facets once and remove them on rescue.
            var feet = Position(p) + Vec.UnitZ * 2;
            const double untilRescue = double.PositiveInfinity;
            Ring(feet, 22, Frost, untilRescue, except: key);
            for (int i = 0; i < 5; i++)
            {
                float angle = i * MathF.Tau / 5;
                var radial = new Vec(MathF.Cos(angle), MathF.Sin(angle), 0);
                var basePoint = feet + radial * 17;
                var side = Vec.Cross(radial, Vec.UnitZ) * 7;
                var tip = feet + radial * 23 + Vec.UnitZ * (i % 2 == 0 ? 48 : 30);
                Stroke(basePoint - side, tip, Frost, 3, untilRescue, except: key);
                Stroke(basePoint + side, tip, Color.AliceBlue, 1.5f, untilRescue, except: key);
            }
            var center = feet + Vec.UnitZ * 85;
            Stroke(center - Vec.UnitZ * 9, center + Vec.UnitZ * 9, Color.AliceBlue, 2, untilRescue, except: key);
            foreach (var axis in new[] { Vec.UnitX, Vec.UnitY })
                foreach (int sign in new[] { -1, 1 })
                {
                    var arm = axis * 8 + Vec.UnitZ * (4 * sign);
                    Stroke(center - arm, center + arm, Frost, 2, untilRescue, except: key);
                }
        }

        private void RemoveIce(uint key)
        {
            if (!ice.Remove(key, out var shell)) return;
            inventory.Frozen.Remove(key);
            if (new CHandle<CCSPlayerPawn>(shell.Pawn).Value is not { IsValid: true } pawn) return;
            if (pawn.Render.ToArgb() == Frost.ToArgb()) pawn.Render = shell.Render;
            if (pawn.Glow.GlowColorOverride.ToArgb() == Frost.ToArgb())
            {
                pawn.Glow.GlowColorOverride = shell.GlowColor;
                pawn.Glow.GlowTeam = shell.Team;
                pawn.Glow.GlowType = shell.Type;
                pawn.Glow.GlowRange = shell.Range;
            }
            UpdateIce(pawn);
        }

        private void Shatter(Vec origin)
        {
            for (int i = 0; i < 8; i++)
            {
                float angle = i * MathF.Tau / 8;
                var radial = new Vec(MathF.Cos(angle), MathF.Sin(angle), 0);
                var start = origin + radial * 20 + Vec.UnitZ * (12 + 9 * (i % 4));
                Stroke(start, start + radial * 12 + Vec.UnitZ * 6, Color.AliceBlue, 2, Now + .23);
            }
        }
    }
}
