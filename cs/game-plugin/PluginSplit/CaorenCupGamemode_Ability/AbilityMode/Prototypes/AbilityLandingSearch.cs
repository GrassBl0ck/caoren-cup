using System.Numerics;

namespace Caoren.AbilityMode;

public static class AbilityLandingSearch
{
    private static readonly float[] Radii = [16, 32, 64];
    private static readonly Vector2[] Directions =
    [
        new(1, 0), new(-1, 0), new(0, 1), new(0, -1),
        Vector2.Normalize(new(1, 1)), Vector2.Normalize(new(-1, 1)),
        Vector2.Normalize(new(1, -1)), Vector2.Normalize(new(-1, -1)),
    ];

    public static Vector3? Find(Vector3 desired, Func<Vector3, Vector3?> safePoint)
    {
        if (!IsFinite(desired)) return null;
        if (safePoint(desired) is { } exact && IsFinite(exact)) return exact;
        foreach (var radius in Radii)
        foreach (var offset in Directions)
        {
            var candidate = desired + new Vector3(offset * radius, 0);
            if (safePoint(candidate) is { } point && IsFinite(point)) return point;
        }
        return null;
    }

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}
