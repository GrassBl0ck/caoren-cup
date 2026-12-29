using System.Numerics;

namespace CaorenCup.Gamemodes.Infection;

internal static class InfectionNavigationSurface
{
    internal delegate bool ProjectFloor(Vector3 position, float horizontal, float vertical,
        out Vector3 floor, out string zone, out uint fileAreaId);

    internal static bool TryCrossing(InfectionTerritoryPortal portal, ProjectFloor project, float maxStepZ,
        out Vector3 first, out Vector3 second)
    {
        first = second = default;
        var a = InfectionLiveNavigation.To3(portal.FirstPosition);
        var b = InfectionLiveNavigation.To3(portal.SecondPosition);
        var length = new Vector2(b.X - a.X, b.Y - a.Y).Length();
        if (portal.HeightDelta > 36 || length is < 1 or > 256 ||
            !project(a, 4, 16, out var last, out var zone, out var startArea) ||
            zone != portal.FirstTerritoryId || startArea != portal.FirstAreaId) return false;

        int count = (int)MathF.Ceiling(length / 5);
        bool crossed = false;
        for (int i = 1; i <= count; ++i)
        {
            // At the far end we know the floor height. Reusing last.Z can
            // choose the edge of the previous step on a narrow stair.
            var probe = i == count ? b : Vector3.Lerp(a, b, (float)i / count) with { Z = last.Z };
            if (!project(probe, 2, maxStepZ, out var floor, out var next, out var area) ||
                MathF.Abs(floor.Z - last.Z) > maxStepZ ||
                (next != portal.FirstTerritoryId && next != portal.SecondTerritoryId) ||
                (i == count && area != portal.SecondAreaId)) return false;
            if (next != zone)
            {
                if (crossed) return false;
                first = last;
                second = floor;
                crossed = true;
            }
            last = floor;
            zone = next;
        }
        return crossed && zone == portal.SecondTerritoryId;
    }

    // Vertical triangles keep their navigation IDs but cannot be a floor.
    internal static bool HasFloor(ReadOnlySpan<Vector3> face) => face.Length switch
    {
        3 => Cross(face[0], face[1], face[2]) != 0,
        4 => Cross(face[0], face[1], face[2]) + Cross(face[0], face[2], face[3]) != 0,
        _ => false
    };

    // Native GetClosestPoint clamps to a rectangle. Adjacent triangles can have
    // identical rectangles, but only one of them contains the player.
    internal static Vector3 ClosestPoint(ReadOnlySpan<Vector3> face, Vector3 point)
    {
        // Some stock quads are concave or have three collinear corners. If
        // diagonal 0–2 cuts across the notch or a flat edge, use 1–3 instead.
        bool otherDiagonal = face.Length == 4 &&
            Cross(face[0], face[1], face[2]) * Cross(face[0], face[2], face[3]) <= 0;
        var a = otherDiagonal ? face[1] : face[0];
        for (int i = 1; i + 1 < face.Length; i++)
        {
            var b = otherDiagonal ? face[i + 1] : face[i];
            var c = otherDiagonal ? face[(i + 2) % 4] : face[i + 1];
            double area = Cross(a, b, c);
            if (area == 0) continue;
            double u = Cross(a, point, c) / area;
            double v = Cross(a, b, point) / area;
            if (u >= 0 && v >= 0 && u + v <= 1)
                return new(point.X, point.Y, (float)(a.Z + u * (b.Z - a.Z) + v * (c.Z - a.Z)));
        }

        // Outside the face, use a real edge (not an internal fan diagonal).
        float nearest = float.PositiveInfinity;
        var result = new Vector3(float.NaN);
        var start = face[^1];
        foreach (var end in face)
        {
            var edge = new Vector2(end.X - start.X, end.Y - start.Y);
            var offset = new Vector2(point.X - start.X, point.Y - start.Y);
            float lengthSquared = edge.LengthSquared();
            if (lengthSquared > 0)
            {
                float t = Math.Clamp(Vector2.Dot(offset, edge) / lengthSquared, 0, 1);
                float distance = (offset - t * edge).LengthSquared();
                if (distance < nearest)
                {
                    nearest = distance;
                    result = Vector3.Lerp(start, end, t);
                }
            }
            start = end;
        }
        return result;
    }

    private static double Cross(Vector3 a, Vector3 b, Vector3 c) =>
        ((double)b.X - a.X) * ((double)c.Y - a.Y) - ((double)b.Y - a.Y) * ((double)c.X - a.X);
}
